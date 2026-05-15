using System.Globalization;
using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Features;

namespace RansomwareDefense.Agent.Logging;

public sealed class CsvFeatureLogger(IOptions<AgentOptions> options)
{
    public const string Header =
        "window_start,window_end,created_count,changed_count,deleted_count,renamed_count,total_events,unique_extension_count,unique_directory_count,estimated_write_intensity,encrypted_extension_count,encrypted_extension_ratio,high_entropy_write_indicator,extension_change_count,extension_change_ratio,rapid_content_rewrite_count,created_encrypted_file_count,original_to_encrypted_rename_count";

    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly AgentOptions _options = options.Value;

    public async Task WriteAsync(FeatureVector features, CancellationToken cancellationToken = default)
    {
        var path = Path.GetFullPath(_options.CsvFeaturePath);
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            var shouldWriteHeader = EnsureCompatibleHeader(path);
            await using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
            await using var writer = new StreamWriter(stream);

            if (shouldWriteHeader)
            {
                await writer.WriteLineAsync(Header);
            }

            var line = string.Join(
                ',',
                features.window_start.ToString("O", CultureInfo.InvariantCulture),
                features.window_end.ToString("O", CultureInfo.InvariantCulture),
                features.created_count.ToString(CultureInfo.InvariantCulture),
                features.changed_count.ToString(CultureInfo.InvariantCulture),
                features.deleted_count.ToString(CultureInfo.InvariantCulture),
                features.renamed_count.ToString(CultureInfo.InvariantCulture),
                features.total_events.ToString(CultureInfo.InvariantCulture),
                features.unique_extension_count.ToString(CultureInfo.InvariantCulture),
                features.unique_directory_count.ToString(CultureInfo.InvariantCulture),
                features.estimated_write_intensity.ToString(CultureInfo.InvariantCulture),
                features.ContextAnalysis.EncryptedExtensionCount.ToString(CultureInfo.InvariantCulture),
                features.ContextAnalysis.EncryptedExtensionRatio.ToString(CultureInfo.InvariantCulture),
                features.ContextAnalysis.HighEntropyWriteIndicator.ToString(CultureInfo.InvariantCulture),
                features.ContextAnalysis.ExtensionChangeCount.ToString(CultureInfo.InvariantCulture),
                features.ContextAnalysis.ExtensionChangeRatio.ToString(CultureInfo.InvariantCulture),
                features.ContextAnalysis.RapidContentRewriteCount.ToString(CultureInfo.InvariantCulture),
                features.ContextAnalysis.CreatedEncryptedFileCount.ToString(CultureInfo.InvariantCulture),
                features.ContextAnalysis.OriginalToEncryptedRenameCount.ToString(CultureInfo.InvariantCulture));

            await writer.WriteLineAsync(line);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private static bool EnsureCompatibleHeader(string path)
    {
        if (!File.Exists(path))
        {
            return true;
        }

        string? firstLine;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var reader = new StreamReader(stream))
        {
            firstLine = reader.ReadLine();
        }

        if (string.Equals(firstLine, Header, StringComparison.Ordinal))
        {
            return false;
        }

        var archivePath = $"{path}.{DateTimeOffset.UtcNow:yyyyMMddHHmmss}.bak";
        File.Move(path, archivePath);
        return true;
    }
}
