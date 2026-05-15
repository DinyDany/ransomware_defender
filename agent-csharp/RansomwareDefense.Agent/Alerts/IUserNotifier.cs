namespace RansomwareDefense.Agent.Alerts;

public interface IUserNotifier
{
    Task NotifyAsync(AlertRecord alert, CancellationToken cancellationToken);
}
