using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RansomwareDefense.SafeSimulator;

public sealed class SafeSimulatorRunner
{
    public const string DefaultTargetDirectory = RansomwareDefense.Measurements.MeasurementTestDirectory.DefaultPath;
    public const string SafetyMarkerFileName = ".ransomware_defense_test_marker";
    public const string EncryptedExtension = ".enc.test";
    public const string AdvancedEncryptedExtension = ".lockedtest";
    public const int ControlledEncryptionFileCount = 100;
    private const int ControlledEncryptionMaxFileCount = 100;
    private const int AdvancedSimulationMaxFileCount = 500;
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };
    private static readonly JsonSerializerOptions EventSerializerOptions = new(JsonSerializerDefaults.Web);

    private readonly string _targetDirectory;
    private readonly string _summaryDirectory;
    private readonly string _eventsLogPath;
    private readonly string _scenarioEventsLogPath;
    private readonly string _scenarioContextPath;
    private readonly string _measurementContextPath;
    private readonly string _controlledWorkerStatePath;
    private readonly string _controlledEncryptionWorkerStatePath;
    private readonly string _encryptionMetadataDirectory;
    private readonly string _advancedSimulationMetadataDirectory;
    private readonly string _advancedSimulationReportPath;
    private readonly string _restoreReportPath;
    private readonly int _controlledEncryptionFileCount;
    private readonly int _advancedSimulationFileCount;
    private readonly TimeSpan _controlledEncryptionWorkerDelay;
    private readonly TimeSpan _advancedSimulationWorkerDelay;
    private readonly TimeSpan _operationDelay;

    public SafeSimulatorRunner(
        string targetDirectory = DefaultTargetDirectory,
        string summaryDirectory = @"logs\simulator_runs",
        string eventsLogPath = @"logs\events.jsonl",
        int controlledEncryptionFileCount = ControlledEncryptionFileCount,
        int advancedSimulationFileCount = ControlledEncryptionFileCount,
        TimeSpan? controlledEncryptionWorkerDelay = null,
        TimeSpan? advancedSimulationWorkerDelay = null,
        TimeSpan? operationDelay = null,
        string? scenarioEventsLogPath = null)
    {
        _targetDirectory = ValidateTargetDirectory(targetDirectory);
        _summaryDirectory = summaryDirectory;
        _eventsLogPath = eventsLogPath;
        _scenarioEventsLogPath = scenarioEventsLogPath ?? eventsLogPath;
        _scenarioContextPath = Path.Combine(
            Path.GetDirectoryName(Path.GetFullPath(eventsLogPath)) ?? "logs",
            "current_scenario_context.json");
        _measurementContextPath = Path.Combine(
            Path.GetDirectoryName(Path.GetFullPath(eventsLogPath)) ?? "logs",
            "current_measurement_context.json");
        _controlledWorkerStatePath = Path.Combine(
            Path.GetDirectoryName(Path.GetFullPath(eventsLogPath)) ?? "logs",
            "controlled_worker_state.json");
        _controlledEncryptionWorkerStatePath = Path.Combine(
            Path.GetDirectoryName(Path.GetFullPath(eventsLogPath)) ?? "logs",
            "controlled_encryption_worker_state.json");
        _encryptionMetadataDirectory = Path.Combine(
            Path.GetDirectoryName(Path.GetFullPath(eventsLogPath)) ?? "logs",
            "encryption_test");
        _advancedSimulationMetadataDirectory = Path.Combine(
            Path.GetDirectoryName(Path.GetFullPath(eventsLogPath)) ?? "logs",
            "advanced_ransomware_like");
        _advancedSimulationReportPath = Path.Combine(
            Path.GetDirectoryName(Path.GetFullPath(eventsLogPath)) ?? "logs",
            "advanced_ransomware_like_report.json");
        _restoreReportPath = Path.Combine(
            Path.GetDirectoryName(Path.GetFullPath(eventsLogPath)) ?? "logs",
            "controlled_encryption_restore_report.json");
        _controlledEncryptionFileCount = Math.Clamp(
            controlledEncryptionFileCount,
            1,
            ControlledEncryptionMaxFileCount);
        _advancedSimulationFileCount = Math.Clamp(
            advancedSimulationFileCount,
            1,
            AdvancedSimulationMaxFileCount);
        _controlledEncryptionWorkerDelay = controlledEncryptionWorkerDelay ?? TimeSpan.FromMilliseconds(50);
        _advancedSimulationWorkerDelay = advancedSimulationWorkerDelay ?? TimeSpan.FromMilliseconds(20);
        _operationDelay = operationDelay ?? TimeSpan.FromMilliseconds(50);
    }

    public async Task<string> InitializeTestDirectoryAsync(CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(_targetDirectory);
        var markerPath = GetSafetyMarkerPath();
        RansomwareDefense.Measurements.MeasurementTestDirectory.RejectReparsePoints(markerPath);
        await File.WriteAllTextAsync(
            markerPath,
            "RansomwareDefense controlled test directory marker. This directory is reserved for safe simulator data only."
                + Environment.NewLine,
            cancellationToken);
        return markerPath;
    }

    public async Task<ControlledEncryptionRestoreReport> RestoreControlledRealEncryptionAsync(
        CancellationToken cancellationToken = default)
    {
        VerifyControlledEncryptionSafety();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_restoreReportPath)) ?? "logs");

        var metadataPath = GetLatestKeyMetadataPath();
        var checkedAt = DateTimeOffset.UtcNow;
        if (metadataPath is null)
        {
            var missingReport = new ControlledEncryptionRestoreReport(
                "unknown",
                0,
                0,
                false,
                checkedAt,
                Path.GetFullPath(_restoreReportPath));
            await WriteJsonAsync(_restoreReportPath, missingReport, cancellationToken);
            return missingReport;
        }

        var metadata = JsonSerializer.Deserialize<ControlledEncryptionKeyMetadata>(
            await File.ReadAllTextAsync(metadataPath, cancellationToken),
            SerializerOptions) ?? throw new InvalidOperationException("Controlled encryption metadata is invalid.");

        var restored = 0;
        var failed = 0;
        var key = Convert.FromBase64String(metadata.Key);

        foreach (var file in metadata.EncryptedFiles.Take(ControlledEncryptionMaxFileCount))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                EnsurePathInsideTarget(file.OriginalPath);
                EnsurePathInsideTarget(file.EncryptedPath);
                if (!File.Exists(file.EncryptedPath))
                {
                    failed++;
                    continue;
                }

                var iv = Convert.FromBase64String(file.Iv);
                var cipherBytes = await File.ReadAllBytesAsync(file.EncryptedPath, cancellationToken);
                var plainBytes = DecryptAes(cipherBytes, key, iv);
                await File.WriteAllBytesAsync(file.OriginalPath, plainBytes, cancellationToken);
                restored++;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or CryptographicException or FormatException or InvalidOperationException)
            {
                failed++;
            }
        }

        // Bind only to the worker that produced this exact restore set.
        string? restoreMeasurementId = null;
        if (File.Exists(_controlledEncryptionWorkerStatePath))
        {
            using var state = JsonDocument.Parse(await File.ReadAllTextAsync(_controlledEncryptionWorkerStatePath, cancellationToken));
            if (state.RootElement.TryGetProperty("run_id", out var run) && run.GetString() == metadata.RunId
                && state.RootElement.TryGetProperty("measurement_id", out var measurement))
                restoreMeasurementId = measurement.GetString();
        }
        var report = new ControlledEncryptionRestoreReport(
            metadata.RunId,
            restored,
            failed,
            failed == 0 && restored == metadata.EncryptedFiles.Count,
            checkedAt,
            Path.GetFullPath(_restoreReportPath), restoreMeasurementId);
        await WriteJsonAsync(_restoreReportPath, report, cancellationToken);
        return report;
    }

    public async Task<SimulatorRunSummary> RunAsync(
        string scenario,
        CancellationToken cancellationToken = default)
    {
        var plan = ScenarioPlan.FromName(scenario);
        PrintSafetyNotice(plan);

        if (string.Equals(plan.Name, "controlled-real-encryption", StringComparison.OrdinalIgnoreCase)
            || string.Equals(plan.Name, "controlled-ransomware-like-advanced", StringComparison.OrdinalIgnoreCase)
            || string.Equals(plan.Name, "advanced-ransomware-like", StringComparison.OrdinalIgnoreCase))
        {
            VerifyControlledEncryptionSafety();
        }

        Directory.CreateDirectory(_targetDirectory);
        Directory.CreateDirectory(_summaryDirectory);

        var startedAt = DateTimeOffset.UtcNow;
        var runId = $"{startedAt:yyyyMMddHHmmssfff}_{plan.Name}";
        var measurementContext = await TryReadMeasurementContextAsync(cancellationToken);
        await WriteScenarioContextAsync(plan, runId, startedAt, cancellationToken);
        var ownsMeasurement = measurementContext is null &&
            string.Equals(plan.Name, "controlled-termination-demo", StringComparison.OrdinalIgnoreCase);
        if (ownsMeasurement)
        {
            await WriteMeasurementContextAsync(plan, runId, startedAt, null, cancellationToken);
            measurementContext ??= new MeasurementContext(
                runId,
                "Controlled termination demo",
                "Controlled termination demo");
        }

        await WriteEventAsync(
            "simulator_scenario_start",
            new
            {
                scenario = plan.Name,
                run_id = runId,
                simulator_process_id = Environment.ProcessId,
                measurement_id = measurementContext?.MeasurementId,
                measurement_name = measurementContext?.MeasurementName,
                measurement_type = measurementContext?.MeasurementType,
                target_directory = _targetDirectory,
                started_at = startedAt
            },
            cancellationToken);

        var stopwatch = Stopwatch.StartNew();
        var context = new ScenarioContext(
            plan,
            CreateRunDirectory(runId),
            _operationDelay,
            measurementContext,
            cancellationToken);

        EnsurePathInsideTarget(context.RunDirectory);
        Directory.CreateDirectory(context.RunDirectory);
        var worker = await ExecuteScenarioAsync(context);
        var encryptionResult = context.ControlledEncryptionResult;

        stopwatch.Stop();
        var finishedAt = DateTimeOffset.UtcNow;
        var summary = new SimulatorRunSummary(
            runId,
            plan.Name,
            startedAt,
            finishedAt,
            stopwatch.ElapsedMilliseconds,
            context.FilesCreated,
            context.FilesModified,
            context.FilesRenamed,
            context.FilesDeleted,
            _targetDirectory,
            string.Empty,
            worker is not null,
            worker?.ProcessId,
            worker?.ProcessName,
            worker?.ProcessStartTime,
            worker?.ExecutablePath,
            worker?.StartedAt,
            worker?.ExitCode,
            worker?.WasTerminated,
            worker?.ControlledWorkerStatePath)
        {
            MeasurementId = measurementContext?.MeasurementId,
            SimulatorProcessId = Environment.ProcessId,
            MeasurementName = measurementContext?.MeasurementName,
            MeasurementType = measurementContext?.MeasurementType,
            SafetyMarkerVerified = encryptionResult?.SafetyMarkerVerified,
            EncryptionUsed = encryptionResult?.EncryptionUsed,
            EncryptionAlgorithm = encryptionResult?.EncryptionAlgorithm,
            RealEncryptionUsed = encryptionResult?.RealEncryptionUsed,
            FilesEncrypted = encryptionResult?.FilesEncrypted,
            RestoreAvailable = encryptionResult?.RestoreAvailable,
            KeyMetadataPath = encryptionResult?.KeyMetadataPath,
            EncryptedExtension = encryptionResult?.EncryptedExtension,
            SafetyNotice = encryptionResult?.SafetyNotice,
            AdvancedSimulationReportPath = context.AdvancedSimulationReport?.ReportPath,
            AdvancedRestoreSuccessful = context.AdvancedSimulationReport?.RestoreSuccessful
        };

        var summaryPath = await WriteSummaryAsync(summary, cancellationToken);
        await WriteEventAsync(
            "simulator_scenario_end",
            new
            {
                scenario = plan.Name,
                run_id = runId,
                measurement_id = measurementContext?.MeasurementId,
                measurement_name = measurementContext?.MeasurementName,
                measurement_type = measurementContext?.MeasurementType,
                finished_at = finishedAt,
                summary_path = summaryPath
            },
            cancellationToken);
        await MarkScenarioContextFinishedAsync(plan, runId, startedAt, finishedAt, cancellationToken);
        if (ownsMeasurement)
        {
            await WriteMeasurementContextAsync(plan, runId, startedAt, finishedAt, cancellationToken);
        }

        return summary with { SummaryPath = summaryPath };
    }

    public static string ValidateTargetDirectory(string targetDirectory)
    {
        var fullPath = Path.GetFullPath(targetDirectory.Trim());
        var allowedPath = Path.GetFullPath(RansomwareDefense.Measurements.MeasurementTestDirectory.GetPath());
        if (!string.Equals(
                TrimTrailingSeparator(fullPath),
                TrimTrailingSeparator(allowedPath),
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"SafeSimulator can only use the configured test directory: {allowedPath}");
        }

        return allowedPath;
    }

    private async Task<WorkerRunResult?> ExecuteScenarioAsync(ScenarioContext context)
    {
        switch (context.Plan.Name)
        {
            case "benign-small":
                await RunBenignSmallAsync(context);
                return null;
            case "benign-backup":
                await RunBenignBackupAsync(context);
                return null;
            case "benign-editor":
                await RunBenignEditorAsync(context);
                return null;
            case "benign-document-editing":
                await RunBenignDocumentEditingAsync(context);
                return null;
            case "benign-photo-import":
                await RunBenignPhotoImportAsync(context);
                return null;
            case "benign-project-build":
                await RunBenignProjectBuildAsync(context);
                return null;
            case "benign-package-restore":
                await RunBenignPackageRestoreAsync(context);
                return null;
            case "benign-log-rotation":
                await RunBenignLogRotationAsync(context);
                return null;
            case "benign-backup-large":
                await RunBenignBackupLargeAsync(context);
                return null;
            case "suspicious-mass-write":
                await RunSuspiciousMassWriteAsync(context);
                return null;
            case "suspicious-rename":
                await RunSuspiciousRenameAsync(context);
                return null;
            case "controlled-real-encryption":
                return await RunControlledRealEncryptionAsync(context);
            case "controlled-ransomware-like-advanced":
            case "advanced-ransomware-like":
                return await RunAdvancedRansomwareLikeAsync(context);
            case "controlled-termination-demo":
                return await RunControlledTerminationDemoAsync(context);
            default:
                throw new ArgumentException($"Unknown scenario: {context.Plan.Name}");
        }
    }

    private async Task RunBenignSmallAsync(ScenarioContext context)
    {
        var files = await CreateTextFilesAsync(context, 10, ".txt", "benign small file");
        foreach (var file in files.Take(5))
        {
            await AppendTextAsync(context, file, "small user edit");
        }
    }

    private async Task RunBenignBackupAsync(ScenarioContext context)
    {
        var files = await CreateTextFilesAsync(context, 100, ".dat", "benign backup source");
        var backupDirectory = Path.Combine(context.RunDirectory, "Backup");
        Directory.CreateDirectory(backupDirectory);

        foreach (var file in files)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            var destination = Path.Combine(backupDirectory, Path.GetFileName(file));
            File.Copy(file, destination, overwrite: false);
            context.FilesCreated++;
            await DelayAsync(context);
        }
    }

    private async Task RunBenignEditorAsync(ScenarioContext context)
    {
        var files = await CreateTextFilesAsync(context, 20, ".md", "draft document");
        for (var round = 0; round < 4; round++)
        {
            var batch = files.Skip(round * 5).Take(5);
            foreach (var file in batch)
            {
                await AppendTextAsync(context, file, $"editor autosave round {round}");
            }

            await PauseBetweenEditorBatchesAsync(context);
        }
    }

    private async Task RunBenignDocumentEditingAsync(ScenarioContext context)
    {
        var documentsDirectory = Path.Combine(context.RunDirectory, "Documents");
        Directory.CreateDirectory(documentsDirectory);
        var files = await CreateTextFilesInDirectoryAsync(
            context,
            documentsDirectory,
            18,
            ".txt",
            "benign document draft");

        for (var round = 0; round < 3; round++)
        {
            foreach (var file in files.Skip(round * 6).Take(6))
            {
                await AppendTextAsync(context, file, $"small document edit round {round}");
            }

            await PauseBetweenEditorBatchesAsync(context);
        }
    }

    private async Task RunBenignPhotoImportAsync(ScenarioContext context)
    {
        var extensions = new[] { ".jpg", ".png", ".heic" };
        for (var album = 1; album <= 4; album++)
        {
            var albumDirectory = Path.Combine(context.RunDirectory, $"Album-{album:D2}");
            Directory.CreateDirectory(albumDirectory);
            for (var index = 1; index <= 15; index++)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                var extension = extensions[(index - 1) % extensions.Length];
                var path = Path.Combine(albumDirectory, $"IMG_{album:D2}_{index:D4}{extension}");
                await File.WriteAllTextAsync(
                    path,
                    $"benign photo import placeholder{Environment.NewLine}album={album}{Environment.NewLine}index={index}{Environment.NewLine}",
                    context.CancellationToken);
                context.FilesCreated++;
                await DelayAsync(context);
            }
        }
    }

    private async Task RunBenignProjectBuildAsync(ScenarioContext context)
    {
        var buildDirectories = new[]
        {
            Path.Combine(context.RunDirectory, "obj"),
            Path.Combine(context.RunDirectory, "obj", "Debug"),
            Path.Combine(context.RunDirectory, "bin", "Debug"),
            Path.Combine(context.RunDirectory, ".cache"),
            Path.Combine(context.RunDirectory, "tmp"),
            Path.Combine(context.RunDirectory, "dist"),
            Path.Combine(context.RunDirectory, "build", "generated")
        };
        var extensions = new[] { ".tmp", ".cache", ".dll", ".pdb", ".obj", ".json", ".log" };
        var files = new List<string>();

        foreach (var directory in buildDirectories)
        {
            Directory.CreateDirectory(directory);
            for (var index = 1; index <= 18; index++)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                var extension = extensions[(index - 1) % extensions.Length];
                var path = Path.Combine(directory, $"build-artifact-{index:D4}{extension}");
                await File.WriteAllTextAsync(
                    path,
                    $"benign build artifact placeholder{Environment.NewLine}index={index}{Environment.NewLine}",
                    context.CancellationToken);
                context.FilesCreated++;
                files.Add(path);
                await DelayAsync(context);
            }
        }

        foreach (var file in files.Take(70))
        {
            await AppendTextAsync(context, file, "incremental build cache update");
        }
    }

    private async Task RunBenignPackageRestoreAsync(ScenarioContext context)
    {
        var restoreDirectories = new[]
        {
            Path.Combine(context.RunDirectory, "packages"),
            Path.Combine(context.RunDirectory, "packages", "cache"),
            Path.Combine(context.RunDirectory, "node_modules", ".cache"),
            Path.Combine(context.RunDirectory, "node_modules", "library-a"),
            Path.Combine(context.RunDirectory, "target", "restore"),
            Path.Combine(context.RunDirectory, "tmp", "package-restore")
        };
        var extensions = new[] { ".json", ".cache", ".tmp", ".dll", ".pdb", ".log", ".txt" };
        var files = new List<string>();

        foreach (var directory in restoreDirectories)
        {
            Directory.CreateDirectory(directory);
            for (var index = 1; index <= 20; index++)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                var extension = extensions[(index - 1) % extensions.Length];
                var path = Path.Combine(directory, $"package-item-{index:D4}{extension}");
                await File.WriteAllTextAsync(
                    path,
                    $"benign package restore placeholder{Environment.NewLine}index={index}{Environment.NewLine}",
                    context.CancellationToken);
                context.FilesCreated++;
                files.Add(path);
                await DelayAsync(context);
            }
        }

        foreach (var file in files.Take(60))
        {
            await AppendTextAsync(context, file, "benign package metadata/cache update");
        }
    }

    private async Task RunBenignLogRotationAsync(ScenarioContext context)
    {
        var logDirectory = Path.Combine(context.RunDirectory, "Logs");
        Directory.CreateDirectory(logDirectory);
        var logs = await CreateTextFilesInDirectoryAsync(
            context,
            logDirectory,
            30,
            ".log",
            "benign application log");

        foreach (var log in logs)
        {
            await AppendTextAsync(context, log, "normal log append");
        }

        foreach (var log in logs.Take(6))
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            var rotated = $"{log}.1";
            File.Move(log, rotated);
            context.FilesRenamed++;
            await DelayAsync(context);
        }
    }

    private async Task RunBenignBackupLargeAsync(ScenarioContext context)
    {
        var sourceDirectory = Path.Combine(context.RunDirectory, "Source");
        var backupDirectories = new[]
        {
            Path.Combine(context.RunDirectory, "Backup-A"),
            Path.Combine(context.RunDirectory, "Backup-B"),
            Path.Combine(context.RunDirectory, "Backup-C")
        };
        Directory.CreateDirectory(sourceDirectory);
        foreach (var directory in backupDirectories)
        {
            Directory.CreateDirectory(directory);
        }

        var files = await CreateTextFilesInDirectoryAsync(
            context,
            sourceDirectory,
            150,
            ".dat",
            "benign large backup source");

        for (var index = 0; index < files.Count; index++)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            var destinationDirectory = backupDirectories[index % backupDirectories.Length];
            var destination = Path.Combine(destinationDirectory, Path.GetFileName(files[index]));
            File.Copy(files[index], destination, overwrite: false);
            context.FilesCreated++;
            await DelayAsync(context);
        }
    }

    private async Task RunSuspiciousMassWriteAsync(ScenarioContext context)
    {
        var files = await CreateTextFilesWithExtensionsAsync(
            context,
            100,
            [".txt", ".md", ".json", ".csv"],
            "mass write test source");
        foreach (var file in files)
        {
            await AppendTextAsync(context, file, "harmless high-volume write pattern");
        }
    }

    private async Task RunSuspiciousRenameAsync(ScenarioContext context)
    {
        var files = await CreateTextFilesAsync(context, 100, ".txt", "rename test source");
        var renamedFiles = new List<(string Original, string Renamed)>();

        foreach (var file in files)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            var renamed = Path.ChangeExtension(file, ".lockedtest");
            File.Move(file, renamed);
            renamedFiles.Add((file, renamed));
            context.FilesRenamed++;
            await DelayAsync(context);
        }

        foreach (var (original, renamed) in renamedFiles)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            File.Move(renamed, original);
            context.FilesRenamed++;
            await DelayAsync(context);
        }
    }

    private async Task<WorkerRunResult> RunControlledRealEncryptionAsync(ScenarioContext context)
    {
        VerifyControlledEncryptionSafety();
        Directory.CreateDirectory(_encryptionMetadataDirectory);
        var workerPath = FindSafeWorkerExecutable();
        var metadataPath = Path.GetFullPath(Path.Combine(
            _encryptionMetadataDirectory,
            $"{context.RunId}_key_metadata.json"));
        var startedAt = DateTimeOffset.UtcNow;
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = workerPath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        process.StartInfo.ArgumentList.Add("controlled-real-encryption-worker");
        process.StartInfo.ArgumentList.Add("--run-directory");
        process.StartInfo.ArgumentList.Add(context.RunDirectory);
        process.StartInfo.ArgumentList.Add("--metadata-directory");
        process.StartInfo.ArgumentList.Add(_encryptionMetadataDirectory);
        process.StartInfo.ArgumentList.Add("--delay-ms");
        process.StartInfo.ArgumentList.Add(Math.Clamp(
            (int)Math.Round(_controlledEncryptionWorkerDelay.TotalMilliseconds),
            0,
            5000).ToString(System.Globalization.CultureInfo.InvariantCulture));
        process.StartInfo.ArgumentList.Add("--file-count");
        process.StartInfo.ArgumentList.Add(_controlledEncryptionFileCount.ToString(System.Globalization.CultureInfo.InvariantCulture));

        process.Start();
        Console.WriteLine($"Started controlled encryption SafeWorker processId={process.Id}");
        await WriteControlledEncryptionWorkerStateAsync(
            process.Id,
            context.RunId,
            context.MeasurementContext?.MeasurementId,
            workerPath,
            startedAt,
            "controlled-real-encryption",
            context.CancellationToken);
        _ = Task.Run(async () =>
        {
            while (!process.StandardOutput.EndOfStream)
            {
                var line = await process.StandardOutput.ReadLineAsync(context.CancellationToken);
                if (!string.IsNullOrWhiteSpace(line))
                {
                    Console.WriteLine($"[SafeWorker] {line}");
                }
            }
        }, context.CancellationToken);
        _ = Task.Run(async () =>
        {
            while (!process.StandardError.EndOfStream)
            {
                var line = await process.StandardError.ReadLineAsync(context.CancellationToken);
                if (!string.IsNullOrWhiteSpace(line))
                {
                    Console.Error.WriteLine($"[SafeWorker] {line}");
                }
            }
        }, context.CancellationToken);

        try
        {
            await process.WaitForExitAsync(context.CancellationToken);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: false);
            }

            throw;
        }

        var encryptedFileCount = CountEncryptedFiles(metadataPath);
        context.FilesCreated += encryptedFileCount * 2;
        context.FilesModified += encryptedFileCount;
        context.FilesRenamed += encryptedFileCount;

        context.ControlledEncryptionResult = new ControlledEncryptionRunResult(
            true,
            true,
            "AES",
            true,
            encryptedFileCount,
            true,
            metadataPath,
            EncryptedExtension,
            "Controlled defensive test: AES encryption was used only on simulator-created files in the measurement test directory. Restore metadata was written locally.");

        return new WorkerRunResult(
            process.Id,
            "RansomwareDefense.SafeWorker",
            startedAt,
            workerPath,
            startedAt,
            process.ExitCode,
            process.ExitCode != 0,
            _controlledEncryptionWorkerStatePath);
    }

    private async Task<WorkerRunResult> RunControlledTerminationDemoAsync(ScenarioContext context)
    {
        var workerPath = FindSafeWorkerExecutable();
        var startedAt = DateTimeOffset.UtcNow;
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = workerPath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        process.StartInfo.ArgumentList.Add("suspicious-rename-worker");

        process.Start();
        Console.WriteLine($"Started SafeWorker processId={process.Id}");
        await WriteControlledWorkerStateAsync(
            process.Id,
            workerPath,
            startedAt,
            context.CancellationToken);
        _ = Task.Run(async () =>
        {
            while (!process.StandardOutput.EndOfStream)
            {
                var line = await process.StandardOutput.ReadLineAsync(context.CancellationToken);
                if (!string.IsNullOrWhiteSpace(line))
                {
                    Console.WriteLine($"[SafeWorker] {line}");
                }
            }
        }, context.CancellationToken);

        try
        {
            await process.WaitForExitAsync(context.CancellationToken);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: false);
            }

            throw;
        }

        return new WorkerRunResult(
            process.Id,
            "RansomwareDefense.SafeWorker",
            startedAt,
            workerPath,
            startedAt,
            process.ExitCode,
            process.ExitCode != 0,
            _controlledWorkerStatePath);
    }

    private async Task<WorkerRunResult> RunAdvancedRansomwareLikeAsync(ScenarioContext context)
    {
        VerifyControlledEncryptionSafety();
        Directory.CreateDirectory(_advancedSimulationMetadataDirectory);
        var startedAt = DateTimeOffset.UtcNow;
        var stopwatch = Stopwatch.StartNew();
        var reportPath = Path.GetFullPath(_advancedSimulationReportPath);
        var metadataPath = Path.GetFullPath(Path.Combine(
            _advancedSimulationMetadataDirectory,
            $"{context.RunId}_restore_metadata.json"));
        var subdirectories = new[] { "Documents", "Pictures", "Projects", "Finance" };
        var ransomNotePath = Path.Combine(context.RunDirectory, "README_RECOVERY_TEST.txt");
        var workerPath = FindSafeWorkerExecutable();
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = workerPath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        process.StartInfo.ArgumentList.Add("advanced-ransomware-like-worker");
        process.StartInfo.ArgumentList.Add("--run-directory");
        process.StartInfo.ArgumentList.Add(context.RunDirectory);
        process.StartInfo.ArgumentList.Add("--metadata-directory");
        process.StartInfo.ArgumentList.Add(_advancedSimulationMetadataDirectory);
        process.StartInfo.ArgumentList.Add("--delay-ms");
        process.StartInfo.ArgumentList.Add(Math.Clamp(
            (int)Math.Round(_advancedSimulationWorkerDelay.TotalMilliseconds),
            0,
            5000).ToString(System.Globalization.CultureInfo.InvariantCulture));
        process.StartInfo.ArgumentList.Add("--file-count");
        process.StartInfo.ArgumentList.Add(_advancedSimulationFileCount.ToString(System.Globalization.CultureInfo.InvariantCulture));

        process.Start();
        Console.WriteLine($"Started advanced ransomware-like SafeWorker processId={process.Id}");
        await WriteControlledEncryptionWorkerStateAsync(
            process.Id,
            context.RunId,
            context.MeasurementContext?.MeasurementId,
            workerPath,
            startedAt,
            "advanced-ransomware-like",
            context.CancellationToken);
        _ = Task.Run(async () =>
        {
            while (!process.StandardOutput.EndOfStream)
            {
                var line = await process.StandardOutput.ReadLineAsync(context.CancellationToken);
                if (!string.IsNullOrWhiteSpace(line))
                {
                    Console.WriteLine($"[SafeWorker] {line}");
                }
            }
        }, context.CancellationToken);
        _ = Task.Run(async () =>
        {
            while (!process.StandardError.EndOfStream)
            {
                var line = await process.StandardError.ReadLineAsync(context.CancellationToken);
                if (!string.IsNullOrWhiteSpace(line))
                {
                    Console.Error.WriteLine($"[SafeWorker] {line}");
                }
            }
        }, context.CancellationToken);

        try
        {
            await process.WaitForExitAsync(context.CancellationToken);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: false);
            }

            throw;
        }

        var metadata = ReadAdvancedRestoreMetadata(metadataPath);
        var files = metadata?.EncryptedFiles.ToArray() ?? [];
        context.FilesCreated = files.Length * 2;
        context.FilesModified = files.Length;
        context.FilesRenamed = files.Length;

        var (restored, failed, deleted) = await RestoreAdvancedEncryptedFilesAsync(files, context.CancellationToken);
        context.FilesDeleted += deleted;

        var ransomNoteCreated = File.Exists(ransomNotePath);
        if (ransomNoteCreated)
        {
            File.Delete(ransomNotePath);
            context.FilesDeleted++;
        }

        var finishedAt = DateTimeOffset.UtcNow;
        stopwatch.Stop();
        var restoredFiles = files.Select(file => file with { RestoredAt = finishedAt }).ToArray();
        if (metadata is not null)
        {
            await WriteAdvancedRestoreMetadataAsync(
                metadataPath,
                metadata with { EncryptedFiles = restoredFiles },
                context.CancellationToken);
        }

        var report = new AdvancedRansomwareLikeReport(
            context.MeasurementContext?.MeasurementId,
            context.RunId,
            context.Plan.Name,
            _targetDirectory,
            true,
            _advancedSimulationFileCount,
            context.FilesCreated,
            files.Length,
            files.Length,
            context.FilesDeleted,
            restored,
            ransomNoteCreated,
            subdirectories,
            startedAt,
            finishedAt,
            stopwatch.ElapsedMilliseconds,
            metadataPath,
            failed == 0 && restored == files.Length,
            (failed == 0 && restored == files.Length) ? "passed" : "failed",
            Math.Clamp((int)Math.Round(_advancedSimulationWorkerDelay.TotalMilliseconds), 0, 5000),
            reportPath,
            false,
            files.Length > 0,
            false,
            false,
            "not_attempted",
            null,
            "PENDING_AGGREGATE_EVALUATION",
            null,
            null,
            null,
            null,
            null);
        await WriteJsonAsync(reportPath, report, context.CancellationToken);
        context.AdvancedSimulationReport = report;
        return new WorkerRunResult(process.Id, "RansomwareDefense.SafeWorker", startedAt, workerPath,
            startedAt, process.ExitCode, process.ExitCode != 0, _controlledEncryptionWorkerStatePath);
    }

    private async Task<(int Restored, int Failed, int Deleted)> RestoreAdvancedEncryptedFilesAsync(
        IReadOnlyCollection<AdvancedEncryptedFileMetadata> files,
        CancellationToken cancellationToken)
    {
        var restored = 0;
        var failed = 0;
        var deleted = 0;
        foreach (var file in files)
        {
            try
            {
                EnsurePathInsideTarget(file.OriginalPath);
                EnsurePathInsideTarget(file.EncryptedPath);
                EnsurePathInsideTarget(file.BackupPath);
                if (!File.Exists(file.BackupPath))
                {
                    failed++;
                    continue;
                }

                var plainBytes = await File.ReadAllBytesAsync(file.BackupPath, cancellationToken);
                await File.WriteAllBytesAsync(file.OriginalPath, plainBytes, cancellationToken);
                if (File.Exists(file.EncryptedPath))
                {
                    File.Delete(file.EncryptedPath);
                    deleted++;
                }

                restored++;
                await Task.Delay(_advancedSimulationWorkerDelay, cancellationToken);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                failed++;
            }
        }

        return (restored, failed, deleted);
    }

    private static AdvancedRansomwareLikeRestoreMetadata? ReadAdvancedRestoreMetadata(string metadataPath)
    {
        if (!File.Exists(metadataPath))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<AdvancedRansomwareLikeRestoreMetadata>(
                File.ReadAllText(metadataPath),
                SerializerOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task<List<string>> CreateTextFilesAsync(
        ScenarioContext context,
        int count,
        string extension,
        string content)
    {
        var files = new List<string>(count);
        for (var index = 1; index <= count; index++)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            var path = Path.Combine(context.RunDirectory, $"safe-test-{index:D4}{extension}");
            await File.WriteAllTextAsync(
                path,
                $"{content}{Environment.NewLine}index={index}{Environment.NewLine}",
                context.CancellationToken);
            context.FilesCreated++;
            files.Add(path);
            await DelayAsync(context);
        }

        return files;
    }

    private async Task<List<string>> CreateTextFilesInDirectoryAsync(
        ScenarioContext context,
        string directory,
        int count,
        string extension,
        string content)
    {
        var files = new List<string>(count);
        for (var index = 1; index <= count; index++)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            var path = Path.Combine(directory, $"safe-test-{index:D4}{extension}");
            await File.WriteAllTextAsync(
                path,
                $"{content}{Environment.NewLine}index={index}{Environment.NewLine}",
                context.CancellationToken);
            context.FilesCreated++;
            files.Add(path);
            await DelayAsync(context);
        }

        return files;
    }

    private async Task<List<string>> CreateTextFilesWithExtensionsAsync(
        ScenarioContext context,
        int count,
        IReadOnlyList<string> extensions,
        string content)
    {
        var files = new List<string>(count);
        for (var index = 1; index <= count; index++)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            var extension = extensions[(index - 1) % extensions.Count];
            var path = Path.Combine(context.RunDirectory, $"safe-test-{index:D4}{extension}");
            await File.WriteAllTextAsync(
                path,
                $"{content}{Environment.NewLine}index={index}{Environment.NewLine}",
                context.CancellationToken);
            context.FilesCreated++;
            files.Add(path);
            await DelayAsync(context);
        }

        return files;
    }

    private static async Task AppendTextAsync(
        ScenarioContext context,
        string path,
        string content)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        await File.AppendAllTextAsync(
            path,
            $"{DateTimeOffset.UtcNow:O} {content}{Environment.NewLine}",
            context.CancellationToken);
        context.FilesModified++;
        await DelayAsync(context);
    }

    private string CreateRunDirectory(string runId)
    {
        return Path.Combine(
            _targetDirectory,
            "SafeSimulator",
            runId);
    }

    private static string FindSafeWorkerExecutable()
    {
        var roots = RansomwareDefense.Measurements.MeasurementTestDirectory.IsControllerRun
            ? new[] { Directory.GetCurrentDirectory() }
            : CandidateRoots();
        foreach (var root in roots)
        {
            var candidate = Path.Combine(
                root,
                "simulator",
                "RansomwareDefense.SafeWorker",
                "bin",
                "Debug",
                "net8.0",
                "RansomwareDefense.SafeWorker.exe");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException(
            "SafeWorker executable was not found. Build the solution before running controlled-termination-demo.");
    }

    private static IEnumerable<string> CandidateRoots()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            var directory = new DirectoryInfo(start);
            while (directory is not null)
            {
                if (seen.Add(directory.FullName))
                {
                    yield return directory.FullName;
                }

                directory = directory.Parent;
            }
        }
    }

    private async Task<string> WriteSummaryAsync(
        SimulatorRunSummary summary,
        CancellationToken cancellationToken)
    {
        var fileName = $"{summary.RunId}.json";
        var summaryPath = Path.GetFullPath(Path.Combine(_summaryDirectory, fileName));
        var summaryWithPath = summary with { SummaryPath = summaryPath };
        var json = JsonSerializer.Serialize(summaryWithPath, SerializerOptions);
        await File.WriteAllTextAsync(summaryPath, json + Environment.NewLine, cancellationToken);
        return summaryPath;
    }

    private async Task<MeasurementContext?> TryReadMeasurementContextAsync(CancellationToken cancellationToken)
    {
        var candidates = new List<string> { Path.GetFullPath(_measurementContextPath) };
        var contextDirectory = Path.GetDirectoryName(Path.GetFullPath(_measurementContextPath));
        if (!string.IsNullOrWhiteSpace(contextDirectory))
        {
            candidates.Add(Path.Combine(contextDirectory, "run_metadata.json"));
        }

        foreach (var candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(candidate))
            {
                continue;
            }

            try
            {
                using var document = JsonDocument.Parse(await File.ReadAllTextAsync(candidate, cancellationToken));
                var root = document.RootElement;
                var measurementId = root.TryGetProperty("measurement_id", out var idElement)
                    ? idElement.GetString()
                    : null;
                if (string.IsNullOrWhiteSpace(measurementId))
                {
                    continue;
                }

                var measurementName = root.TryGetProperty("measurement_name", out var nameElement)
                    ? nameElement.GetString()
                    : null;
                var measurementType = root.TryGetProperty("measurement_type", out var typeElement)
                    ? typeElement.GetString()
                    : null;
                return new MeasurementContext(measurementId, measurementName, measurementType);
            }
            catch (JsonException)
            {
                continue;
            }
        }

        return null;
    }

    private string? GetLatestKeyMetadataPath()
    {
        if (!Directory.Exists(_encryptionMetadataDirectory))
        {
            return null;
        }

        return Directory.GetFiles(_encryptionMetadataDirectory, "*_key_metadata.json")
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
    }

    private string GetSafetyMarkerPath()
    {
        return Path.Combine(_targetDirectory, SafetyMarkerFileName);
    }

    private void VerifyControlledEncryptionSafety()
    {
        ValidateTargetDirectory(_targetDirectory);
        var markerPath = GetSafetyMarkerPath();
        RansomwareDefense.Measurements.MeasurementTestDirectory.RejectReparsePoints(markerPath);
        if (!File.Exists(markerPath))
        {
            throw new InvalidOperationException(
                "Safety marker missing. Refusing to run controlled encryption workload.");
        }
    }

    private void EnsurePathInsideTarget(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var target = TrimTrailingSeparator(Path.GetFullPath(_targetDirectory)) + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(target, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Controlled encryption path escaped the configured test directory.");
        }
        RansomwareDefense.Measurements.MeasurementTestDirectory.RejectReparsePoints(fullPath);
    }

    private static byte[] EncryptAes(byte[] plainBytes, byte[] key, byte[] iv)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        aes.IV = iv;
        using var encryptor = aes.CreateEncryptor();
        return encryptor.TransformFinalBlock(plainBytes, 0, plainBytes.Length);
    }

    private static byte[] DecryptAes(byte[] cipherBytes, byte[] key, byte[] iv)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        aes.IV = iv;
        using var decryptor = aes.CreateDecryptor();
        return decryptor.TransformFinalBlock(cipherBytes, 0, cipherBytes.Length);
    }

    private static async Task WriteJsonAsync<T>(
        string path,
        T value,
        CancellationToken cancellationToken)
    {
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = JsonSerializer.Serialize(value, SerializerOptions);
        await File.WriteAllTextAsync(fullPath, json + Environment.NewLine, cancellationToken);
    }

    private static async Task WriteAdvancedRestoreMetadataAsync(
        string path,
        AdvancedRansomwareLikeRestoreMetadata metadata,
        CancellationToken cancellationToken)
    {
        await WriteJsonAsync(path, metadata, cancellationToken);
    }

    private static int CountEncryptedFiles(string metadataPath)
    {
        if (!File.Exists(metadataPath))
        {
            return 0;
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(metadataPath));
            return document.RootElement.TryGetProperty("encrypted_files", out var encryptedFiles)
                && encryptedFiles.ValueKind == JsonValueKind.Array
                ? encryptedFiles.GetArrayLength()
                : 0;
        }
        catch (JsonException)
        {
            return 0;
        }
    }

    private async Task WriteControlledWorkerStateAsync(
        int processId,
        string workerPath,
        DateTimeOffset startedAt,
        CancellationToken cancellationToken)
    {
        var statePath = Path.GetFullPath(_controlledWorkerStatePath);
        var directory = Path.GetDirectoryName(statePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var state = new
        {
            scenario = "controlled-termination-demo",
            worker_process_id = processId,
            worker_process_name = "RansomwareDefense.SafeWorker",
            worker_executable_path = workerPath,
            started_at = startedAt,
            allowed_for_controlled_termination = true
        };
        var json = JsonSerializer.Serialize(state, SerializerOptions);
        await File.WriteAllTextAsync(statePath, json + Environment.NewLine, cancellationToken);
    }

    private async Task WriteControlledEncryptionWorkerStateAsync(
        int processId,
        string runId,
        string? measurementId,
        string workerPath,
        DateTimeOffset startedAt,
        string scenario,
        CancellationToken cancellationToken)
    {
        var statePath = Path.GetFullPath(_controlledEncryptionWorkerStatePath);
        var directory = Path.GetDirectoryName(statePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var state = new
        {
            scenario,
            run_id = runId,
            measurement_id = measurementId,
            worker_process_id = processId,
            worker_process_name = "RansomwareDefense.SafeWorker",
            worker_executable_path = workerPath,
            target_directory = _targetDirectory,
            allowed_for_controlled_termination = true,
            started_at = startedAt,
            safety_marker_verified = true
        };
        var json = JsonSerializer.Serialize(state, SerializerOptions);
        await File.WriteAllTextAsync(statePath, json + Environment.NewLine, cancellationToken);
    }

    private async Task WriteScenarioContextAsync(
        ScenarioPlan plan,
        string runId,
        DateTimeOffset startedAt,
        CancellationToken cancellationToken)
    {
        var contextPath = Path.GetFullPath(_scenarioContextPath);
        var directory = Path.GetDirectoryName(contextPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var context = new
        {
            run_id = runId,
            scenario = plan.Name,
            scenario_type = ScenarioTypeFor(plan.Name),
            label = LabelFor(plan.Name),
            expected_result = ExpectedResultFor(plan.Name),
            started_at = startedAt,
            finished_at = (DateTimeOffset?)null,
            target_directory = _targetDirectory
        };
        var json = JsonSerializer.Serialize(context, SerializerOptions);
        await File.WriteAllTextAsync(contextPath, json + Environment.NewLine, cancellationToken);
    }

    private async Task MarkScenarioContextFinishedAsync(
        ScenarioPlan plan,
        string runId,
        DateTimeOffset startedAt,
        DateTimeOffset finishedAt,
        CancellationToken cancellationToken)
    {
        var contextPath = Path.GetFullPath(_scenarioContextPath);
        var directory = Path.GetDirectoryName(contextPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var context = new
        {
            run_id = runId,
            scenario = plan.Name,
            scenario_type = ScenarioTypeFor(plan.Name),
            label = LabelFor(plan.Name),
            expected_result = ExpectedResultFor(plan.Name),
            started_at = startedAt,
            finished_at = finishedAt,
            target_directory = _targetDirectory
        };
        var json = JsonSerializer.Serialize(context, SerializerOptions);
        await File.WriteAllTextAsync(contextPath, json + Environment.NewLine, cancellationToken);
    }

    private async Task WriteMeasurementContextAsync(
        ScenarioPlan plan,
        string runId,
        DateTimeOffset startedAt,
        DateTimeOffset? finishedAt,
        CancellationToken cancellationToken)
    {
        var contextPath = Path.GetFullPath(_measurementContextPath);
        var directory = Path.GetDirectoryName(contextPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var context = new
        {
            measurement_name = "Controlled termination demo",
            measurement_type = "Controlled termination demo",
            measurement_id = runId,
            active_profile = "ControlledTerminationDemo",
            dry_run = false,
            started_at = startedAt,
            finished_at = finishedAt,
            scenario_group = "controlled_termination"
        };
        var json = JsonSerializer.Serialize(context, SerializerOptions);
        await File.WriteAllTextAsync(contextPath, json + Environment.NewLine, cancellationToken);
    }

    private static string ScenarioTypeFor(string scenario)
    {
        if (scenario.StartsWith("benign-", StringComparison.OrdinalIgnoreCase))
        {
            return "benign";
        }

        if (scenario.StartsWith("suspicious-", StringComparison.OrdinalIgnoreCase))
        {
            return "suspicious";
        }

        if (string.Equals(scenario, "controlled-real-encryption", StringComparison.OrdinalIgnoreCase)
            || string.Equals(scenario, "controlled-ransomware-like-advanced", StringComparison.OrdinalIgnoreCase)
            || string.Equals(scenario, "advanced-ransomware-like", StringComparison.OrdinalIgnoreCase))
        {
            return "suspicious";
        }

        return string.Equals(scenario, "controlled-termination-demo", StringComparison.OrdinalIgnoreCase)
            ? "controlled_demo"
            : "unknown";
    }

    private static int? LabelFor(string scenario)
    {
        return ScenarioTypeFor(scenario) switch
        {
            "benign" => 0,
            "suspicious" => 1,
            _ => null
        };
    }

    private static string ExpectedResultFor(string scenario)
    {
        return scenario switch
        {
            "benign-small" => "allow",
            "benign-editor" => "allow",
            "benign-document-editing" => "allow",
            "benign-backup" => "allow_or_warn",
            "benign-photo-import" => "allow_or_warn",
            "benign-project-build" => "allow_or_warn",
            "benign-package-restore" => "allow_or_warn",
            "benign-log-rotation" => "allow_or_warn",
            "benign-backup-large" => "allow_or_warn",
            "suspicious-mass-write" => "warn_or_block",
            "suspicious-rename" => "warn_or_block",
            "controlled-real-encryption" => "warn_or_block",
            "controlled-ransomware-like-advanced" => "warn_or_block",
            "advanced-ransomware-like" => "warn_or_block",
            "controlled-termination-demo" => "controlled_termination",
            _ => "unknown"
        };
    }

    private async Task WriteEventAsync(
        string eventType,
        object payload,
        CancellationToken cancellationToken)
    {
        var eventsPath = Path.GetFullPath(_scenarioEventsLogPath);
        var directory = Path.GetDirectoryName(eventsPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var entry = new
        {
            timestamp = DateTimeOffset.UtcNow,
            eventType,
            payload
        };
        var line = JsonSerializer.Serialize(entry, EventSerializerOptions) + Environment.NewLine;
        await AppendEventLineWithRetryAsync(eventsPath, line, cancellationToken);
    }

    private static async Task AppendEventLineWithRetryAsync(
        string path,
        string line,
        CancellationToken cancellationToken)
    {
        var retryDelays = new[]
        {
            TimeSpan.FromMilliseconds(50),
            TimeSpan.FromMilliseconds(100),
            TimeSpan.FromMilliseconds(200)
        };

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await using var stream = new FileStream(
                    path,
                    FileMode.Append,
                    FileAccess.Write,
                    FileShare.ReadWrite,
                    bufferSize: 4096,
                    useAsync: true);
                await using var writer = new StreamWriter(stream, Encoding.UTF8);
                await writer.WriteAsync(line);
                await writer.FlushAsync(cancellationToken);
                return;
            }
            catch (IOException) when (attempt < retryDelays.Length)
            {
                await Task.Delay(retryDelays[attempt], cancellationToken);
            }
        }
    }

    private static async Task DelayAsync(ScenarioContext context)
    {
        if (context.OperationDelay > TimeSpan.Zero)
        {
            await Task.Delay(context.OperationDelay, context.CancellationToken);
        }
    }

    private static async Task PauseBetweenEditorBatchesAsync(ScenarioContext context)
    {
        if (context.OperationDelay > TimeSpan.Zero)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(750), context.CancellationToken);
        }
    }

    private void PrintSafetyNotice(ScenarioPlan plan)
    {
        Console.WriteLine($"Scenario: {plan.Name}");
        Console.WriteLine($"Target directory: {_targetDirectory}");
        Console.WriteLine($"Planned file count: {plan.PlannedFileCount}");
        Console.WriteLine("Safety notice: only test files inside the configured test directory are modified.");
        if (string.Equals(plan.Name, "controlled-real-encryption", StringComparison.OrdinalIgnoreCase)
            || string.Equals(plan.Name, "controlled-ransomware-like-advanced", StringComparison.OrdinalIgnoreCase)
            || string.Equals(plan.Name, "advanced-ransomware-like", StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine("Controlled encryption notice: real AES encryption is used only on simulator-created test files, with local restore metadata.");
            Console.WriteLine("This is a defensive test workload, not ransomware, persistence, privilege escalation, or process termination.");
            return;
        }

        Console.WriteLine("No destructive file operations, malware samples, or general process termination are used.");
    }

    private static string TrimTrailingSeparator(string path)
    {
        return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
}

public sealed record SimulatorRunSummary(
    [property: JsonPropertyName("run_id")] string RunId,
    [property: JsonPropertyName("scenario")] string Scenario,
    [property: JsonPropertyName("started_at")] DateTimeOffset StartedAt,
    [property: JsonPropertyName("finished_at")] DateTimeOffset FinishedAt,
    [property: JsonPropertyName("duration_ms")] long DurationMs,
    [property: JsonPropertyName("files_created")] int FilesCreated,
    [property: JsonPropertyName("files_modified")] int FilesModified,
    [property: JsonPropertyName("files_renamed")] int FilesRenamed,
    [property: JsonPropertyName("files_deleted")] int FilesDeleted,
    [property: JsonPropertyName("target_directory")] string TargetDirectory,
    [property: JsonPropertyName("summary_path")] string SummaryPath,
    [property: JsonPropertyName("uses_worker_process")] bool UsesWorkerProcess,
    [property: JsonPropertyName("worker_process_id")] int? WorkerProcessId,
    [property: JsonPropertyName("worker_process_name")] string? WorkerProcessName,
    [property: JsonPropertyName("worker_process_start_time")] DateTimeOffset? WorkerProcessStartTime,
    [property: JsonPropertyName("worker_executable_path")] string? WorkerExecutablePath,
    [property: JsonPropertyName("worker_started_at")] DateTimeOffset? WorkerStartedAt,
    [property: JsonPropertyName("worker_exit_code")] int? WorkerExitCode,
    [property: JsonPropertyName("worker_was_terminated")] bool? WorkerWasTerminated,
    [property: JsonPropertyName("controlled_worker_state_path")] string? ControlledWorkerStatePath)
{
    [JsonPropertyName("measurement_id")]
    public string? MeasurementId { get; init; }

    [JsonPropertyName("simulator_process_id")]
    public int SimulatorProcessId { get; init; }

    [JsonPropertyName("measurement_name")]
    public string? MeasurementName { get; init; }

    [JsonPropertyName("measurement_type")]
    public string? MeasurementType { get; init; }

    [JsonPropertyName("safety_marker_verified")]
    public bool? SafetyMarkerVerified { get; init; }

    [JsonPropertyName("encryption_used")]
    public bool? EncryptionUsed { get; init; }

    [JsonPropertyName("encryption_algorithm")]
    public string? EncryptionAlgorithm { get; init; }

    [JsonPropertyName("real_encryption_used")]
    public bool? RealEncryptionUsed { get; init; }

    [JsonPropertyName("files_encrypted")]
    public int? FilesEncrypted { get; init; }

    [JsonPropertyName("restore_available")]
    public bool? RestoreAvailable { get; init; }

    [JsonPropertyName("key_metadata_path")]
    public string? KeyMetadataPath { get; init; }

    [JsonPropertyName("encrypted_extension")]
    public string? EncryptedExtension { get; init; }

    [JsonPropertyName("safety_notice")]
    public string? SafetyNotice { get; init; }

    [JsonPropertyName("advanced_simulation_report_path")]
    public string? AdvancedSimulationReportPath { get; init; }

    [JsonPropertyName("advanced_restore_successful")]
    public bool? AdvancedRestoreSuccessful { get; init; }
}

public sealed record MeasurementContext(
    string MeasurementId,
    string? MeasurementName,
    string? MeasurementType);

public sealed record ScenarioPlan(string Name, int PlannedFileCount)
{
    public static ScenarioPlan FromName(string scenario)
    {
        return scenario.Trim().ToLowerInvariant() switch
        {
            "benign-small" => new ScenarioPlan("benign-small", 10),
            "benign-backup" => new ScenarioPlan("benign-backup", 100),
            "benign-editor" => new ScenarioPlan("benign-editor", 20),
            "benign-document-editing" => new ScenarioPlan("benign-document-editing", 18),
            "benign-photo-import" => new ScenarioPlan("benign-photo-import", 60),
            "benign-project-build" => new ScenarioPlan("benign-project-build", 120),
            "benign-package-restore" => new ScenarioPlan("benign-package-restore", 120),
            "benign-log-rotation" => new ScenarioPlan("benign-log-rotation", 30),
            "benign-backup-large" => new ScenarioPlan("benign-backup-large", 150),
            "suspicious-mass-write" => new ScenarioPlan("suspicious-mass-write", 100),
            "suspicious-rename" => new ScenarioPlan("suspicious-rename", 100),
            "controlled-real-encryption" => new ScenarioPlan("controlled-real-encryption", SafeSimulatorRunner.ControlledEncryptionFileCount),
            "controlled-ransomware-like-advanced" => new ScenarioPlan("controlled-ransomware-like-advanced", SafeSimulatorRunner.ControlledEncryptionFileCount),
            "advanced-ransomware-like" => new ScenarioPlan("advanced-ransomware-like", SafeSimulatorRunner.ControlledEncryptionFileCount),
            "controlled-termination-demo" => new ScenarioPlan("controlled-termination-demo", 100),
            _ => throw new ArgumentException($"Unknown scenario: {scenario}")
        };
    }
}

public sealed record WorkerRunResult(
    int ProcessId,
    string ProcessName,
    DateTimeOffset ProcessStartTime,
    string ExecutablePath,
    DateTimeOffset StartedAt,
    int ExitCode,
    bool WasTerminated,
    string ControlledWorkerStatePath);

internal sealed class ScenarioContext(
    ScenarioPlan plan,
    string runDirectory,
    TimeSpan operationDelay,
    MeasurementContext? measurementContext,
    CancellationToken cancellationToken)
{
    public ScenarioPlan Plan { get; } = plan;

    public string RunDirectory { get; } = runDirectory;

    public TimeSpan OperationDelay { get; } = operationDelay;

    public MeasurementContext? MeasurementContext { get; } = measurementContext;

    public CancellationToken CancellationToken { get; } = cancellationToken;

    public string RunId => new DirectoryInfo(RunDirectory).Name;

    public int FilesCreated { get; set; }

    public int FilesModified { get; set; }

    public int FilesRenamed { get; set; }

    public int FilesDeleted { get; set; }

    public ControlledEncryptionRunResult? ControlledEncryptionResult { get; set; }

    public AdvancedRansomwareLikeReport? AdvancedSimulationReport { get; set; }
}

public sealed record ControlledEncryptedFileMetadata(
    [property: JsonPropertyName("original_path")] string OriginalPath,
    [property: JsonPropertyName("encrypted_path")] string EncryptedPath,
    [property: JsonPropertyName("backup_path")] string BackupPath,
    [property: JsonPropertyName("iv")] string Iv);

public sealed record ControlledEncryptionKeyMetadata(
    [property: JsonPropertyName("run_id")] string RunId,
    [property: JsonPropertyName("algorithm")] string Algorithm,
    [property: JsonPropertyName("key")] string Key,
    [property: JsonPropertyName("test_key_notice")] string TestKeyNotice,
    [property: JsonPropertyName("encrypted_files")] IReadOnlyList<ControlledEncryptedFileMetadata> EncryptedFiles,
    [property: JsonPropertyName("created_at")] DateTimeOffset CreatedAt);

public sealed record ControlledEncryptionRunResult(
    bool SafetyMarkerVerified,
    bool EncryptionUsed,
    string EncryptionAlgorithm,
    bool RealEncryptionUsed,
    int FilesEncrypted,
    bool RestoreAvailable,
    string KeyMetadataPath,
    string EncryptedExtension,
    string SafetyNotice);

public sealed record ControlledEncryptionRestoreReport(
    [property: JsonPropertyName("run_id")] string RunId,
    [property: JsonPropertyName("restored_files")] int RestoredFiles,
    [property: JsonPropertyName("failed_restores")] int FailedRestores,
    [property: JsonPropertyName("restore_successful")] bool RestoreSuccessful,
    [property: JsonPropertyName("checked_at")] DateTimeOffset CheckedAt,
    [property: JsonPropertyName("report_path")] string ReportPath,
    [property: JsonPropertyName("measurement_id")] string? MeasurementId = null);

public sealed record AdvancedEncryptedFileMetadata(
    [property: JsonPropertyName("original_path")] string OriginalPath,
    [property: JsonPropertyName("encrypted_path")] string EncryptedPath,
    [property: JsonPropertyName("backup_path")] string BackupPath,
    [property: JsonPropertyName("iv")] string Iv,
    [property: JsonPropertyName("encrypted_at")] DateTimeOffset EncryptedAt,
    [property: JsonPropertyName("restored_at")] DateTimeOffset? RestoredAt);

public sealed record AdvancedRansomwareLikeRestoreMetadata(
    [property: JsonPropertyName("run_id")] string RunId,
    [property: JsonPropertyName("scenario")] string Scenario,
    [property: JsonPropertyName("algorithm")] string Algorithm,
    [property: JsonPropertyName("key")] string Key,
    [property: JsonPropertyName("key_notice")] string KeyNotice,
    [property: JsonPropertyName("encrypted_files")] IReadOnlyList<AdvancedEncryptedFileMetadata> EncryptedFiles,
    [property: JsonPropertyName("created_at")] DateTimeOffset CreatedAt);

public sealed record AdvancedRansomwareLikeReport(
    [property: JsonPropertyName("measurement_id")] string? MeasurementId,
    [property: JsonPropertyName("run_id")] string RunId,
    [property: JsonPropertyName("scenario")] string Scenario,
    [property: JsonPropertyName("target_directory")] string TargetDirectory,
    [property: JsonPropertyName("safety_marker_verified")] bool SafetyMarkerVerified,
    [property: JsonPropertyName("files_planned")] int FilesPlanned,
    [property: JsonPropertyName("files_created")] int FilesCreated,
    [property: JsonPropertyName("files_encrypted")] int FilesEncrypted,
    [property: JsonPropertyName("files_renamed")] int FilesRenamed,
    [property: JsonPropertyName("files_deleted")] int FilesDeleted,
    [property: JsonPropertyName("files_restored")] int FilesRestored,
    [property: JsonPropertyName("ransom_note_created")] bool RansomNoteCreated,
    [property: JsonPropertyName("subdirectories_touched")] IReadOnlyList<string> SubdirectoriesTouched,
    [property: JsonPropertyName("started_at")] DateTimeOffset StartedAt,
    [property: JsonPropertyName("finished_at")] DateTimeOffset FinishedAt,
    [property: JsonPropertyName("duration_ms")] long DurationMs,
    [property: JsonPropertyName("restore_metadata_path")] string RestoreMetadataPath,
    [property: JsonPropertyName("restore_successful")] bool RestoreSuccessful,
    [property: JsonPropertyName("evaluation_status")] string EvaluationStatus,
    [property: JsonPropertyName("worker_delay_ms")] int WorkerDelayMs,
    [property: JsonPropertyName("report_path")] string ReportPath,
    [property: JsonPropertyName("aggregate_enforcement_enabled")] bool AggregateEnforcementEnabled,
    [property: JsonPropertyName("aggregate_block_observed")] bool AggregateBlockObserved,
    [property: JsonPropertyName("aggregate_block_action_attempted")] bool AggregateBlockActionAttempted,
    [property: JsonPropertyName("aggregate_block_action_successful")] bool AggregateBlockActionSuccessful,
    [property: JsonPropertyName("aggregate_block_action_result")] string AggregateBlockActionResult,
    [property: JsonPropertyName("aggregate_block_denied_reason")] string? AggregateBlockDeniedReason,
    [property: JsonPropertyName("final_decision_source")] string FinalDecisionSource,
    [property: JsonPropertyName("files_processed_before_aggregate_block")] int? FilesProcessedBeforeAggregateBlock,
    [property: JsonPropertyName("files_processed_before_aggregate_termination")] int? FilesProcessedBeforeAggregateTermination,
    [property: JsonPropertyName("first_aggregate_block_at")] DateTimeOffset? FirstAggregateBlockAt,
    [property: JsonPropertyName("aggregate_response_latency_ms")] long? AggregateResponseLatencyMs,
    [property: JsonPropertyName("max_aggregate_score")] double? MaxAggregateScore);
