using RansomwareDefense.Agent.Alerts;

namespace RansomwareDefense.Agent.Response;

public interface IResponseEngine
{
    Task HandleAsync(AlertRecord alert, CancellationToken cancellationToken);
}
