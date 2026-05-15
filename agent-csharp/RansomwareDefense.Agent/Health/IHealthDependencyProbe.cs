namespace RansomwareDefense.Agent.Health;

public interface IHealthDependencyProbe
{
    Task<PythonApiHealthResult> CheckPythonApiAsync(string restEndpoint, CancellationToken cancellationToken);

    SysmonHealthResult CheckSysmonLog(string logName);

    int GetFeatureColumnCount();

    bool CheckLogsDirectoryWritable(string logPath, out string? warning);
}

public sealed record PythonApiHealthResult(bool Available, string Status, string? Warning = null);

public sealed record SysmonHealthResult(bool Available, string? Warning = null);
