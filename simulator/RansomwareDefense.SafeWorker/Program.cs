using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

const string targetDirectory = @"C:\RansomwareDefenseTest";
const string safetyMarkerFileName = ".ransomware_defense_test_marker";
const string encryptedExtension = ".enc.test";
const string advancedEncryptedExtension = ".lockedtest";
const int controlledEncryptionFileCount = 100;
var scenario = args.Length > 0 ? args[0].Trim().ToLowerInvariant() : string.Empty;
if (scenario is not ("suspicious-mass-write-worker" or "suspicious-rename-worker" or "controlled-real-encryption-worker" or "advanced-ransomware-like-worker"))
{
    Console.WriteLine("Usage: RansomwareDefense.SafeWorker <suspicious-mass-write-worker|suspicious-rename-worker|controlled-real-encryption-worker|advanced-ransomware-like-worker> [--run-directory <path>] [--metadata-directory <path>] [--delay-ms <milliseconds>] [--file-count <count>]");
    return 1;
}

var targetPath = Path.GetFullPath(targetDirectory);
Directory.CreateDirectory(targetPath);
Console.WriteLine($"SafeWorker processId={Environment.ProcessId}");
Console.WriteLine($"Scenario={scenario}");
Console.WriteLine($"Target directory={targetPath}");
Console.WriteLine("Safety notice: this worker only modifies plain text test files in the configured test directory.");

var startedAt = DateTimeOffset.UtcNow;
var runDirectory = Path.Combine(
    targetPath,
    "SafeWorker",
    $"{startedAt:yyyyMMddHHmmss}_{scenario}");
Directory.CreateDirectory(runDirectory);

try
{
    if (scenario == "suspicious-mass-write-worker")
    {
        await RunMassWriteAsync(runDirectory);
    }
    else if (scenario == "suspicious-rename-worker")
    {
        await RunRenameAsync(runDirectory);
    }
    else if (scenario == "controlled-real-encryption-worker")
    {
        var configuredRunDirectory = GetArgumentValue(args, "--run-directory");
        var configuredMetadataDirectory = GetArgumentValue(args, "--metadata-directory");
        var configuredDelay = GetArgumentValue(args, "--delay-ms");
        var encryptionRunDirectory = string.IsNullOrWhiteSpace(configuredRunDirectory)
            ? runDirectory
            : Path.GetFullPath(configuredRunDirectory);
        var metadataDirectory = string.IsNullOrWhiteSpace(configuredMetadataDirectory)
            ? Path.GetFullPath(Path.Combine("logs", "encryption_test"))
            : Path.GetFullPath(configuredMetadataDirectory);
        var configuredFileCount = GetArgumentValue(args, "--file-count");
        var delayMs = int.TryParse(configuredDelay, out var parsedDelay)
            ? Math.Clamp(parsedDelay, 0, 5000)
            : 50;
        var fileCount = int.TryParse(configuredFileCount, out var parsedFileCount)
            ? Math.Clamp(parsedFileCount, 1, controlledEncryptionFileCount)
            : controlledEncryptionFileCount;

        await RunControlledRealEncryptionAsync(
            encryptionRunDirectory,
            metadataDirectory,
            TimeSpan.FromMilliseconds(delayMs),
            fileCount);
    }
    else
    {
        var configuredRunDirectory = GetArgumentValue(args, "--run-directory");
        var configuredMetadataDirectory = GetArgumentValue(args, "--metadata-directory");
        var configuredDelay = GetArgumentValue(args, "--delay-ms");
        var configuredFileCount = GetArgumentValue(args, "--file-count");
        var advancedRunDirectory = string.IsNullOrWhiteSpace(configuredRunDirectory)
            ? runDirectory
            : Path.GetFullPath(configuredRunDirectory);
        var metadataDirectory = string.IsNullOrWhiteSpace(configuredMetadataDirectory)
            ? Path.GetFullPath(Path.Combine("logs", "advanced_ransomware_like"))
            : Path.GetFullPath(configuredMetadataDirectory);
        var delayMs = int.TryParse(configuredDelay, out var parsedDelay)
            ? Math.Clamp(parsedDelay, 0, 5000)
            : 20;
        var fileCount = int.TryParse(configuredFileCount, out var parsedFileCount)
            ? Math.Clamp(parsedFileCount, 1, 1000)
            : controlledEncryptionFileCount;

        await RunAdvancedRansomwareLikeAsync(
            advancedRunDirectory,
            metadataDirectory,
            TimeSpan.FromMilliseconds(delayMs),
            fileCount);
    }

    if (scenario is "suspicious-mass-write-worker" or "suspicious-rename-worker")
    {
        await Task.Delay(TimeSpan.FromSeconds(20));
    }

    return 0;
}
catch (OperationCanceledException)
{
    return 3;
}
catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or CryptographicException)
{
    Console.Error.WriteLine(exception.Message);
    return 2;
}

