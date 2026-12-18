using RansomwareDefense.SafeSimulator;
using RansomwareDefense.Measurements;

var scenario = args.Length > 0 ? args[0] : string.Empty;
if (string.IsNullOrWhiteSpace(scenario))
{
    Console.WriteLine("Usage: RansomwareDefense.SafeSimulator <scenario>");
    Console.WriteLine("Scenarios: init-test-directory, benign-small, benign-backup, benign-editor, benign-document-editing, benign-photo-import, benign-project-build, benign-log-rotation, benign-backup-large, suspicious-mass-write, suspicious-rename, controlled-real-encryption, controlled-real-encryption-restore, controlled-ransomware-like-advanced, advanced-ransomware-like, controlled-termination-demo");
    return 1;
}

try
{
    var delayMs = GetIntArgument(args, "--delay-ms", 50);
    var fileCount = GetIntArgument(args, "--file-count", 100);
    var targetDirectory = MeasurementTestDirectory.GetPath();
    var runner = new SafeSimulatorRunner(
        targetDirectory: targetDirectory,
        scenarioEventsLogPath: @"logs\simulator_events.jsonl",
        controlledEncryptionFileCount: fileCount,
        advancedSimulationFileCount: fileCount,
        controlledEncryptionWorkerDelay: TimeSpan.FromMilliseconds(Math.Clamp(delayMs, 0, 5000)),
        advancedSimulationWorkerDelay: TimeSpan.FromMilliseconds(Math.Clamp(delayMs, 0, 5000)));
    if (string.Equals(scenario, "init-test-directory", StringComparison.OrdinalIgnoreCase))
    {
        var markerPath = await runner.InitializeTestDirectoryAsync();
        Console.WriteLine($"Initialized test directory: {targetDirectory}");
        Console.WriteLine($"Safety marker: {markerPath}");
        return 0;
    }

    if (string.Equals(scenario, "controlled-real-encryption-restore", StringComparison.OrdinalIgnoreCase))
    {
        var report = await runner.RestoreControlledRealEncryptionAsync();
        Console.WriteLine($"Restore report written: {report.ReportPath}");
        Console.WriteLine($"Restored files: {report.RestoredFiles}");
        Console.WriteLine($"Failed restores: {report.FailedRestores}");
        Console.WriteLine($"Restore successful: {report.RestoreSuccessful}");
        return report.RestoreSuccessful ? 0 : 2;
    }

    var summary = await runner.RunAsync(scenario);

    Console.WriteLine();
    Console.WriteLine($"Finished scenario: {summary.Scenario}");
    Console.WriteLine($"Duration: {summary.DurationMs} ms");
    Console.WriteLine($"Files created: {summary.FilesCreated}");
    Console.WriteLine($"Files modified: {summary.FilesModified}");
    Console.WriteLine($"Files renamed: {summary.FilesRenamed}");
    Console.WriteLine($"Files deleted: {summary.FilesDeleted}");
    Console.WriteLine($"Summary written: {summary.SummaryPath}");
    return 0;
}
catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine(exception.Message);
    return 2;
}

static int GetIntArgument(string[] args, string name, int defaultValue)
{
    for (var index = 0; index < args.Length - 1; index++)
    {
        if (string.Equals(args[index], name, StringComparison.OrdinalIgnoreCase)
            && int.TryParse(args[index + 1], out var value))
        {
            return value;
        }
    }

    return defaultValue;
}
