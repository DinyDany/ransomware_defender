using System.Diagnostics.Eventing.Reader;
using System.Runtime.Versioning;
using System.Xml.Linq;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Attribution;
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
    RansomwareDefense.Agent.Alerts.AlertService alertService,
    ILogger<SysmonEventMonitor> logger) : BackgroundService
{
    private static readonly HashSet<int> SupportedEventIds = [1, 2, 3, 7, 10, 11, 13, 15, 22];
    private readonly AgentOptions _options = options.Value;
    private EventLogWatcher? _watcher;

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
            var query = new EventLogQuery(
                _options.SysmonLogName,
                PathType.LogName,
                "*[System[(EventID=1 or EventID=2 or EventID=3 or EventID=7 or EventID=10 or EventID=11 or EventID=13 or EventID=15 or EventID=22)]]");

            _watcher = new EventLogWatcher(query);
            _watcher.EventRecordWritten += OnEventRecordWritten;
            _watcher.Enabled = true;

            logger.LogInformation("Sysmon event monitor started for log {LogName}.", _options.SysmonLogName);
            await eventLogger.WriteAsync("sysmon_monitor_started", new { logName = _options.SysmonLogName }, stoppingToken);
            await Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown path.
        }
        catch (Exception exception) when (exception is EventLogNotFoundException or EventLogException or UnauthorizedAccessException)
        {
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
            if (_watcher is not null)
            {
                _watcher.EventRecordWritten -= OnEventRecordWritten;
                _watcher.Dispose();
            }
        }
    }

    private void OnEventRecordWritten(object? sender, EventRecordWrittenEventArgs args)
    {
        if (args.EventException is not null)
        {
            logger.LogWarning(args.EventException, "Sysmon event watcher reported an error.");
            return;
        }

        if (args.EventRecord is null)
        {
            return;
        }

        _ = HandleEventRecordAsync(args.EventRecord);
    }

    private async Task HandleEventRecordAsync(EventRecord eventRecord)
    {
        try
        {
            using (eventRecord)
            {
                var eventId = eventRecord.Id;
                if (!SupportedEventIds.Contains(eventId))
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
                    && string.Equals(_options.Model.Mode, "REST", StringComparison.OrdinalIgnoreCase))
                {
                    await ScoreAndLogSysmonDecisionAsync(record, features);
                }
            }
        }
        catch (Exception exception)
        {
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
                ? restModelScorer.ScoreSysmonFeatures(features)
                : new ModelScore(
                    0.1,
                    "REST scorer is not configured for Sysmon inference.",
                    "allow",
                    Source: "MOCK_FALLBACK_SYSMON");
            var decision = responsePolicy.Evaluate(score);

            await eventLogger.WriteAsync(
                "response_decision",
                SysmonDecisionPayloadFactory.Create(record, score, decision));
            await alertService.PublishSysmonAsync(record, features, score, decision);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Failed to score Sysmon event via REST model.");
            await eventLogger.WriteAsync(
                "response_decision",
                new
                {
                    source = "REST_UNAVAILABLE_SYSMON",
                    eventCode = record.EventCode,
                    eventType = record.EventType,
                    image = record.Image,
                    processId = record.ProcessId,
                    ransomware_probability = (double?)null,
                    threshold = (double?)null,
                    decision = "allow",
                    missing_features_count = (int?)null,
                    extra_features_count = (int?)null,
                    dryRun = _options.DryRun,
                    reason = exception.Message,
                    action = "DryRun: REST Sysmon inference unavailable; no process was stopped."
                });
        }
    }

    private static SysmonEventRecord ParseSysmonEvent(EventRecord eventRecord)
    {
        var data = ExtractEventData(eventRecord.ToXml());
        var eventId = eventRecord.Id;

        return new SysmonEventRecord
        {
            EventCode = eventId,
            EventType = EventTypeName(eventId),
            Image = Get(data, "Image"),
            CommandLine = Get(data, "CommandLine"),
            ParentImage = Get(data, "ParentImage"),
            ParentCommandLine = Get(data, "ParentCommandLine"),
            CurrentDirectory = Get(data, "CurrentDirectory"),
            Company = Get(data, "Company"),
            Description = Get(data, "Description"),
            Details = Get(data, "Details"),
            GrantedAccess = Get(data, "GrantedAccess"),
            ImageLoaded = Get(data, "ImageLoaded"),
            IntegrityLevel = Get(data, "IntegrityLevel"),
            IsExecutable = Get(data, "IsExecutable"),
            OriginalFileName = Get(data, "OriginalFileName"),
            User = Get(data, "User"),
            ProcessGuid = Get(data, "ProcessGuid"),
            ProcessId = GetInt(data, "ProcessId"),
            ParentProcessGuid = Get(data, "ParentProcessGuid"),
            ParentProcessId = GetInt(data, "ParentProcessId"),
            ParentUser = Get(data, "ParentUser"),
            TargetObject = Get(data, "TargetObject"),
            TargetImage = Get(data, "TargetImage"),
            TargetProcessGUID = Get(data, "TargetProcessGUID"),
            TargetProcessId = GetInt(data, "TargetProcessId"),
            TargetUser = Get(data, "TargetUser"),
            TerminalSessionId = GetInt(data, "TerminalSessionId"),
            SourceThreadId = GetInt(data, "SourceThreadId"),
            SourceUser = Get(data, "SourceUser"),
            Product = Get(data, "Product"),
            CallTrace = Get(data, "CallTrace"),
            Signature = Get(data, "Signature"),
            SignatureStatus = Get(data, "SignatureStatus"),
            Signed = Get(data, "Signed"),
            RuleName = Get(data, "RuleName"),
            Task = EventTypeName(eventId),
            UtcTime = GetDateTimeOffset(data, "UtcTime") ?? DateTimeOffset.UtcNow
        };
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

    private static int GetInt(IReadOnlyDictionary<string, string> data, string key)
    {
        return data.TryGetValue(key, out var value) && int.TryParse(value, out var parsed) ? parsed : 0;
    }

    private static DateTimeOffset? GetDateTimeOffset(IReadOnlyDictionary<string, string> data, string key)
    {
        return data.TryGetValue(key, out var value) && DateTimeOffset.TryParse(value, out var parsed) ? parsed : null;
    }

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
            13 => "Registry Value Set",
            15 => "File Create Stream Hash",
            22 => "DNS Query",
            _ => "unknown"
        };
    }
}
