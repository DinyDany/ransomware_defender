using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Response;
using Xunit;

namespace RansomwareDefense.Agent.Tests;

public sealed class ControlledProcessTerminatorTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(Path.GetTempPath(), $"rd-controlled-termination-{Guid.NewGuid():N}");

    [Fact]
    public void Evaluate_AllowsSafeWorker_WhenControlledTerminationDemoIsEnabled()
    {
        var terminator = CreateTerminator(new ResponseOptions
        {
            DryRun = false,
            EnableResponseEngine = true,
            AllowProcessTermination = false,
            AllowControlledTestTermination = true,
            AllowedTestProcessNames = ["RansomwareDefense.SafeWorker"]
        });

        var result = terminator.Evaluate(
            "REST_SYSMON",
            1234,
            @"C:\repo\simulator\RansomwareDefense.SafeWorker\bin\Debug\net8.0\RansomwareDefense.SafeWorker.exe");

        Assert.True(result.TerminationAllowed);
        Assert.Equal("RansomwareDefense.SafeWorker", result.TargetProcessName);
        Assert.Equal(1234, result.TargetProcessId);
        Assert.Contains("RansomwareDefense.SafeWorker.exe", result.TargetProcessPath);
    }

    [Fact]
    public async Task Evaluate_LoadsSafeWorkerProcessIdFromControlledWorkerState_ForFileActivityBlock()
    {
        var statePath = Path.Combine(_tempDirectory, "controlled_worker_state.json");
        Directory.CreateDirectory(_tempDirectory);
        await File.WriteAllTextAsync(
            statePath,
            """
            {
              "scenario": "controlled-termination-demo",
              "worker_process_id": 4321,
              "worker_process_name": "RansomwareDefense.SafeWorker",
              "worker_executable_path": "C:\\repo\\simulator\\RansomwareDefense.SafeWorker\\bin\\Debug\\net8.0\\RansomwareDefense.SafeWorker.exe",
              "started_at": "2026-05-08T00:00:00Z",
              "allowed_for_controlled_termination": true
            }
            """);

        var terminator = CreateTerminator(
            new ResponseOptions
            {
                DryRun = false,
                EnableResponseEngine = true,
                AllowProcessTermination = false,
                AllowControlledTestTermination = true,
                AllowedTestProcessNames = ["RansomwareDefense.SafeWorker"]
            },
            controlledWorkerStatePath: statePath);

        var result = terminator.Evaluate("FILE_ACTIVITY_HEURISTIC", null, "file_activity_window");

        Assert.True(result.TerminationAllowed);
        Assert.Equal(4321, result.TargetProcessId);
        Assert.Equal("RansomwareDefense.SafeWorker", result.TargetProcessName);
        Assert.Contains("RansomwareDefense.SafeWorker.exe", result.TargetProcessPath);
    }

    [Fact]
    public void Evaluate_DeniesUnlistedProcess()
    {
        var terminator = CreateTerminator(new ResponseOptions
        {
            DryRun = false,
            EnableResponseEngine = true,
            AllowControlledTestTermination = true,
            AllowedTestProcessNames = ["RansomwareDefense.SafeWorker"]
        });

        var result = terminator.Evaluate("REST_SYSMON", 1234, @"C:\Windows\System32\notepad.exe");

        Assert.False(result.TerminationAllowed);
        Assert.Contains("not an allowed test process", result.TerminationReason);
    }

    [Fact]
    public void Evaluate_DeniesWhenDryRunIsTrue()
    {
        var terminator = CreateTerminator(new ResponseOptions
        {
            DryRun = true,
            EnableResponseEngine = true,
            AllowControlledTestTermination = true,
            AllowedTestProcessNames = ["RansomwareDefense.SafeWorker"]
        });

        var result = terminator.Evaluate(
            "REST_SYSMON",
            1234,
            @"C:\repo\simulator\RansomwareDefense.SafeWorker\bin\Debug\net8.0\RansomwareDefense.SafeWorker.exe");

        Assert.False(result.TerminationAllowed);
        Assert.Contains("DryRun prevents", result.TerminationReason);
    }

    [Fact]
    public void Evaluate_DeniesWhenControlledTerminationIsDisabled()
    {
        var terminator = CreateTerminator(new ResponseOptions
        {
            DryRun = false,
            EnableResponseEngine = true,
            AllowControlledTestTermination = false,
            AllowedTestProcessNames = ["RansomwareDefense.SafeWorker"]
        });

        var result = terminator.Evaluate(
            "REST_SYSMON",
            1234,
            @"C:\repo\simulator\RansomwareDefense.SafeWorker\bin\Debug\net8.0\RansomwareDefense.SafeWorker.exe");

        Assert.False(result.TerminationAllowed);
        Assert.Contains("disabled", result.TerminationReason);
    }

    [Fact]
    public async Task Evaluate_DemoSafeDoesNotAllowControlledEncryptionWorkerTermination()
    {
        var statePath = await WriteControlledEncryptionWorkerStateAsync(
            processName: "RansomwareDefense.SafeWorker",
            executablePath: @"C:\repo\simulator\RansomwareDefense.SafeWorker\bin\Debug\net8.0\RansomwareDefense.SafeWorker.exe",
            targetDirectory: @"C:\RansomwareDefenseTest",
            safetyMarkerVerified: true);
        var terminator = CreateTerminator(
            new ResponseOptions
            {
                DryRun = true,
                EnableResponseEngine = true,
                AllowControlledTestTermination = false,
                AllowedTestProcessNames = ["RansomwareDefense.SafeWorker"]
            },
            profile: "DemoSafe",
            controlledEncryptionWorkerStatePath: statePath);

        var result = terminator.Evaluate("FILE_ACTIVITY_HEURISTIC", null, "file_activity_window");

        Assert.False(result.TerminationAllowed);
        Assert.Contains("Controlled termination is only available", result.TerminationReason);
    }

    [Fact]
    public async Task Evaluate_ControlledEncryptionDemoAllowsOnlySafeWorkerWithSafetyState()
    {
        EnsureSafetyMarker();
        var statePath = await WriteControlledEncryptionWorkerStateAsync(
            processName: "RansomwareDefense.SafeWorker",
            executablePath: @"C:\repo\simulator\RansomwareDefense.SafeWorker\bin\Debug\net8.0\RansomwareDefense.SafeWorker.exe",
            targetDirectory: @"C:\RansomwareDefenseTest",
            safetyMarkerVerified: true);
        var terminator = CreateTerminator(
            new ResponseOptions
            {
                DryRun = false,
                EnableResponseEngine = true,
                AllowProcessTermination = false,
                AllowControlledTestTermination = true,
                AllowedTestProcessNames = ["RansomwareDefense.SafeWorker"]
            },
            profile: "ControlledEncryptionDemo",
            controlledEncryptionWorkerStatePath: statePath);

        var result = terminator.Evaluate("FILE_ACTIVITY_HEURISTIC", null, "file_activity_window");

        Assert.True(result.TerminationAllowed);
        Assert.Equal("RansomwareDefense.SafeWorker", result.TargetProcessName);
        Assert.Equal(9876, result.TargetProcessId);
    }

    [Fact]
    public async Task Evaluate_ControlledEncryptionDemoDeniesNonSafeWorker()
    {
        EnsureSafetyMarker();
        var statePath = await WriteControlledEncryptionWorkerStateAsync(
            processName: "notepad",
            executablePath: @"C:\Windows\System32\notepad.exe",
            targetDirectory: @"C:\RansomwareDefenseTest",
            safetyMarkerVerified: true);
        var terminator = CreateTerminator(
            new ResponseOptions
            {
                DryRun = false,
                EnableResponseEngine = true,
                AllowControlledTestTermination = true,
                AllowedTestProcessNames = ["RansomwareDefense.SafeWorker"]
            },
            profile: "ControlledEncryptionDemo",
            controlledEncryptionWorkerStatePath: statePath);

        var result = terminator.Evaluate("FILE_ACTIVITY_HEURISTIC", null, "file_activity_window");

        Assert.False(result.TerminationAllowed);
        Assert.Contains("not an allowed test process", result.TerminationReason);
    }

    [Fact]
    public async Task Evaluate_ControlledEncryptionDemoDeniesOutsideTargetDirectory()
    {
        EnsureSafetyMarker();
        var statePath = await WriteControlledEncryptionWorkerStateAsync(
            processName: "RansomwareDefense.SafeWorker",
            executablePath: @"C:\repo\simulator\RansomwareDefense.SafeWorker\bin\Debug\net8.0\RansomwareDefense.SafeWorker.exe",
            targetDirectory: @"C:\Users\KomPhone\Documents",
            safetyMarkerVerified: true);
        var terminator = CreateTerminator(
            new ResponseOptions
            {
                DryRun = false,
                EnableResponseEngine = true,
                AllowControlledTestTermination = true,
                AllowedTestProcessNames = ["RansomwareDefense.SafeWorker"]
            },
            profile: "ControlledEncryptionDemo",
            controlledEncryptionWorkerStatePath: statePath);

        var result = terminator.Evaluate("FILE_ACTIVITY_HEURISTIC", null, "file_activity_window");

        Assert.False(result.TerminationAllowed);
        Assert.Contains("target directory", result.TerminationReason);
    }

    [Fact]
    public async Task Evaluate_ControlledEncryptionDemoDeniesWrongExecutablePath()
    {
        EnsureSafetyMarker();
        var statePath = await WriteControlledEncryptionWorkerStateAsync(
            processName: "RansomwareDefense.SafeWorker",
            executablePath: @"C:\temp\RansomwareDefense.SafeWorker.exe",
            targetDirectory: @"C:\RansomwareDefenseTest",
            safetyMarkerVerified: true);
        var terminator = CreateTerminator(
            new ResponseOptions
            {
                DryRun = false,
                EnableResponseEngine = true,
                AllowControlledTestTermination = true,
                AllowedTestProcessNames = ["RansomwareDefense.SafeWorker"]
            },
            profile: "ControlledEncryptionDemo",
            controlledEncryptionWorkerStatePath: statePath);

        var result = terminator.Evaluate("FILE_ACTIVITY_HEURISTIC", null, "file_activity_window");

        Assert.False(result.TerminationAllowed);
        Assert.Contains("SafeWorker test binary", result.TerminationReason);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }

    private static ControlledProcessTerminator CreateTerminator(
        ResponseOptions responseOptions,
        string? controlledWorkerStatePath = null,
        string? controlledEncryptionWorkerStatePath = null,
        string profile = "ControlledTerminationDemo")
    {
        return new ControlledProcessTerminator(
            Options.Create(new AgentOptions
            {
                Profile = profile,
                DryRun = responseOptions.DryRun,
                ControlledWorkerStatePath = controlledWorkerStatePath ?? @"logs\controlled_worker_state.json",
                ControlledEncryptionWorkerStatePath = controlledEncryptionWorkerStatePath ?? @"logs\controlled_encryption_worker_state.json",
                Response = responseOptions
            }),
            NullLogger<ControlledProcessTerminator>.Instance);
    }

    private async Task<string> WriteControlledEncryptionWorkerStateAsync(
        string processName,
        string executablePath,
        string targetDirectory,
        bool safetyMarkerVerified)
    {
        var statePath = Path.Combine(_tempDirectory, "controlled_encryption_worker_state.json");
        Directory.CreateDirectory(_tempDirectory);
        await File.WriteAllTextAsync(
            statePath,
            $$"""
            {
              "scenario": "controlled-real-encryption",
              "worker_process_id": 9876,
              "worker_process_name": "{{processName}}",
              "worker_executable_path": "{{JsonEscape(executablePath)}}",
              "target_directory": "{{JsonEscape(targetDirectory)}}",
              "started_at": "2026-05-08T00:00:00Z",
              "allowed_for_controlled_termination": true,
              "safety_marker_verified": {{safetyMarkerVerified.ToString().ToLowerInvariant()}}
            }
            """);
        return statePath;
    }

    private static void EnsureSafetyMarker()
    {
        Directory.CreateDirectory(@"C:\RansomwareDefenseTest");
        var markerPath = @"C:\RansomwareDefenseTest\.ransomware_defense_test_marker";
        if (File.Exists(markerPath))
        {
            return;
        }

        File.WriteAllText(markerPath, "test marker");
    }

    private static string JsonEscape(string value)
    {
        return value.Replace(@"\", @"\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
    }
}
