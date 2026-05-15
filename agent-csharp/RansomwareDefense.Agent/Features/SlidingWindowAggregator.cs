using Microsoft.Extensions.Options;

namespace RansomwareDefense.Agent.Features;

public sealed class SlidingWindowAggregator
{
    private readonly object _sync = new();
    private readonly List<FileActivityEvent> _events = [];
    private readonly TimeSpan _window;

    public SlidingWindowAggregator(IOptions<AgentOptions> options)
        : this(TimeSpan.FromSeconds(Math.Max(1, options.Value.MonitoringWindowSeconds)))
    {
    }

    public SlidingWindowAggregator(TimeSpan window)
    {
        _window = window;
    }

    public void Record(FileActivityEvent fileEvent)
    {
        lock (_sync)
        {
            _events.Add(fileEvent);
            PruneOlderThan(fileEvent.Timestamp - _window - _window);
        }
    }

    public FeatureVector GetCurrentWindow(DateTimeOffset windowEnd)
    {
        lock (_sync)
        {
            return BuildVector(windowEnd);
        }
    }

    public FeatureVector TakeSnapshot(DateTimeOffset windowEnd)
    {
        lock (_sync)
        {
            var vector = BuildVector(windowEnd);
            _events.RemoveAll(fileEvent => fileEvent.Timestamp <= windowEnd);
            return vector;
        }
    }

    private FeatureVector BuildVector(DateTimeOffset windowEnd)
    {
        var windowStart = windowEnd - _window;
        var eventsInWindow = _events
            .Where(fileEvent => fileEvent.Timestamp > windowStart && fileEvent.Timestamp <= windowEnd)
            .ToList();
        var createdCount = Count(eventsInWindow, "created");
        var changedCount = Count(eventsInWindow, "changed");
        var deletedCount = Count(eventsInWindow, "deleted");
        var renamedCount = Count(eventsInWindow, "renamed");
        var totalEvents = createdCount + changedCount + deletedCount + renamedCount;

        return new FeatureVector
        {
            window_start = windowStart,
            window_end = windowEnd,
            created_count = createdCount,
            changed_count = changedCount,
            deleted_count = deletedCount,
            renamed_count = renamedCount,
            total_events = totalEvents,
            unique_extension_count = eventsInWindow
                .Select(fileEvent => Path.GetExtension(fileEvent.Path))
                .Where(extension => !string.IsNullOrWhiteSpace(extension))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count(),
            unique_directory_count = eventsInWindow
                .Select(fileEvent => Path.GetDirectoryName(fileEvent.Path))
                .Where(directory => !string.IsNullOrWhiteSpace(directory))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count(),
            estimated_write_intensity = CalculateEstimatedWriteIntensity(
                createdCount,
                changedCount,
                renamedCount,
                _window),
            ContextAnalysis = BuildContextAnalysis(eventsInWindow, totalEvents)
        };
    }

    private void PruneOlderThan(DateTimeOffset cutoff)
    {
        _events.RemoveAll(fileEvent => fileEvent.Timestamp < cutoff);
    }

    private static int Count(IReadOnlyCollection<FileActivityEvent> eventsInWindow, string eventType)
    {
        return eventsInWindow.Count(fileEvent =>
            string.Equals(fileEvent.EventType, eventType, StringComparison.OrdinalIgnoreCase));
    }

    private static double CalculateEstimatedWriteIntensity(
        int createdCount,
        int changedCount,
        int renamedCount,
        TimeSpan window)
    {
        return Math.Round((changedCount + renamedCount + createdCount) / Math.Max(1, window.TotalSeconds), 3);
    }

    private static FileActivityContextAnalysis BuildContextAnalysis(
        IReadOnlyCollection<FileActivityEvent> eventsInWindow,
        int totalEvents)
    {
        if (totalEvents == 0)
        {
            return FileActivityContextAnalysis.Empty;
        }

        var renamedCount = Count(eventsInWindow, "renamed");
        var deletedCount = Count(eventsInWindow, "deleted");
        var changedCount = Count(eventsInWindow, "changed");
        var encryptedExtensionCount = eventsInWindow.Count(HasEncryptedTestExtension);
        var createdEncryptedFileCount = eventsInWindow.Count(fileEvent =>
            string.Equals(fileEvent.EventType, "created", StringComparison.OrdinalIgnoreCase)
            && HasEncryptedTestExtension(fileEvent));
        var extensionChangeCount = eventsInWindow.Count(IsExtensionChange);
        var originalToEncryptedRenameCount = eventsInWindow.Count(IsOriginalToEncryptedRename);
        var rapidContentRewriteCount = eventsInWindow.Count(fileEvent =>
            string.Equals(fileEvent.EventType, "changed", StringComparison.OrdinalIgnoreCase)
            && !IsBuildLikePath(fileEvent));
        var highEntropyWriteIndicator = encryptedExtensionCount >= 5
            || createdEncryptedFileCount >= 5
            || originalToEncryptedRenameCount >= 5
            || (extensionChangeCount >= 10 && rapidContentRewriteCount >= 10)
            ? 1
            : 0;

        return new FileActivityContextAnalysis
        {
            BuildLikePathCount = eventsInWindow.Count(IsBuildLikePath),
            TempLikePathCount = eventsInWindow.Count(IsTempLikePath),
            ExecutableOutputCount = eventsInWindow.Count(IsExecutableOutput),
            SuspiciousExtensionChangeCount = eventsInWindow.Count(IsSuspiciousExtensionChange),
            EncryptedExtensionCount = encryptedExtensionCount,
            EncryptedExtensionRatio = Math.Round(encryptedExtensionCount / (double)totalEvents, 3),
            HighEntropyWriteIndicator = highEntropyWriteIndicator,
            ExtensionChangeCount = extensionChangeCount,
            ExtensionChangeRatio = Math.Round(extensionChangeCount / (double)totalEvents, 3),
            RapidContentRewriteCount = rapidContentRewriteCount,
            CreatedEncryptedFileCount = createdEncryptedFileCount,
            OriginalToEncryptedRenameCount = originalToEncryptedRenameCount,
            RenameRatio = Math.Round(renamedCount / (double)totalEvents, 3),
            DeleteRatio = Math.Round(deletedCount / (double)totalEvents, 3),
            ChangeRatio = Math.Round(changedCount / (double)totalEvents, 3)
        };
    }

