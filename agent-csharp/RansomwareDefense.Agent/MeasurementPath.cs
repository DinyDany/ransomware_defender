namespace RansomwareDefense.Agent;

internal static class MeasurementPath
{
    public static bool ContainsTarget(string? text, string? targetDirectory)
    {
        if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(targetDirectory))
            return false;

        var target = targetDirectory.TrimEnd('\\', '/');
        return text.Equals(target, StringComparison.OrdinalIgnoreCase)
            || text.Contains(target + "\\", StringComparison.OrdinalIgnoreCase)
            || text.Contains(target + "/", StringComparison.OrdinalIgnoreCase);
    }
}
