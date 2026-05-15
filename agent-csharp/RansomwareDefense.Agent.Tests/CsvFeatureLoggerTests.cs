using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Features;
using RansomwareDefense.Agent.Logging;
using Xunit;

namespace RansomwareDefense.Agent.Tests;

public sealed class CsvFeatureLoggerTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(Path.GetTempPath(), $"rd-agent-csv-{Guid.NewGuid():N}");

    [Fact]
    public async Task WriteAsync_WritesHeaderAndFeatureVector()
    {
        var csvPath = Path.Combine(_tempDirectory, "logs", "features.csv");
        var logger = new CsvFeatureLogger(Options.Create(new AgentOptions
        {
            CsvFeaturePath = csvPath
        }));
        var windowStart = DateTimeOffset.Parse("2026-05-06T10:00:00Z");
        var windowEnd = windowStart.AddSeconds(5);

        await logger.WriteAsync(new FeatureVector
        {
            window_start = windowStart,
            window_end = windowEnd,
            created_count = 1,
            changed_count = 2,
            deleted_count = 3,
            renamed_count = 4,
            total_events = 10,
            unique_extension_count = 2,
            unique_directory_count = 3,
            estimated_write_intensity = 1.4
        });

        var lines = await File.ReadAllLinesAsync(csvPath);

        Assert.Equal(
            CsvFeatureLogger.Header,
            lines[0]);
        Assert.Contains(",1,2,3,4,10,2,3,1.4", lines[1]);
    }

    [Fact]
    public async Task WriteAsync_ArchivesExistingCsvWithDifferentHeader()
    {
        var csvPath = Path.Combine(_tempDirectory, "logs", "features.csv");
        Directory.CreateDirectory(Path.GetDirectoryName(csvPath)!);
        await File.WriteAllTextAsync(csvPath, "old_header\nold_value\n");
        var logger = new CsvFeatureLogger(Options.Create(new AgentOptions
        {
            CsvFeaturePath = csvPath
        }));

        await logger.WriteAsync(new FeatureVector
        {
            window_start = DateTimeOffset.Parse("2026-05-06T10:00:00Z"),
            window_end = DateTimeOffset.Parse("2026-05-06T10:00:05Z"),
            created_count = 1,
            total_events = 1,
            estimated_write_intensity = 0.2
        });

        var lines = await File.ReadAllLinesAsync(csvPath);
        var archiveFiles = Directory.GetFiles(Path.GetDirectoryName(csvPath)!, "features.csv.*.bak");

        Assert.Equal(CsvFeatureLogger.Header, lines[0]);
        Assert.Single(archiveFiles);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }
}
