using RansomwareDefense.Agent.Monitoring;

namespace RansomwareDefense.Agent.Features;

public sealed class ProcessEventWindowBuilder(int maxProcesses = 4096, TimeSpan? idleTimeout = null, ProcessEventSchema? schema = null)
{
    private readonly ProcessEventSchema _schema = schema ?? ProcessEventSchema.Default;
    private readonly Dictionary<string, Window> _windows = new(StringComparer.OrdinalIgnoreCase);
    private readonly TimeSpan _idleTimeout = idleTimeout ?? TimeSpan.FromMinutes(10);
    private readonly object _sync = new();
    public int TrackedProcessCount { get { lock (_sync) return _windows.Count; } }

    public ProcessEventSnapshot? Observe(SysmonEventRecord record, DateTimeOffset receivedAt)
    {
        var schema = _schema;
        if (string.IsNullOrWhiteSpace(record.ProcessGuid) || record.ProcessId <= 0 || !schema.EventCodes.Contains(record.EventCode))
            return null;
        lock (_sync)
        {
            // Identity is GUID based; PID is an additional consistency check.
            if (_windows.TryGetValue(record.ProcessGuid, out var existing)
                && (receivedAt - existing.LastSeen > _idleTimeout || existing.ProcessId != record.ProcessId))
                _windows.Remove(record.ProcessGuid);
            if (!_windows.TryGetValue(record.ProcessGuid, out var window))
            {
                if (_windows.Count >= Math.Max(1, maxProcesses))
                    _windows.Remove(_windows.MinBy(pair => pair.Value.LastSeen).Key);
                window = new Window(record.ProcessId);
                _windows.Add(record.ProcessGuid, window);
            }
            window.LastSeen = receivedAt;
            if (record.EventCode == 1) window.ProcessStartedAt = record.UtcTime == DateTimeOffset.MinValue ? null : record.UtcTime;
            window.Events.Enqueue(record.EventCode);
            if (window.Events.Count > schema.WindowEvents) window.Events.Dequeue();
            window.Observed++;
            if (window.Observed < schema.MinEvents || (window.Observed - schema.MinEvents) % schema.StrideEvents != 0)
                return null;
            return new ProcessEventSnapshot(schema.IsSequence ? new Dictionary<string, double>() : schema.BuildFeatures(window.Events),
                window.Observed, window.ProcessStartedAt, window.Events.ToArray());
        }
    }

    public void Reset() { lock (_sync) _windows.Clear(); }

    private sealed class Window(int processId)
    {
        public int ProcessId { get; } = processId;
        public Queue<int> Events { get; } = new();
        public long Observed { get; set; }
        public DateTimeOffset LastSeen { get; set; }
        public DateTimeOffset? ProcessStartedAt { get; set; }
    }
}

public sealed record ProcessEventSnapshot(IReadOnlyDictionary<string, double> Features, long ObservedEvents,
    DateTimeOffset? ProcessStartedAt, IReadOnlyList<int>? Events = null);
