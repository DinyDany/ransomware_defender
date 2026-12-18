using Microsoft.Extensions.Options;

namespace RansomwareDefense.Agent.Monitoring;

public sealed class SysmonEventFilter(IOptions<AgentOptions> options)
{
    private readonly SysmonFilteringOptions _options = options.Value.SysmonFiltering;

    public SysmonEventFilterResult Evaluate(SysmonEventRecord record)
    {
        // ProcessMonitor opens newly started processes. Only exclude the agent as the source.
        if (record.ProcessId == Environment.ProcessId)
        {
            return new SysmonEventFilterResult(false, "Event originated from the monitoring agent.");
        }

        if (_options.IgnoreEventCodes.Contains(record.EventCode))
        {
            return new SysmonEventFilterResult(false, $"Event code {record.EventCode} is configured as ignored.");
        }

        if (_options.OnlyEvaluateEventCodes.Count > 0
            && !_options.OnlyEvaluateEventCodes.Contains(record.EventCode))
        {
            return new SysmonEventFilterResult(false, $"Event code {record.EventCode} is outside OnlyEvaluateEventCodes.");
        }

        if (StartsWithIgnoredImage(record.Image))
        {
            return new SysmonEventFilterResult(false, "Process image matches IgnoreImages.");
        }

        return new SysmonEventFilterResult(true, "Sysmon event accepted by filter.");
    }

    private bool StartsWithIgnoredImage(string? image)
    {
        if (string.IsNullOrWhiteSpace(image))
        {
            return false;
        }

        return _options.IgnoreImages.Any(prefix =>
            !string.IsNullOrWhiteSpace(prefix)
            && image.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }
}

public sealed record SysmonEventFilterResult(bool ShouldEvaluate, string Reason);