    private static bool IsBuildLikePath(FileActivityEvent fileEvent)
    {
        var text = $"{fileEvent.Path} {fileEvent.OldPath}".ToLowerInvariant();
        return text.Contains("\\bin\\", StringComparison.Ordinal)
            || text.Contains("\\obj\\", StringComparison.Ordinal)
            || text.Contains("\\cache\\", StringComparison.Ordinal)
            || text.Contains("\\node_modules\\", StringComparison.Ordinal)
            || text.Contains("\\dist\\", StringComparison.Ordinal)
            || text.Contains("\\build\\", StringComparison.Ordinal)
            || text.Contains("\\target\\", StringComparison.Ordinal)
            || text.Contains("\\packages\\", StringComparison.Ordinal)
            || HasBuildLikeExtension(fileEvent.Path)
            || (!string.IsNullOrWhiteSpace(fileEvent.OldPath) && HasBuildLikeExtension(fileEvent.OldPath));
    }

    private static bool IsTempLikePath(FileActivityEvent fileEvent)
    {
        var text = $"{fileEvent.Path} {fileEvent.OldPath}".ToLowerInvariant();
        return text.Contains("\\tmp\\", StringComparison.Ordinal)
            || text.Contains("\\temp\\", StringComparison.Ordinal)
            || text.Contains(".tmp", StringComparison.Ordinal)
            || text.Contains(".cache", StringComparison.Ordinal);
    }

    private static bool IsExecutableOutput(FileActivityEvent fileEvent)
    {
        var extension = Path.GetExtension(fileEvent.Path);
        return extension.Equals(".dll", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".pdb", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".obj", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".exe", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSuspiciousExtensionChange(FileActivityEvent fileEvent)
    {
        if (!string.Equals(fileEvent.EventType, "renamed", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(fileEvent.OldPath))
        {
            return false;
        }

        var oldExtension = Path.GetExtension(fileEvent.OldPath);
        var newExtension = Path.GetExtension(fileEvent.Path);
        if (string.Equals(oldExtension, newExtension, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return !HasBuildLikeExtension(fileEvent.Path)
            && !newExtension.Equals(".txt", StringComparison.OrdinalIgnoreCase)
            && !newExtension.Equals(".log", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsExtensionChange(FileActivityEvent fileEvent)
    {
        if (!string.Equals(fileEvent.EventType, "renamed", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(fileEvent.OldPath))
        {
            return false;
        }

        return !string.Equals(
            GetRansomwareDefenseExtension(fileEvent.OldPath),
            GetRansomwareDefenseExtension(fileEvent.Path),
            StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsOriginalToEncryptedRename(FileActivityEvent fileEvent)
    {
        return string.Equals(fileEvent.EventType, "renamed", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(fileEvent.OldPath)
            && !HasEncryptedTestExtension(fileEvent.OldPath)
            && HasEncryptedTestExtension(fileEvent.Path);
    }

    private static bool HasEncryptedTestExtension(FileActivityEvent fileEvent)
    {
        return HasEncryptedTestExtension(fileEvent.Path)
            || (!string.IsNullOrWhiteSpace(fileEvent.OldPath) && HasEncryptedTestExtension(fileEvent.OldPath));
    }

    private static bool HasEncryptedTestExtension(string? path)
    {
        return !string.IsNullOrWhiteSpace(path)
            && path.EndsWith(".enc.test", StringComparison.OrdinalIgnoreCase);
    }

    private static string GetRansomwareDefenseExtension(string? path)
    {
        if (HasEncryptedTestExtension(path))
        {
            return ".enc.test";
        }

        return string.IsNullOrWhiteSpace(path) ? string.Empty : Path.GetExtension(path);
    }

    private static bool HasBuildLikeExtension(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var extension = Path.GetExtension(path);
        return extension.Equals(".dll", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".pdb", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".obj", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".cache", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".tmp", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".log", StringComparison.OrdinalIgnoreCase);
    }
}
