namespace RansomwareDefense.Agent.Alerts;

public sealed class ConsoleUserNotifier : IUserNotifier
{
    public Task NotifyAsync(AlertRecord alert, CancellationToken cancellationToken)
    {
        var previousColor = Console.ForegroundColor;
        try
        {
            Console.ForegroundColor = string.Equals(alert.Severity, "high", StringComparison.OrdinalIgnoreCase)
                ? ConsoleColor.Red
                : ConsoleColor.Yellow;

            if (string.Equals(alert.Severity, "high", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine("============================================================");
            }

            Console.WriteLine($"ALERT severity={alert.Severity} source={alert.Source} decision={alert.Decision}");
            Console.WriteLine($"Reason: {alert.Reason}");
            Console.WriteLine($"Action: {alert.Action}");
            WriteFeature(alert, "total_events");
            WriteFeature(alert, "renamed_count");
            WriteFeature(alert, "changed_count");
            WriteFeature(alert, "estimated_write_intensity");

            if (string.Equals(alert.Severity, "high", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine("============================================================");
            }
        }
        finally
        {
            Console.ForegroundColor = previousColor;
        }

        return Task.CompletedTask;
    }

    private static void WriteFeature(AlertRecord alert, string key)
    {
        if (alert.Features is not null && alert.Features.TryGetValue(key, out var value))
        {
            Console.WriteLine($"{key}: {value}");
        }
    }
}
