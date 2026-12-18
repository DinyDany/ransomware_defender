namespace RansomwareDefense.Measurements;

internal static class MeasurementTestDirectory
{
    public const string DefaultPath = @"C:\RansomwareDefenseTest";

    public static bool IsControllerRun =>
        Environment.GetEnvironmentVariable("RANSOMWARE_DEFENSE_CONTROLLER_RUN") == "1";

    public static string GetPath()
    {
        if (!IsControllerRun)
            return DefaultPath;

        var runtime = new DirectoryInfo(Directory.GetCurrentDirectory());
        if (runtime.Parent?.Name != "controller_measurements"
            || runtime.Parent.Parent?.Name != "artifacts"
            || !System.Text.RegularExpressions.Regex.IsMatch(runtime.Name, @"^\d{8}_\d{6}_[a-f0-9]{8}$")
            || !File.Exists(Path.Combine(runtime.FullName, "measurement_request.json")))
            throw new InvalidOperationException("Invalid controller measurement directory.");

        var target = Path.Combine(runtime.FullName, "test-files");
        if (!Directory.Exists(target))
            throw new InvalidOperationException("The controller did not create the measurement test directory.");
        RejectReparsePoints(target);
        return target;
    }

    // Test paths may end in files or directories that have not been created yet.
    public static void RejectReparsePoints(string path)
    {
        if (!IsControllerRun)
            return;

        for (string? entry = Path.GetFullPath(path); entry is not null; entry = Path.GetDirectoryName(entry))
        {
            try
            {
                if ((File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException($"A measurement test path points through a link: {entry}");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }
}
