namespace RansomwareDefense.Agent.Configuration;

public sealed class ProfileValidator
{
    public const string DefaultProfile = "DemoSafe";

    private static readonly HashSet<string> KnownProfiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "DemoSafe",
        "Research",
        "QuietMonitoring",
        "ControlledTerminationDemo",
        "ControlledEncryptionDemo"
    };

    public ProfileValidationResult Validate(AgentOptions options)
    {
        var warnings = new List<string>();
        var requestedProfile = string.IsNullOrWhiteSpace(options.Profile)
            ? DefaultProfile
            : options.Profile.Trim();

        if (!KnownProfiles.Contains(requestedProfile))
        {
            warnings.Add($"Unknown profile '{requestedProfile}'. Falling back to DemoSafe.");
            requestedProfile = DefaultProfile;
        }

        options.Profile = requestedProfile;

        var isControlledTerminationDemo = string.Equals(
            requestedProfile,
            "ControlledTerminationDemo",
            StringComparison.OrdinalIgnoreCase);
        var isControlledEncryptionDemo = string.Equals(
            requestedProfile,
            "ControlledEncryptionDemo",
            StringComparison.OrdinalIgnoreCase);
        var isControlledSafeWorkerDemo = isControlledTerminationDemo || isControlledEncryptionDemo;

        if (isControlledSafeWorkerDemo)
        {
            warnings.Add($"{requestedProfile} is only for the RansomwareDefense.SafeWorker test process.");
            if (options.Response.AllowedTestProcessNames.Any(name =>
                    !string.Equals(name, "RansomwareDefense.SafeWorker", StringComparison.OrdinalIgnoreCase)))
            {
                warnings.Add($"{requestedProfile} allowed process list contained non-SafeWorker entries; they were removed.");
            }

            options.Response.AllowedTestProcessNames = options.Response.AllowedTestProcessNames
                .Where(name => string.Equals(name, "RansomwareDefense.SafeWorker", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (options.Response.AllowedTestProcessNames.Count == 0)
            {
                options.Response.AllowedTestProcessNames.Add("RansomwareDefense.SafeWorker");
            }
        }

        if (options.Response.AllowProcessTermination && (options.DryRun || options.Response.DryRun))
        {
            warnings.Add("Process termination is enabled in config but DryRun prevents real actions.");
        }

        if (options.Response.AllowProcessTermination)
        {
            warnings.Add("General process termination is not supported in this prototype.");
            if (!isControlledSafeWorkerDemo)
            {
                options.Response.AllowProcessTermination = false;
            }
        }

        if (!isControlledSafeWorkerDemo)
        {
            options.DryRun = true;
            options.Response.DryRun = true;
            options.Response.AllowControlledTestTermination = false;
        }
        else if (!options.Response.AllowControlledTestTermination)
        {
            warnings.Add($"{requestedProfile} selected, but AllowControlledTestTermination is false.");
        }

        return new ProfileValidationResult(options.Profile, warnings);
    }

    public static bool IsKnownProfile(string profile)
    {
        return KnownProfiles.Contains(profile);
    }
}

public sealed record ProfileValidationResult(
    string ActiveProfile,
    IReadOnlyList<string> Warnings);
