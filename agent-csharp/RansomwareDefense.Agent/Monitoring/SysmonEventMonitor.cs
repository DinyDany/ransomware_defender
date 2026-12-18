using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Runtime.Versioning;
using System.Xml.Linq;
using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Attribution;
using RansomwareDefense.Agent.Detection;
using RansomwareDefense.Agent.Features;
using RansomwareDefense.Agent.Inference;
using RansomwareDefense.Agent.Logging;
using RansomwareDefense.Agent.Response;

namespace RansomwareDefense.Agent.Monitoring;

[SupportedOSPlatform("windows")]
public sealed class SysmonEventMonitor(
    IOptions<AgentOptions> options,
    JsonEventLogger eventLogger,
    SysmonFeatureMapper featureMapper,
    SysmonEventFilter eventFilter,
    ProcessAttributionService attributionService,
    IModelScorer modelScorer,
    ResponsePolicy responsePolicy,
    SilradProcessWindowAggregator silradProcessWindowAggregator,
    SilradProcessEventDetector processEventDetector,
    ProcessEventMonitoringStatus processEventStatus,
    RansomwareDefense.Agent.Alerts.AlertService alertService,
    ILogger<SysmonEventMonitor> logger,
    MonitoringRuntimeStatus? runtimeStatus = null) : BackgroundService
{
    private readonly AgentOptions _options = options.Value;
    private EventLogWatcher? _watcher;
    private int _isStopping;
    private readonly object _queueSync = new();
    private readonly Channel<(EventRecord Record, DateTimeOffset Received)> _processEventQueue = Channel.CreateBounded<(EventRecord, DateTimeOffset)>(
        new BoundedChannelOptions(16384) { SingleReader = false, FullMode = BoundedChannelFullMode.Wait });

    public static bool TryCheckLogAvailability(string logName, out string? reason)
    {
        reason = null;
        if (!OperatingSystem.IsWindows())
        {
            reason = "Sysmon Event Log monitoring is only available on Windows.";
            return false;
        }

        try
        {
            using var session = new EventLogSession();
            session.GetLogInformation(logName, PathType.LogName);
            return true;
        }
        catch (Exception exception) when (exception is EventLogNotFoundException or EventLogException or UnauthorizedAccessException)
        {
            reason = exception.Message;
            return false;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            logger.LogWarning("Sysmon Event Log monitoring is only available on Windows.");
            return;
        }

        try
        {
            var scoredEventIds = ResolveConfiguredScoredEventIds(_options);
            var queryText = BuildEventLogQuery(scoredEventIds);
            var query = new EventLogQuery(
                _options.SysmonLogName,
                PathType.LogName,
                queryText);

            _watcher = new EventLogWatcher(query);
            _watcher.EventRecordWritten += OnEventRecordWritten;
            _watcher.Enabled = true;
            if (runtimeStatus is not null) runtimeStatus.SysmonListening = true;

            logger.LogInformation(
                "Sysmon event monitor started for log {LogName}; SILRAD scored event codes: {EventCodes}.",
                _options.SysmonLogName,
                string.Join(",", scoredEventIds));
            await eventLogger.WriteAsync(
                "sysmon_monitor_started",
                new { logName = _options.SysmonLogName, silrad_scored_event_codes = scoredEventIds },
                stoppingToken);
            using var registration = stoppingToken.Register(StopAcquisition);
            // Sequence models retain strict arrival order; legacy event scores
            // use bounded concurrency instead of untracked callback tasks.
            var workers = _options.Model.IsProcessEventModel ? 1 : Math.Clamp(_options.SilradModel.Rest.MaxConcurrentPredictions, 1, 8);
            await Task.WhenAll(Enumerable.Range(0, workers).Select(_ => ConsumeAsync()));
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown path.
        }
        catch (Exception exception) when (exception is EventLogNotFoundException or EventLogException or UnauthorizedAccessException)
        {
            runtimeStatus?.Fail("Sysmon monitoring is unavailable: " + exception.Message);
            if (_options.Model.IsProcessEventModel) processEventStatus.MarkFailure(exception.Message);
            logger.LogWarning(
                exception,
                "Sysmon log '{LogName}' is not available. The agent will continue without Sysmon monitoring.",
                _options.SysmonLogName);
            await eventLogger.WriteAsync(
                "sysmon_monitor_unavailable",
                new { logName = _options.SysmonLogName, reason = exception.Message },
                stoppingToken);
        }
        finally
        {
            StopAcquisition();
            while (_processEventQueue.Reader.TryRead(out var pending)) { pending.Record.Dispose(); runtimeStatus?.Dropped("sysmon"); }
            try
            {
                await silradProcessWindowAggregator.FlushAllWindowsAsync(
                    "agent_shutdown",
                    CancellationToken.None);
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Failed to flush SILRAD process/window aggregation state during shutdown.");
            }

        }
    }

    private void OnEventRecordWritten(object? sender, EventRecordWrittenEventArgs args)
    {
        if (Volatile.Read(ref _isStopping) != 0) { args.EventRecord?.Dispose(); return; }
        if (args.EventException is not null)
        {
            if (runtimeStatus is not null) runtimeStatus.SysmonListening = false;
            runtimeStatus?.Fail("Sysmon event watcher failed: " + args.EventException.Message);
            if (_options.Model.IsProcessEventModel)
            {
                processEventStatus.MarkFailure(args.EventException.Message);
                _processEventQueue.Writer.TryComplete();
            }
            logger.LogWarning(args.EventException, "Sysmon event watcher reported an error.");
            return;
        }

        if (args.EventRecord is null)
        {
            return;
        }

        lock (_queueSync)
        {
            if (_isStopping != 0) { args.EventRecord.Dispose(); return; }
            runtimeStatus?.Received("sysmon");
            if (!_processEventQueue.Writer.TryWrite((args.EventRecord, DateTimeOffset.UtcNow)))
            {
                args.EventRecord.Dispose();
                runtimeStatus?.Dropped("sysmon");
                processEventStatus.MarkFailure("Sysmon process-event queue overflowed or stopped; restart monitoring before further decisions.");
                _processEventQueue.Writer.TryComplete();
                logger.LogError("Process event monitoring stopped because events could not be queued.");
            }
        }
    }

    private async Task ConsumeAsync()
    {
        await foreach (var pending in _processEventQueue.Reader.ReadAllAsync())
        {
            try
            {
                if (_options.Model.IsProcessEventModel && processEventStatus.Failure is not null) pending.Record.Dispose();
                else await HandleEventRecordAsync(pending.Record, CancellationToken.None);
            }
            finally { runtimeStatus?.Processed("sysmon", pending.Received); }
        }
    }

    public void StopAcquisition()
    {
        if (runtimeStatus is not null) runtimeStatus.SysmonListening = false;
        lock (_queueSync)
        {
            if (Interlocked.Exchange(ref _isStopping, 1) != 0) return;
            _processEventQueue.Writer.TryComplete();
        }
        if (_watcher is not null)
        {
            _watcher.EventRecordWritten -= OnEventRecordWritten;
            _watcher.Dispose();
            _watcher = null;
        }
    }

    public async Task DrainAsync(CancellationToken token)
    {
        StopAcquisition();
        if (ExecuteTask is not null) await ExecuteTask.WaitAsync(token);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        StopAcquisition();
        await base.StopAsync(cancellationToken);
    }

    private async Task HandleEventRecordAsync(EventRecord eventRecord, CancellationToken cancellationToken = default)
    {
        try
        {
            using (eventRecord)
            {
                var eventId = eventRecord.Id;
                var scoredEventIds = ResolveConfiguredScoredEventIds(_options);
                if (!scoredEventIds.Contains(eventId))
                {
                    return;
                }

                var record = ParseSysmonEvent(eventRecord);
                attributionService.ObserveSysmonProcess(record);
                var filterResult = eventFilter.Evaluate(record);
                if (!filterResult.ShouldEvaluate)
                {
                    if (_options.SysmonFiltering.LogIgnoredEvents)
                    {
                        await eventLogger.WriteAsync(
                            "sysmon_event_ignored",
                            new
                            {
                                reason = filterResult.Reason,
                                eventCode = record.EventCode,
                                eventType = record.EventType,
                                image = record.Image,
                                processId = record.ProcessId
                            });
                    }

                    return;
                }

                if (_options.Model.IsProcessEventModel)
                {
                    await eventLogger.EnqueueAsync("sysmon_event", new { sysmon = record, input_representation = _options.Model.InputRepresentation }, cancellationToken);
                    if (_options.SilradModel.Enabled && string.Equals(_options.Model.Mode, "REST", StringComparison.OrdinalIgnoreCase))
                        await processEventDetector.ObserveAsync(record, cancellationToken);
                    return;
                }

                var features = featureMapper.Map(record);
                await eventLogger.WriteAsync(
                    "sysmon_event",
                    new
                    {
                        sysmon = record,
                        feature_count = features.Count,
                        features
                    });

                if (_options.Monitoring.EnableSysmonEventMonitor
                    && _options.SilradModel.Enabled
                    && string.Equals(_options.Model.Mode, "REST", StringComparison.OrdinalIgnoreCase))
                {
                    await ScoreAndLogSysmonDecisionAsync(record, features);
                }
            }
        }
        catch (Exception exception)
        {
            runtimeStatus?.Fail("Sysmon event parsing or logging failed: " + exception.Message);
            logger.LogWarning(exception, "Failed to parse or log a Sysmon event.");
        }
    }

    private async Task ScoreAndLogSysmonDecisionAsync(
        SysmonEventRecord record,
        IReadOnlyDictionary<string, double> features)
    {
        try
        {
            var score = modelScorer is RestModelScorer restModelScorer
                ? restModelScorer.ScoreSysmonFeatures(features, IsPriorityAggregateCandidate(record))
                : new ModelScore(
                    0.1,
                    "REST scorer is not configured for Sysmon inference.",
                    "allow",
                    Source: "MOCK_SCORER",
                    DecisionSource: "MOCK_SCORER",
                    ModelName: "SILRAD Sysmon ML model",
                    ModelType: "Sysmon/SILRAD",
                    FeatureCount: features.Count,
                    ModelScorer: "Mock",
                    RestEndpoint: _options.Model.RestEndpoint,
                    WarnThreshold: _options.SilradModel.WarnThreshold,
                    BlockThreshold: _options.SilradModel.BlockThreshold);
            if (!score.FeatureCount.HasValue)
            {
                score = score with { FeatureCount = features.Count };
            }

            var finalScore = score with
            {
                SuggestedDecision = SuggestedFinalDecision(score.SuggestedDecision)
            };
            var decision = responsePolicy.Evaluate(finalScore);
            var finalDecisionSource = FinalDecisionSource(score);

            await eventLogger.WriteAsync(
                "SILRAD_ML_DECISION",
                new
                {
                    timestamp = DateTimeOffset.UtcNow,
                    event_code = record.EventCode,
                    eventCode = record.EventCode,
                    event_type = record.EventType,
                    eventType = record.EventType,
                    image = record.Image,
                    process_id = record.ProcessId,
                    processId = record.ProcessId,
                    process_guid = record.ProcessGuid,
                    processGuid = record.ProcessGuid,
                    target_object = record.TargetObject,
                    targetObject = record.TargetObject,
                    target_filename = record.TargetObject,
                    targetFilename = record.TargetObject,
                    ml_probability = score.RansomwareProbability,
                    ransomware_probability = score.RansomwareProbability,
                    ml_decision = score.SuggestedDecision ?? "allow",
                    warn_threshold = score.WarnThreshold ?? _options.SilradModel.WarnThreshold,
                    block_threshold = score.BlockThreshold ?? _options.SilradModel.BlockThreshold,
                    silrad_model_loaded = score.SilradModelLoaded,
                    using_mock_model = score.SilradUsingMockModel,
                    silrad_using_mock_model = score.SilradUsingMockModel,
                    feature_count = score.FeatureCount ?? features.Count,
                    expected_feature_count = score.ExpectedFeatureCount,
                    model_type = score.ModelType,
                    model_name = score.ModelName ?? "SILRAD Sysmon ML model",
                    model_scorer = score.ModelScorer ?? "REST",
                    rest_endpoint = score.RestEndpoint ?? _options.Model.RestEndpoint,
                    non_zero_feature_count = score.NonZeroFeatureCount,
                    missing_feature_columns = score.MissingFeatures,
                    missing_features = score.MissingFeatures,
                    extra_feature_columns = score.ExtraFeatures,
                    extra_features = score.ExtraFeatures,
                    expected_feature_columns = score.ExpectedFeatureColumns,
                    received_feature_columns = score.ReceivedFeatureColumns,
                    all_expected_features_present = score.AllExpectedFeaturesPresent,
                    source = "SILRAD_ML_MODEL",
                    ml_decision_source = score.DecisionSource ?? "SILRAD_ML_MODEL",
                    final_decision_source = finalDecisionSource,
                    final_decision = decision.Decision.ToString().ToLowerInvariant(),
                    is_safeworker_event = IsSafeworkerEvent(record),
                    target_object_under_test_directory = IsUnderTestDirectory(record.TargetObject),
                    feature_summary = new
                    {
                        event_code = FeatureValue(features, "event.code"),
                        image = FeatureValue(features, "Image"),
                        command_line = FeatureValue(features, "CommandLine"),
                        process_id = FeatureValue(features, "ProcessId"),
                        target_object = FeatureValue(features, "TargetObject"),
                        feature_count = features.Count
                    },
                    features = features.ToDictionary(pair => pair.Key, pair => (object?)pair.Value, StringComparer.Ordinal)
                });

            await silradProcessWindowAggregator.ObserveAsync(record, score);

            await eventLogger.WriteAsync(
                "response_decision",
                SysmonDecisionPayloadFactory.Create(
                    record,
                    score,
                    decision,
                    features,
                    _options.SilradModel,
                    _options.Model.RestEndpoint,
                    finalDecisionSource));
            await alertService.PublishSysmonAsync(
                record,
                features,
                score with { DecisionSource = finalDecisionSource },
                decision);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Failed to score Sysmon event via REST model.");
            runtimeStatus?.Fail("Sysmon model scoring failed: " + exception.Message);
            await eventLogger.WriteAsync(
                "response_decision",
                new
                {
                    source = "REST_UNAVAILABLE_SYSMON",
                    ml_decision_source = "MOCK_SCORER",
                    eventCode = record.EventCode,
                    eventType = record.EventType,
                    image = record.Image,
                    processId = record.ProcessId,
                    processGuid = record.ProcessGuid,
                    ransomware_probability = (double?)null,
                    ml_probability = (double?)null,
                    ml_decision = "allow",
                    threshold = (double?)null,
                    warn_threshold = _options.SilradModel.WarnThreshold,
                    block_threshold = _options.SilradModel.BlockThreshold,
                    decision = "allow",
                    final_decision = "allow",
                    final_decision_source = "MOCK_SCORER",
                    missing_features_count = (int?)null,
                    extra_features_count = (int?)null,
                    model_name = "SILRAD Sysmon ML model",
                    model_type = "Sysmon/SILRAD",
                    model_scorer = "Mock",
                    rest_endpoint = _options.Model.RestEndpoint,
                    feature_count = features.Count,
                    dryRun = _options.DryRun,
                    reason = exception.Message,
                    action = "DryRun: REST Sysmon inference unavailable; no process was stopped."
                });
        }
    }

    private string SuggestedFinalDecision(string? mlDecision)
    {
        if (string.Equals(_options.SilradModel.DecisionMode, "MlAdvisory", StringComparison.OrdinalIgnoreCase)
            || string.Equals(_options.SilradModel.DecisionMode, "MlEnforced", StringComparison.OrdinalIgnoreCase))
        {
            return string.IsNullOrWhiteSpace(mlDecision) ? "allow" : mlDecision;
        }

        return "allow";
    }

    private string FinalDecisionSource(ModelScore score)
    {
        if (string.Equals(score.Source, "MOCK_SCORER", StringComparison.OrdinalIgnoreCase)
            || string.Equals(score.DecisionSource, "MOCK_SCORER", StringComparison.OrdinalIgnoreCase))
        {
            return "MOCK_SCORER";
        }

        return _options.SilradModel.DecisionMode switch
        {
            var mode when string.Equals(mode, "MlEnforced", StringComparison.OrdinalIgnoreCase) => "SILRAD_ML_MODEL",
            var mode when string.Equals(mode, "MlAdvisory", StringComparison.OrdinalIgnoreCase) => "HYBRID",
            var mode when string.Equals(mode, "ReportingOnly", StringComparison.OrdinalIgnoreCase) => "HEURISTIC_BASELINE",
            _ => "UNKNOWN"
        };
    }

    private static double? FeatureValue(IReadOnlyDictionary<string, double> features, string key)
    {
        return features.TryGetValue(key, out var value)
            ? value
            : null;
    }

    private static bool IsSafeworkerEvent(SysmonEventRecord record)
    {
        return ContainsSafeworker(record.Image)
            || ContainsSafeworker(record.CommandLine)
            || ContainsSafeworker(record.ParentImage)
            || ContainsSafeworker(record.ParentCommandLine);
    }

    private bool IsPriorityAggregateCandidate(SysmonEventRecord record)
    {
        return IsSafeworkerEvent(record)
            || IsUnderTestDirectory(record.TargetObject)
            || IsUnderTestDirectory(record.Image)
            || IsUnderTestDirectory(record.CommandLine);
    }

    private static bool ContainsSafeworker(string? value)
    {
        return !string.IsNullOrWhiteSpace(value)
            && value.Contains("RansomwareDefense.SafeWorker", StringComparison.OrdinalIgnoreCase);
    }

    private bool IsUnderTestDirectory(string? value)
    {
        return MeasurementPath.ContainsTarget(value, _options.TargetDirectory);
    }

    private static SysmonEventRecord ParseSysmonEvent(EventRecord eventRecord)
    {
        var data = ExtractEventData(eventRecord.ToXml());
        var eventId = eventRecord.Id;
        var eventTypeName = EventTypeName(eventId);
        var image = FirstNonEmpty(data, "Image", "SourceImage");
        var targetObject = FirstNonEmpty(data, "TargetObject", "TargetFilename", "PipeName", "QueryName");
        var eventType = FirstNonEmpty(data, "EventType", "Type");
        var details = FirstNonEmpty(data, "Details", "Type", "QueryStatus");

        return new SysmonEventRecord
        {
            EventCode = eventId,
            EventType = string.IsNullOrWhiteSpace(eventType) ? eventTypeName : eventType,
            Image = image,
            CommandLine = Get(data, "CommandLine"),
            ParentImage = Get(data, "ParentImage"),
            ParentCommandLine = Get(data, "ParentCommandLine"),
            CurrentDirectory = Get(data, "CurrentDirectory"),
            Company = Get(data, "Company"),
            Description = Get(data, "Description"),
            Details = details,
            GrantedAccess = Get(data, "GrantedAccess"),
            ImageLoaded = Get(data, "ImageLoaded"),
            IntegrityLevel = Get(data, "IntegrityLevel"),
            IsExecutable = Get(data, "IsExecutable"),
            OriginalFileName = Get(data, "OriginalFileName"),
            User = Get(data, "User"),
            ProcessGuid = FirstNonEmpty(data, "ProcessGuid", "SourceProcessGUID"),
            ParentProcessGuid = Get(data, "ParentProcessGuid"),
            ParentProcessId = GetInt(data, "ParentProcessId"),
            ParentUser = Get(data, "ParentUser"),
            TargetObject = targetObject,
            TargetImage = Get(data, "TargetImage"),
            TargetProcessGUID = Get(data, "TargetProcessGUID"),
            TargetProcessId = GetInt(data, "TargetProcessId"),
            TargetUser = Get(data, "TargetUser"),
            TerminalSessionId = GetInt(data, "TerminalSessionId"),
            ProcessId = GetInt(data, "ProcessId", "SourceProcessId"),
            SourceThreadId = GetInt(data, "SourceThreadId"),
            SourceUser = Get(data, "SourceUser"),
            Product = Get(data, "Product"),
            CallTrace = Get(data, "CallTrace"),
            Signature = Get(data, "Signature"),
            SignatureStatus = Get(data, "SignatureStatus"),
            Signed = Get(data, "Signed"),
            RuleName = Get(data, "RuleName"),
            Task = eventTypeName,
            // A missing process creation time cannot be replaced with receipt time for identity checks.
            UtcTime = GetDateTimeOffset(data, "UtcTime") ?? (eventId == 1 ? DateTimeOffset.MinValue : DateTimeOffset.UtcNow)
        };
    }

    public static int[] ResolveConfiguredScoredEventIds(AgentOptions options)
    {
        IEnumerable<int> codes = options.Model.IsProcessEventModel ? ProcessEventSchema.For(options.Model).EventCodes
            : options.SilradModel.ScoredEventCodes.Count > 0
            ? options.SilradModel.ScoredEventCodes
            : SilradModelOptions.DefaultScoredEventCodes;
        return codes
            .Where(code => code > 0)
            .Distinct()
            .OrderBy(code => code)
            .ToArray();
    }

    public static string BuildEventLogQuery(IEnumerable<int> eventIds)
    {
        var clauses = eventIds
            .Select(eventId => $"EventID={eventId.ToString(CultureInfo.InvariantCulture)}")
            .ToArray();
        return clauses.Length == 0
            ? "*[System[(EventID=1)]]"
            : $"*[System[({string.Join(" or ", clauses)})]]";
    }

    private static Dictionary<string, string> ExtractEventData(string xml)
    {
        var document = XDocument.Parse(xml);
        return document
            .Descendants()
            .Where(element => element.Name.LocalName == "Data")
            .Select(element => new
            {
                Name = element.Attribute("Name")?.Value,
                Value = element.Value
            })
            .Where(item => !string.IsNullOrWhiteSpace(item.Name))
            .ToDictionary(item => item.Name!, item => item.Value, StringComparer.OrdinalIgnoreCase);
    }

    private static string Get(IReadOnlyDictionary<string, string> data, string key)
    {
        return data.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value : string.Empty;
    }

    private static string FirstNonEmpty(IReadOnlyDictionary<string, string> data, params string[] keys)
    {
        foreach (var key in keys)
        {
            var value = Get(data, key);
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }

        return string.Empty;
    }

    private static int GetInt(IReadOnlyDictionary<string, string> data, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (data.TryGetValue(key, out var value) && int.TryParse(value, out var parsed))
            {
                return parsed;
            }
        }

        return 0;
    }

    private static DateTimeOffset? GetDateTimeOffset(IReadOnlyDictionary<string, string> data, string key)
    {
        return data.TryGetValue(key, out var value) ? ParseUtcTimestamp(value) : null;
    }

    public static DateTimeOffset? ParseUtcTimestamp(string? value) => DateTimeOffset.TryParse(value,
        CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed)
        ? parsed : null;

    private static string EventTypeName(int eventId)
    {
        return eventId switch
        {
            1 => "Process Create",
            2 => "File Create Time Changed",
            3 => "Network Connection",
            7 => "Image Loaded",
            10 => "Process Access",
            11 => "File Create",
            12 => "Registry Object Created/Deleted",
            13 => "Registry Value Set",
            17 => "Pipe Created",
            15 => "File Create Stream Hash",
            22 => "DNS Query",
            23 => "File Delete",
            25 => "Process Tampering",
            _ => "unknown"
        };
    }
}
