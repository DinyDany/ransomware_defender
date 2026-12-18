using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace RansomwareDefense.Agent.Features;

public sealed class FeatureColumnProvider(
    IOptions<AgentOptions> options,
    ILogger<FeatureColumnProvider> logger)
{
    private readonly AgentOptions _options = options.Value;

    public IReadOnlyList<string> GetFeatureColumns()
    {
        if (_options.Model.IsProcessEventModel)
            return ProcessEventSchema.For(_options.Model).FeatureColumns;

        var path = ResolveFeatureColumnsPath(_options.Model.FeatureColumnsPath);
        if (!File.Exists(path))
        {
            logger.LogWarning("Feature columns file was not found: {Path}", path);
            return [];
        }

        try
        {
            var json = File.ReadAllText(path);
            var columns = JsonSerializer.Deserialize<List<string>>(json) ?? [];
            return columns.Where(column => !string.Equals(column, "class", StringComparison.OrdinalIgnoreCase)).ToList();
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Could not read feature columns file: {Path}", path);
            return [];
        }
    }

    private static string ResolveFeatureColumnsPath(string configuredPath)
    {
        if (Path.IsPathRooted(configuredPath))
        {
            return configuredPath;
        }

        foreach (var root in CandidateRoots())
        {
            var candidate = Path.GetFullPath(Path.Combine(root, configuredPath));
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return Path.GetFullPath(configuredPath);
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
}
