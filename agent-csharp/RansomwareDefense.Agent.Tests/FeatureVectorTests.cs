using RansomwareDefense.Agent.Features;
using Xunit;

namespace RansomwareDefense.Agent.Tests;

public sealed class FeatureVectorTests
{
    [Fact]
    public void FeatureVector_StoresMlReadyFields()
    {
        var windowStart = DateTimeOffset.UtcNow;
        var windowEnd = windowStart.AddSeconds(5);
        var vector = new FeatureVector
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
            estimated_write_intensity = 1.95
        };

        Assert.Equal(windowStart, vector.window_start);
        Assert.Equal(windowEnd, vector.window_end);
        Assert.Equal(1, vector.created_count);
        Assert.Equal(2, vector.changed_count);
        Assert.Equal(3, vector.deleted_count);
        Assert.Equal(4, vector.renamed_count);
        Assert.Equal(10, vector.total_events);
        Assert.Equal(2, vector.unique_extension_count);
        Assert.Equal(3, vector.unique_directory_count);
        Assert.Equal(1.95, vector.estimated_write_intensity);
    }
}
