using RansomwareDefense.Agent.Features;
using Xunit;

namespace RansomwareDefense.Agent.Tests;

public sealed class SlidingWindowAggregatorTests
{
    [Fact]
    public void GetCurrentWindow_CountsFileEventsInsideFiveSecondWindow()
    {
        var aggregator = new SlidingWindowAggregator(TimeSpan.FromSeconds(5));
        var now = DateTimeOffset.UtcNow;

        aggregator.Record(new FileActivityEvent(now.AddSeconds(-4), "created", @"C:\RansomwareDefenseTest\a.txt"));
        aggregator.Record(new FileActivityEvent(now.AddSeconds(-3), "changed", @"C:\RansomwareDefenseTest\a.txt"));
        aggregator.Record(new FileActivityEvent(now.AddSeconds(-2), "deleted", @"C:\RansomwareDefenseTest\b.docx"));
        aggregator.Record(new FileActivityEvent(now.AddSeconds(-1), "renamed", @"C:\RansomwareDefenseTest\c.xlsx", @"C:\RansomwareDefenseTest\c.tmp"));
        aggregator.Record(new FileActivityEvent(now.AddSeconds(-8), "changed", @"C:\RansomwareDefenseTest\old.txt"));

        var features = aggregator.GetCurrentWindow(now);

        Assert.Equal(now.AddSeconds(-5), features.window_start);
        Assert.Equal(now, features.window_end);
        Assert.Equal(1, features.created_count);
        Assert.Equal(1, features.changed_count);
        Assert.Equal(1, features.deleted_count);
        Assert.Equal(1, features.renamed_count);
        Assert.Equal(4, features.total_events);
        Assert.Equal(3, features.unique_extension_count);
        Assert.Equal(1, features.unique_directory_count);
        Assert.Equal(0.6, features.estimated_write_intensity);
    }

    [Fact]
    public void TakeSnapshot_RemovesEventsAlreadyIncludedInWindow()
    {
        var aggregator = new SlidingWindowAggregator(TimeSpan.FromSeconds(5));
        var now = DateTimeOffset.UtcNow;

        aggregator.Record(new FileActivityEvent(now.AddSeconds(-1), "changed", @"C:\RansomwareDefenseTest\a.txt"));

        var first = aggregator.TakeSnapshot(now);
        var second = aggregator.GetCurrentWindow(now.AddSeconds(1));

        Assert.Equal(1, first.total_events);
        Assert.Equal(0, second.total_events);
    }

    [Fact]
    public void GetCurrentWindow_CountsControlledEncryptionSignals()
    {
        var aggregator = new SlidingWindowAggregator(TimeSpan.FromSeconds(5));
        var now = DateTimeOffset.UtcNow;

        for (var index = 0; index < 10; index++)
        {
            aggregator.Record(new FileActivityEvent(
                now.AddMilliseconds(index),
                "renamed",
                $@"C:\RansomwareDefenseTest\safe-test-{index:D4}.txt.enc.test",
                $@"C:\RansomwareDefenseTest\safe-test-{index:D4}.txt"));
        }

        var features = aggregator.GetCurrentWindow(now.AddSeconds(1));

        Assert.Equal(10, features.ContextAnalysis.EncryptedExtensionCount);
        Assert.Equal(10, features.ContextAnalysis.ExtensionChangeCount);
        Assert.Equal(10, features.ContextAnalysis.OriginalToEncryptedRenameCount);
        Assert.Equal(1, features.ContextAnalysis.HighEntropyWriteIndicator);
    }
}