static async Task RunAdvancedRansomwareLikeAsync(
    string runDirectory,
    string metadataDirectory,
    TimeSpan delay,
    int fileCount)
{
    VerifyControlledEncryptionSafety(runDirectory);
    Directory.CreateDirectory(runDirectory);
    Directory.CreateDirectory(metadataDirectory);

    var runId = new DirectoryInfo(runDirectory).Name;
    var key = RandomNumberGenerator.GetBytes(32);
    var encryptedFiles = new List<AdvancedEncryptedFileMetadata>(fileCount);
    var metadataPath = Path.Combine(metadataDirectory, $"{runId}_restore_metadata.json");
    var subdirectories = new[] { "Documents", "Pictures", "Projects", "Finance" };
    var filesPerDirectory = (int)Math.Ceiling((double)fileCount / subdirectories.Length);
    var createdAt = DateTimeOffset.UtcNow;
    await WriteAdvancedRestoreMetadataAsync(metadataPath, runId, key, encryptedFiles, createdAt);

    Console.WriteLine($"Advanced ransomware-like worker started run_id={runId}");
    Console.WriteLine($"Files planned={fileCount}");
    Console.WriteLine($"Restore metadata path={metadataPath}");

    for (var directoryIndex = 0; directoryIndex < subdirectories.Length; directoryIndex++)
    {
        var subdirectory = subdirectories[directoryIndex];
        var directory = Path.Combine(runDirectory, subdirectory);
        EnsurePathInsideTarget(directory);
        Directory.CreateDirectory(directory);

        for (var fileIndex = 1; fileIndex <= filesPerDirectory; fileIndex++)
        {
            if (encryptedFiles.Count >= fileCount)
            {
                break;
            }

            var sequence = encryptedFiles.Count + 1;
            var originalPath = Path.Combine(directory, $"{subdirectory.ToLowerInvariant()}-sample-{sequence:D4}.txt");
            var backupPath = Path.Combine(directory, $"{Path.GetFileName(originalPath)}.restorebackup");
            var encryptedPath = $"{originalPath}{advancedEncryptedExtension}";
            EnsurePathInsideTarget(originalPath);
            EnsurePathInsideTarget(backupPath);
            EnsurePathInsideTarget(encryptedPath);

            var plainText =
                $"DEFENSIVE SIMULATION TEST FILE{Environment.NewLine}" +
                $"scenario=advanced-ransomware-like{Environment.NewLine}" +
                $"run_id={runId}{Environment.NewLine}" +
                $"category={subdirectory}{Environment.NewLine}" +
                $"index={sequence}{Environment.NewLine}";
            await File.WriteAllTextAsync(originalPath, plainText);
            await Task.Delay(delay);

            var plainBytes = await File.ReadAllBytesAsync(originalPath);
            await File.WriteAllBytesAsync(backupPath, plainBytes);
            await Task.Delay(delay);

            var iv = RandomNumberGenerator.GetBytes(16);
            var cipherBytes = EncryptAes(plainBytes, key, iv);
            await File.WriteAllBytesAsync(originalPath, cipherBytes);
            await Task.Delay(delay);

            File.Move(originalPath, encryptedPath, overwrite: true);
            encryptedFiles.Add(new AdvancedEncryptedFileMetadata(
                originalPath,
                encryptedPath,
                backupPath,
                Convert.ToBase64String(iv),
                DateTimeOffset.UtcNow,
                null));
            await WriteAdvancedRestoreMetadataAsync(metadataPath, runId, key, encryptedFiles, createdAt);
            if (sequence == 1 || sequence % 10 == 0 || sequence == fileCount)
            {
                Console.WriteLine($"advanced_encrypted_file_index={sequence}");
            }

            await Task.Delay(delay);
        }
    }

    var ransomNotePath = Path.Combine(runDirectory, "README_RECOVERY_TEST.txt");
    EnsurePathInsideTarget(ransomNotePath);
    await File.WriteAllTextAsync(
        ransomNotePath,
        "DEFENSIVE SIMULATION ONLY - NO REAL RANSOMWARE" + Environment.NewLine);
    await Task.Delay(delay);
}

