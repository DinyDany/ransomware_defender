using System.Text.Json;
using Microsoft.Extensions.Logging;
using RansomwareDefense.Agent.Features;
using RansomwareDefense.Agent.Monitoring;

namespace RansomwareDefense.Agent.Health;

public sealed class DefaultHealthDependencyProbe(
    FeatureColumnProvider featureColumnProvider,
    ILogger<DefaultHealthDependencyProbe> logger) : IHealthDependencyProbe
{
    private static readonly HttpClient HttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(3)
    };

    public async Task<PythonApiHealthResult> CheckPythonApiAsync(
        string restEndpoint,
        CancellationToken cancellationToken)
    {
        try
        {
            var healthUri = BuildHealthUri(restEndpoint);
            using var response = await HttpClient.GetAsync(healthUri, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return new PythonApiHealthResult(false, response.StatusCode.ToString(), "Python API is not available; REST_SYSMON scoring may be unavailable.");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var status = document.RootElement.TryGetProperty("status", out var statusElement)
                ? statusElement.GetString() ?? "ok"
                : "ok";
            return new PythonApiHealthResult(true, status);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Python API health check failed.");
            return new PythonApiHealthResult(false, "unavailable", "Python API is not available; REST_SYSMON scoring may be unavailable.");
        }
    }

    public SysmonHealthResult CheckSysmonLog(string logName)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new SysmonHealthResult(false, "Sysmon log is not available.");
        }

        var available = SysmonEventMonitor.TryCheckLogAvailability(logName, out var reason);
        return available
            ? new SysmonHealthResult(true)
            : new SysmonHealthResult(false, "Sysmon log is not available.");
    }

    public int GetFeatureColumnCount()
    {
        return featureColumnProvider.GetFeatureColumns().Count;
    }

    public bool CheckLogsDirectoryWritable(string logPath, out string? warning)
    {
        warning = null;
        try
        {
            var path = Path.GetFullPath(logPath);
            var directory = Path.GetDirectoryName(path);
            if (string.IsNullOrWhiteSpace(directory))
            {
                directory = Directory.GetCurrentDirectory();
            }

            Directory.CreateDirectory(directory);
            var probePath = Path.Combine(directory, $".health-write-{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probePath, "ok");
            File.Delete(probePath);
            return true;
        }
        catch (Exception exception)
        {
            warning = $"Logs directory is not writable: {exception.Message}";
            return false;
        }
    }

    private static Uri BuildHealthUri(string restEndpoint)
    {
        var endpoint = new Uri(restEndpoint);
        return new UriBuilder(endpoint)
        {
            Path = "/health",
            Query = string.Empty
        }.Uri;
    }
}
