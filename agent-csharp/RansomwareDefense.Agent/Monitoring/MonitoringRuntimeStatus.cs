using System.Collections.Concurrent;

namespace RansomwareDefense.Agent.Monitoring;

/// <summary>Counts accepted work, including loss that availability probes cannot detect.</summary>
public sealed class MonitoringRuntimeStatus
{
    private readonly ConcurrentDictionary<string, Source> _sources = new();
    private readonly ConcurrentDictionary<string, byte> _failures = new();
    public volatile bool SysmonListening;
    public long SysmonReceived => Interlocked.Read(ref Get("sysmon").Received);
    public void Received(string name) => Interlocked.Increment(ref Get(name).Received);
    public void Processed(string name, DateTimeOffset receivedAt, double maxLagSeconds = 10)
    {
        var source = Get(name);
        Interlocked.Increment(ref source.Processed);
        var lag = Math.Max(0, (DateTimeOffset.UtcNow - receivedAt).TotalSeconds);
        lock (source) source.MaxLagSeconds = Math.Max(source.MaxLagSeconds, lag);
        if (lag > maxLagSeconds) Fail($"{name}: processing lag exceeded {maxLagSeconds:0} seconds.");
    }
    public void Dropped(string name)
    {
        Interlocked.Increment(ref Get(name).Dropped);
        Fail($"{name}: events could not be queued.");
    }
    public void Overflow(string name)
    {
        Interlocked.Increment(ref Get(name).Overflows);
        Fail($"{name}: native event buffer overflow; some events were lost.");
    }
    public void Fail(string message) => _failures.TryAdd(message, 0);
    public bool HasFailures => !_failures.IsEmpty;
    public IReadOnlyList<string> Failures => _failures.Keys.Order().ToArray();
    public object Snapshot() => new
    {
        data_loss_or_processing_failure = HasFailures,
        failures = Failures,
        sources = _sources.ToDictionary(pair => pair.Key, pair => new
        {
            received = Interlocked.Read(ref pair.Value.Received),
            processed = Interlocked.Read(ref pair.Value.Processed),
            dropped = Interlocked.Read(ref pair.Value.Dropped),
            native_overflows = Interlocked.Read(ref pair.Value.Overflows),
            pending = Math.Max(0, Interlocked.Read(ref pair.Value.Received) - Interlocked.Read(ref pair.Value.Processed) - Interlocked.Read(ref pair.Value.Dropped)),
            max_processing_lag_seconds = pair.Value.MaxLagSeconds
        })
    };
    private Source Get(string name) => _sources.GetOrAdd(name, _ => new Source());
    private sealed class Source
    {
        public long Received, Processed, Dropped, Overflows;
        public double MaxLagSeconds;
    }
}