static async Task RunMassWriteAsync(string runDirectory)
{
    var extensions = new[] { ".txt", ".md", ".json", ".csv" };
    var files = new List<string>();
    for (var index = 1; index <= 120; index++)
    {
        var extension = extensions[(index - 1) % extensions.Length];
        var path = Path.Combine(runDirectory, $"safe-worker-{index:D4}{extension}");
        await File.WriteAllTextAsync(
            path,
            $"SafeWorker harmless test file {index}{Environment.NewLine}");
        files.Add(path);
        await Task.Delay(20);
    }

    foreach (var file in files)
    {
        await File.AppendAllTextAsync(
            file,
            $"{DateTimeOffset.UtcNow:O} harmless high-volume write test{Environment.NewLine}");
        await Task.Delay(20);
    }
}

static async Task RunRenameAsync(string runDirectory)
{
    var files = new List<string>();
    for (var index = 1; index <= 100; index++)
    {
        var path = Path.Combine(runDirectory, $"safe-worker-{index:D4}.txt");
        await File.WriteAllTextAsync(
            path,
            $"SafeWorker harmless rename test file {index}{Environment.NewLine}");
        files.Add(path);
        await Task.Delay(20);
    }

    var renamedFiles = new List<(string Original, string Renamed)>();
    foreach (var file in files)
    {
        var renamed = Path.ChangeExtension(file, ".lockedtest");
        File.Move(file, renamed);
        renamedFiles.Add((file, renamed));
        await Task.Delay(20);
    }

    foreach (var (original, renamed) in renamedFiles)
    {
        if (File.Exists(renamed))
        {
            File.Move(renamed, original);
        }

        await Task.Delay(20);
    }
}

static async Task RunControlledRealEncryptionAsync(
    string runDirectory,
    string metadataDirectory,
    TimeSpan delay,
    int fileCount)
{
    VerifyControlledEncryptionSafety(runDirectory);
    Directory.CreateDirectory(runDirectory);
    Directory.CreateDirectory(metadataDirectory);

    var runId = new DirectoryInfo(runDirectory).Name;
    var key = RandomNumberGenerator.GetBytes(32);
    var encryptedFiles = new List<ControlledEncryptedFileMetadata>(fileCount);
    var metadataPath = Path.Combine(metadataDirectory, $"{runId}_key_metadata.json");
    var createdAt = DateTimeOffset.UtcNow;
    await WriteKeyMetadataAsync(metadataPath, runId, key, encryptedFiles, createdAt);

    Console.WriteLine($"Controlled encryption workload started run_id={runId}");
    Console.WriteLine($"Files planned={fileCount}");
    Console.WriteLine($"Metadata path={metadataPath}");

    for (var index = 1; index <= fileCount; index++)
    {
        var originalPath = Path.Combine(runDirectory, $"safe-test-{index:D4}.txt");
        var backupPath = $"{originalPath}.backup";
        var encryptedPath = $"{originalPath}{encryptedExtension}";
        EnsurePathInsideTarget(originalPath);
        EnsurePathInsideTarget(backupPath);
        EnsurePathInsideTarget(encryptedPath);

        var content =
            $"controlled real encryption test file{Environment.NewLine}" +
            $"run_id={runId}{Environment.NewLine}" +
            $"index={index}{Environment.NewLine}" +
            $"created_at={DateTimeOffset.UtcNow:O}{Environment.NewLine}";
        await File.WriteAllTextAsync(originalPath, content);
        await Task.Delay(delay);

        File.Copy(originalPath, backupPath, overwrite: true);
        await Task.Delay(delay);

        var iv = RandomNumberGenerator.GetBytes(16);
        var plainBytes = await File.ReadAllBytesAsync(originalPath);
        var cipherBytes = EncryptAes(plainBytes, key, iv);
        await File.WriteAllBytesAsync(originalPath, cipherBytes);
        await Task.Delay(delay);

        File.Move(originalPath, encryptedPath, overwrite: true);
        encryptedFiles.Add(new ControlledEncryptedFileMetadata(
            originalPath,
            encryptedPath,
            backupPath,
            Convert.ToBase64String(iv),
            DateTimeOffset.UtcNow));
        await WriteKeyMetadataAsync(metadataPath, runId, key, encryptedFiles, createdAt);
        if (index == 1 || index % 10 == 0 || index == fileCount)
        {
            Console.WriteLine($"encrypted_file_index={index}");
        }
        await Task.Delay(delay);
    }
}

