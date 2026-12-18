using System.Globalization;
using Xunit;

namespace RansomwareDefense.Agent.Tests;

// The simulator and agent resolve the controller workspace from process-wide settings.
// Never change those settings while another test collection is running.
[CollectionDefinition(nameof(ControllerTestWorkspace), DisableParallelization = true)]
public sealed class ControllerWorkspaceCollection { }

internal sealed class ControllerTestWorkspace : IDisposable
{
    private const string ControllerFlag = "RANSOMWARE_DEFENSE_CONTROLLER_RUN";
    private readonly string _originalDirectory = Environment.CurrentDirectory;
    private readonly string? _originalFlag = Environment.GetEnvironmentVariable(ControllerFlag);
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("rd-");

    public string RunDirectory { get; }
    public string TargetDirectory => Path.Combine(RunDirectory, "test-files");

    public ControllerTestWorkspace()
    {
        var id = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_", CultureInfo.InvariantCulture)
            + Guid.NewGuid().ToString("N")[..8];
        RunDirectory = Path.Combine(_root.FullName, "artifacts", "controller_measurements", id);
        try
        {
            Directory.CreateDirectory(TargetDirectory);
            File.WriteAllText(Path.Combine(RunDirectory, "measurement_request.json"), "{}");
            Environment.CurrentDirectory = RunDirectory;
            Environment.SetEnvironmentVariable(ControllerFlag, "1");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void StageWorker()
    {
        // Use the worker built with the test project, in the controller's expected layout.
        const string worker = "RansomwareDefense.SafeWorker";
        var directory = Directory.CreateDirectory(Path.Combine(RunDirectory, "simulator", worker, "bin", "Debug", "net8.0"));
        foreach (var suffix in new[] { ".exe", ".dll", ".runtimeconfig.json", ".deps.json" })
            File.Copy(Path.Combine(AppContext.BaseDirectory, worker + suffix), Path.Combine(directory.FullName, worker + suffix));
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(ControllerFlag, _originalFlag);
        Environment.CurrentDirectory = _originalDirectory;
        _root.Delete(recursive: true);
    }
}
