using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using RansomwareDefense.Agent.Inference;
using RansomwareDefense.Agent.Response;

namespace RansomwareDefense.Agent.Monitoring;

// One instance per controller start. Never derive counters from historical measurement logs.
public sealed class ControllerSession
{
    private const int DetectionLimit = 10;
    private readonly object _sync = new();
    private readonly Queue<object> _detections = new(DetectionLimit);
    private readonly string? _modelHash;
    private readonly double _blockThreshold;
    private long _scored, _unavailable, _warnings, _blocks, _terminated, _unconfirmed;
    private bool _modelError;
    private object? _lastTermination;

    public string Id { get; }
    public bool Enforce => _modelHash is not null;
    public string Profile => Enforce ? "SilradProcessEventsEnforced" : "SilradProcessEvents";

    private ControllerSession(string id, string? modelHash = null, double blockThreshold = 0)
        => (Id, _modelHash, _blockThreshold) = (id, modelHash, blockThreshold);

    public static ControllerSession Parse(string[] args)
    {
        if (args.Length >= 3 && args[0] == "--controller-session" && Guid.TryParseExact(args[1], "N", out var id))
        {
            if (args.Length == 3 && args[2] == "observe") return new(id.ToString("N"));
            if (args.Length == 5 && args[2] == "enforce" && args[3].Length == 64 && args[3].All(Uri.IsHexDigit)
                && double.TryParse(args[4], NumberStyles.Float, CultureInfo.InvariantCulture, out var threshold)
                && threshold is > 0 and <= 1)
                return new(id.ToString("N"), args[3], threshold);
        }
        throw new ArgumentException("Invalid controller session.");
    }

    public void Validate(AgentOptions options)
    {
        var response = options.Response;
        if (options.Profile != Profile || options.DryRun != !Enforce || response.DryRun != !Enforce
            || response.AllowControlledTestTermination != Enforce || response.AllowProcessTermination
            || !response.EnableResponseEngine || !options.EnableSysmonEventMonitor || options.EnableFileActivityMonitor
            || options.MonitoringScope.Mode != "FullMachineLab" || !options.MonitoringScope.LabOnly
            || !options.MonitoringScope.RequireExplicitProfile || !options.Model.IsSequenceModel
            || options.Model.Mode != "REST" || options.Model.RestEndpoint != "http://127.0.0.1:8000/predict-process-events"
            || !options.SilradModel.Enabled || options.SilradModel.Aggregation.EnforcementEnabled
            || options.SilradModel.DecisionMode != (Enforce ? "MlEnforced" : "MlAdvisory"))
            throw new InvalidOperationException("The effective agent profile differs from the requested controller mode.");

        if (Enforce)
        {
            // Preserve the built-in exclusions even when the configuration supplies a custom list.
            response.NeverKillProcessNames = response.NeverKillProcessNames
                .Concat(new ResponseOptions().NeverKillProcessNames)
                .Concat(["python", "pythonw", "dotnet", "RansomwareDefense.Agent"])
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    public bool Accepts(ProcessEventPrediction prediction) => !Enforce || !prediction.Available
        || (prediction.ModelHash == _modelHash && prediction.BlockThreshold == _blockThreshold);

    public void RecordDecision(SysmonEventRecord record, string decision, double probability)
    {
        lock (_sync)
        {
            _modelError = decision == "unavailable";
            if (_modelError) { _unavailable++; return; }
            _scored++;
            if (decision == "warn") _warnings++;
            else if (decision == "block") _blocks++;
            else return;
            if (_detections.Count == DetectionLimit) _detections.Dequeue();
            _detections.Enqueue(new { at = DateTimeOffset.UtcNow, name = Path.GetFileName(record.Image),
                pid = record.ProcessId, decision, probability });
        }
    }

    public void RecordResponse(TerminationAttemptResult result)
    {
        if (!Enforce) return;
        lock (_sync)
        {
            if (result is { AttemptedRealAction: true, TerminationAllowed: true, RealActionResult: "controlled_test_process_terminated" })
            {
                _terminated++;
                _lastTermination = new { at = DateTimeOffset.UtcNow, name = result.TargetProcessName, pid = result.TargetProcessId };
            }
            else _unconfirmed++;
        }
    }

    public object Snapshot(MonitoringRuntimeStatus runtime)
    {
        lock (_sync)
        {
            var recent = _detections.Reverse().ToArray();
            return new
            {
                session = Id, pid = Environment.ProcessId, updated = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                profile = Profile, sysmon = runtime.SysmonListening, processing_error = runtime.HasFailures,
                received = runtime.SysmonReceived, scored = _scored, unavailable = _unavailable, model_error = _modelError,
                warnings = _warnings, blocks = _blocks, terminated = _terminated, unconfirmed = _unconfirmed,
                recent_detections = recent, last_detection = recent.FirstOrDefault(), last_termination = _lastTermination
            };
        }
    }
}

public sealed class ControllerStatusWriter(ControllerSession session, MonitoringRuntimeStatus runtime) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var directory = Directory.CreateDirectory(Path.Combine("logs", "controller", "jobs"));
        var path = Path.Combine(directory.FullName, session.Id + ".status");
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        do
        {
            await File.WriteAllBytesAsync(path + ".tmp", JsonSerializer.SerializeToUtf8Bytes(session.Snapshot(runtime)), stoppingToken);
            try { File.Move(path + ".tmp", path, overwrite: true); }
            // A concurrent Windows reader can briefly hold the previous file open.
            catch (IOException) when (File.Exists(path) && File.GetLastWriteTimeUtc(path) > DateTime.UtcNow.AddSeconds(-5)) { }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
