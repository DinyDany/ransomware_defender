using System.Text.Json;
using RansomwareDefense.SafeSimulator;
using Xunit;

namespace RansomwareDefense.Agent.Tests;

[Trait("Category", "Integration")]
[Collection(nameof(ControllerTestWorkspace))]
public sealed class SafeSimulatorTests : IDisposable
{
    private readonly ControllerTestWorkspace _workspace = new();
    private string EventsLogPath => Path.Combine(_workspace.RunDirectory, "logs", "events.jsonl");

    [Fact]
    public void ValidateTargetDirectory_RejectsAnyDirectoryOutsideConfiguredTestFolder()
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            SafeSimulatorRunner.ValidateTargetDirectory(Path.GetTempPath()));

        Assert.Contains(_workspace.TargetDirectory, exception.Message);
        Assert.Throws<InvalidOperationException>(() => SafeSimulatorRunner.ValidateTargetDirectory(SafeSimulatorRunner.DefaultTargetDirectory));
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task BenignSmall_CreatesSummaryJson()
    {
        var runner = CreateRunner();

        var summary = await runner.RunAsync("benign-small");

        Assert.Equal("benign-small", summary.Scenario);
        Assert.Equal(10, summary.FilesCreated);
        Assert.Equal(5, summary.FilesModified);
        Assert.Equal(0, summary.FilesRenamed);
        Assert.True(File.Exists(summary.SummaryPath));
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(summary.SummaryPath));
        Assert.Equal(summary.RunId, document.RootElement.GetProperty("run_id").GetString());
        Assert.Equal("benign-small", document.RootElement.GetProperty("scenario").GetString());
        Assert.False(document.RootElement.GetProperty("uses_worker_process").GetBoolean());
        Assert.True(document.RootElement.TryGetProperty("worker_process_id", out var workerProcessId));
        Assert.Equal(JsonValueKind.Null, workerProcessId.ValueKind);

        var eventsLog = await File.ReadAllTextAsync(EventsLogPath);
        Assert.Contains("\"eventType\":\"simulator_scenario_start\"", eventsLog);
        Assert.Contains("\"eventType\":\"simulator_scenario_end\"", eventsLog);
        Assert.Contains($"\"run_id\":\"{summary.RunId}\"", eventsLog);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task SuspiciousMassWrite_SummaryContainsModifiedFiles()
    {
        var runner = CreateRunner();

        var summary = await runner.RunAsync("suspicious-mass-write");

        Assert.Equal("suspicious-mass-write", summary.Scenario);
        Assert.Equal(100, summary.FilesCreated);
        Assert.Equal(100, summary.FilesModified);
        Assert.True(File.Exists(summary.SummaryPath));

        var runDirectory = Path.Combine(
            _workspace.TargetDirectory,
            "SafeSimulator",
            summary.RunId);
        var extensions = Directory.GetFiles(runDirectory)
            .Select(Path.GetExtension)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
        Assert.True(extensions >= 3);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task SuspiciousRename_SummaryContainsRenamedFiles()
    {
        var runner = CreateRunner();

        var summary = await runner.RunAsync("suspicious-rename");

        Assert.Equal("suspicious-rename", summary.Scenario);
        Assert.Equal(100, summary.FilesCreated);
        Assert.True(summary.FilesRenamed >= 100);
        Assert.True(File.Exists(summary.SummaryPath));
    }

    [Fact]
    public void ControlledTerminationDemo_IsKnownScenario()
    {
        var plan = ScenarioPlan.FromName("controlled-termination-demo");

        Assert.Equal("controlled-termination-demo", plan.Name);
        Assert.Equal(100, plan.PlannedFileCount);
    }

    [Fact]
    public void ControlledRealEncryption_IsKnownSuspiciousScenario()
    {
        var plan = ScenarioPlan.FromName("controlled-real-encryption");

        Assert.Equal("controlled-real-encryption", plan.Name);
        Assert.Equal(100, plan.PlannedFileCount);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task ControlledRealEncryption_RefusesToRunWithoutSafetyMarker()
    {
        var runner = CreateRunner();
        Assert.Empty(Directory.EnumerateFileSystemEntries(_workspace.TargetDirectory));
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runner.RunAsync("controlled-real-encryption"));
        Assert.Equal("Safety marker missing. Refusing to run controlled encryption workload.", exception.Message);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_workspace.TargetDirectory));
    }

    [Fact]
    [Trait("Category", "Integration")]
    [Trait("Category", "LongRunning")]
    public async Task ControlledRealEncryption_CreatesEncryptedFilesAndRestoreMetadata()
    {
        _workspace.StageWorker();
        var runner = CreateRunner();
        await runner.InitializeTestDirectoryAsync();

        var summary = await runner.RunAsync("controlled-real-encryption");

        Assert.Equal("controlled-real-encryption", summary.Scenario);
        Assert.Equal(0, summary.WorkerExitCode);
        Assert.Equal(_workspace.TargetDirectory, summary.TargetDirectory);
        Assert.True(summary.RealEncryptionUsed);
        Assert.True(summary.RestoreAvailable);
        Assert.True(summary.SafetyMarkerVerified);
        Assert.Equal(".enc.test", summary.EncryptedExtension);
        Assert.Equal(5, summary.FilesEncrypted);
        Assert.True(File.Exists(summary.KeyMetadataPath));
        Assert.Equal(
            5,
            Directory.GetFiles(
                Path.Combine(_workspace.TargetDirectory, "SafeSimulator", summary.RunId),
                "*.enc.test").Length);
    }

    [Fact]
    [Trait("Category", "Integration")]
    [Trait("Category", "LongRunning")]
    public async Task ControlledRealEncryptionRestore_RestoresOriginalContent()
    {
        _workspace.StageWorker();
        var runner = CreateRunner();
        await runner.InitializeTestDirectoryAsync();
        Directory.CreateDirectory(Path.GetDirectoryName(EventsLogPath)!);
        await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(EventsLogPath)!, "current_measurement_context.json"),
            """{"measurement_id":"restore-parent"}""");
        var summary = await runner.RunAsync("controlled-real-encryption");
        var metadataJson = await File.ReadAllTextAsync(summary.KeyMetadataPath!);
        using var metadata = JsonDocument.Parse(metadataJson);
        var firstFile = metadata.RootElement.GetProperty("encrypted_files")[0];
        var originalPath = firstFile.GetProperty("original_path").GetString()!;
        var backupPath = firstFile.GetProperty("backup_path").GetString()!;
        var expectedContent = await File.ReadAllTextAsync(backupPath);

        var report = await runner.RestoreControlledRealEncryptionAsync();

        Assert.True(report.RestoreSuccessful);
        Assert.Equal("restore-parent", report.MeasurementId);
        Assert.Equal(summary.RunId, report.RunId);
        Assert.Equal(5, report.RestoredFiles);
        Assert.True(File.Exists(originalPath));
        Assert.Equal(expectedContent, await File.ReadAllTextAsync(originalPath));
        Assert.True(File.Exists(report.ReportPath));
    }

    [Fact]
    public async Task ControlledScenarioKeepsExistingMeasurementIdentity()
    {
        _workspace.StageWorker();
        var runner = CreateRunner();
        await runner.InitializeTestDirectoryAsync();
        Directory.CreateDirectory(Path.GetDirectoryName(EventsLogPath)!);
        var path = Path.Combine(Path.GetDirectoryName(EventsLogPath)!, "current_measurement_context.json");
        const string context = """{"measurement_id":"parent"}""";
        await File.WriteAllTextAsync(path, context);
        var summary = await runner.RunAsync("controlled-termination-demo");
        Assert.Equal(context, await File.ReadAllTextAsync(path));
        Assert.Equal("parent", summary.MeasurementId);
        Assert.NotEqual("parent", summary.RunId);
        Assert.Equal(Environment.ProcessId, summary.SimulatorProcessId);
    }

    [Fact]
    public void ControlledTerminationSummary_UsesWorkerProcess()
    {
        var summary = new SimulatorRunSummary(
            "run-controlled",
            "controlled-termination-demo",
            DateTimeOffset.Parse("2026-05-07T00:00:00Z"),
            DateTimeOffset.Parse("2026-05-07T00:00:10Z"),
            10000,
            0,
            0,
            0,
            0,
            SafeSimulatorRunner.DefaultTargetDirectory,
            "logs\\simulator_runs\\run-controlled.json",
            true,
            1234,
            "RansomwareDefense.SafeWorker",
            DateTimeOffset.Parse("2026-05-07T00:00:00Z"),
            @"C:\repo\RansomwareDefense.SafeWorker.exe",
            DateTimeOffset.Parse("2026-05-07T00:00:00Z"),
            1,
            true,
            "logs\\controlled_worker_state.json");

        var json = JsonSerializer.Serialize(summary);

        using var document = JsonDocument.Parse(json);
        Assert.True(document.RootElement.GetProperty("uses_worker_process").GetBoolean());
        Assert.Equal(1234, document.RootElement.GetProperty("worker_process_id").GetInt32());
        Assert.Equal("RansomwareDefense.SafeWorker", document.RootElement.GetProperty("worker_process_name").GetString());
    }

    [Theory]
    [InlineData("benign-document-editing", 18)]
    [InlineData("benign-photo-import", 60)]
    [InlineData("benign-project-build", 120)]
    [InlineData("benign-package-restore", 120)]
    [InlineData("benign-log-rotation", 30)]
    [InlineData("benign-backup-large", 150)]
    public void BenignBaselineScenarios_AreKnownScenarios(string scenario, int plannedFileCount)
    {
        var plan = ScenarioPlan.FromName(scenario);

        Assert.Equal(scenario, plan.Name);
        Assert.Equal(plannedFileCount, plan.PlannedFileCount);
    }

    public void Dispose() => _workspace.Dispose();

    private SafeSimulatorRunner CreateRunner()
    {
        return new SafeSimulatorRunner(
            _workspace.TargetDirectory,
            Path.Combine(_workspace.RunDirectory, "logs", "simulator_runs"),
            EventsLogPath,
            controlledEncryptionFileCount: 5,
            operationDelay: TimeSpan.Zero);
    }
}