static void VerifyControlledEncryptionSafety(string runDirectory)
{
    var targetPath = Path.GetFullPath(targetDirectory);
    if (!string.Equals(
            TrimTrailingSeparator(targetPath),
            TrimTrailingSeparator(Path.GetFullPath(targetDirectory)),
            StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException("Controlled encryption target directory is invalid.");
    }

    var markerPath = Path.Combine(targetPath, safetyMarkerFileName);
    if (!File.Exists(markerPath))
    {
        throw new InvalidOperationException("Safety marker missing. Refusing to run controlled encryption workload.");
    }

    EnsurePathInsideTarget(runDirectory);
}

static void EnsurePathInsideTarget(string path)
{
    var fullPath = Path.GetFullPath(path);
    var target = TrimTrailingSeparator(Path.GetFullPath(targetDirectory)) + Path.DirectorySeparatorChar;
    if (!fullPath.StartsWith(target, StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException("Controlled encryption path escaped the configured test directory.");
    }
}

static string TrimTrailingSeparator(string path)
{
    return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
}

static byte[] EncryptAes(byte[] plainBytes, byte[] key, byte[] iv)
{
    using var aes = Aes.Create();
    aes.Key = key;
    aes.IV = iv;
    using var encryptor = aes.CreateEncryptor();
    return encryptor.TransformFinalBlock(plainBytes, 0, plainBytes.Length);
}

static async Task WriteKeyMetadataAsync(
    string metadataPath,
    string runId,
    byte[] key,
    IReadOnlyList<ControlledEncryptedFileMetadata> encryptedFiles,
    DateTimeOffset createdAt)
{
    var metadata = new ControlledEncryptionKeyMetadata(
        runId,
        "AES",
        Convert.ToBase64String(key),
        "Local test key stored only so the controlled defensive workload can be restored. Do not use this key handling pattern outside test data.",
        encryptedFiles,
        createdAt);
    var json = JsonSerializer.Serialize(
        metadata,
        new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = true
        });
    await File.WriteAllTextAsync(metadataPath, json + Environment.NewLine);
}

static async Task WriteAdvancedRestoreMetadataAsync(
    string metadataPath,
    string runId,
    byte[] key,
    IReadOnlyList<AdvancedEncryptedFileMetadata> encryptedFiles,
    DateTimeOffset createdAt)
{
    var metadata = new AdvancedRansomwareLikeRestoreMetadata(
        runId,
        "advanced-ransomware-like",
        "AES",
        Convert.ToBase64String(key),
        "Local defensive simulation key stored for restore only.",
        encryptedFiles,
        createdAt);
    var json = JsonSerializer.Serialize(
        metadata,
        new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = true
        });
    await File.WriteAllTextAsync(metadataPath, json + Environment.NewLine);
}

static string? GetArgumentValue(string[] arguments, string name)
{
    for (var index = 0; index < arguments.Length - 1; index++)
    {
        if (string.Equals(arguments[index], name, StringComparison.OrdinalIgnoreCase))
        {
            return arguments[index + 1];
        }
    }

    return null;
}

internal sealed record ControlledEncryptionKeyMetadata(
    [property: JsonPropertyName("run_id")]
    string RunId,
    [property: JsonPropertyName("algorithm")]
    string Algorithm,
    [property: JsonPropertyName("key")]
    string Key,
    [property: JsonPropertyName("key_notice")]
    string KeyNotice,
    [property: JsonPropertyName("encrypted_files")]
    IReadOnlyList<ControlledEncryptedFileMetadata> EncryptedFiles,
    [property: JsonPropertyName("created_at")]
    DateTimeOffset CreatedAt);

internal sealed record ControlledEncryptedFileMetadata(
    [property: JsonPropertyName("original_path")]
    string OriginalPath,
    [property: JsonPropertyName("encrypted_path")]
    string EncryptedPath,
    [property: JsonPropertyName("backup_path")]
    string BackupPath,
    [property: JsonPropertyName("iv")]
    string Iv,
    [property: JsonPropertyName("encrypted_at")]
    DateTimeOffset EncryptedAt);

internal sealed record AdvancedEncryptedFileMetadata(
    [property: JsonPropertyName("original_path")]
    string OriginalPath,
    [property: JsonPropertyName("encrypted_path")]
    string EncryptedPath,
    [property: JsonPropertyName("backup_path")]
    string BackupPath,
    [property: JsonPropertyName("iv")]
    string Iv,
    [property: JsonPropertyName("encrypted_at")]
    DateTimeOffset EncryptedAt,
    [property: JsonPropertyName("restored_at")]
    DateTimeOffset? RestoredAt);

internal sealed record AdvancedRansomwareLikeRestoreMetadata(
    [property: JsonPropertyName("run_id")]
    string RunId,
    [property: JsonPropertyName("scenario")]
    string Scenario,
    [property: JsonPropertyName("algorithm")]
    string Algorithm,
    [property: JsonPropertyName("key")]
    string Key,
    [property: JsonPropertyName("key_notice")]
    string KeyNotice,
    [property: JsonPropertyName("encrypted_files")]
    IReadOnlyList<AdvancedEncryptedFileMetadata> EncryptedFiles,
    [property: JsonPropertyName("created_at")]
    DateTimeOffset CreatedAt);
