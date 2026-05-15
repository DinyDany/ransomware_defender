using Microsoft.Extensions.Logging;

namespace RansomwareDefense.Agent.Alerts;

public sealed class WindowsToastNotifier(ILogger<WindowsToastNotifier> logger) : IUserNotifier
{
    public Task NotifyAsync(AlertRecord alert, CancellationToken cancellationToken)
    {
        logger.LogInformation(
            "Windows toast notification requested for {Severity} alert from {Source}, but toast notifications are not implemented in this DryRun prototype.",
            alert.Severity,
            alert.Source);
        return Task.CompletedTask;
    }
}
