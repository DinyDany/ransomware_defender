using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Features;
using Xunit;

namespace RansomwareDefense.Agent.Tests;

public sealed class FeatureColumnProviderTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(Path.GetTempPath(), $"rd-agent-columns-{Guid.NewGuid():N}");

    [Fact]
    public void GetFeatureColumns_LoadsJsonArrayAndExcludesClassColumn()
    {
        var path = Path.Combine(_tempDirectory, "silrad_feature_columns.json");
        Directory.CreateDirectory(_tempDirectory);
        File.WriteAllText(path, "[\"event.code\",\"Image\",\"class\"]");
        var provider = new FeatureColumnProvider(
            Options.Create(new AgentOptions { ModelFeatureColumnsPath = path }),
            NullLogger<FeatureColumnProvider>.Instance);

        var columns = provider.GetFeatureColumns();

        Assert.Equal(["event.code", "Image"], columns);
    }

    [Fact]
    public void GetFeatureColumns_ReturnsEmptyList_WhenJsonFileIsMissing()
    {
        var provider = new FeatureColumnProvider(
            Options.Create(new AgentOptions { ModelFeatureColumnsPath = Path.Combine(_tempDirectory, "missing.json") }),
            NullLogger<FeatureColumnProvider>.Instance);

        var columns = provider.GetFeatureColumns();

        Assert.Empty(columns);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }
}
