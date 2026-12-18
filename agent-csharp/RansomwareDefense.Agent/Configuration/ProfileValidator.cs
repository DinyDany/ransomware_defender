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
        "ControlledEncryptionDemo",
        "IsolatedLabEnforced",
        "IsolatedLabObserveOnly",
        "SilradProcessEvents",
        "SilradProcessEventsEnforced"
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
        var isIsolatedLabEnforced = string.Equals(
            requestedProfile,
            "IsolatedLabEnforced",
            StringComparison.OrdinalIgnoreCase)
            || string.Equals(requestedProfile, "SilradProcessEventsEnforced", StringComparison.OrdinalIgnoreCase);
        var isIsolatedLabObserveOnly = string.Equals(
            requestedProfile,
            "IsolatedLabObserveOnly",
            StringComparison.OrdinalIgnoreCase);
        var isControlledSafeWorkerDemo = isControlledTerminationDemo || isControlledEncryptionDemo;
        var isIsolatedLabProfile = isIsolatedLabEnforced || isIsolatedLabObserveOnly
            || string.Equals(requestedProfile, "SilradProcessEvents", StringComparison.OrdinalIgnoreCase);

        if (requestedProfile.StartsWith("SilradProcessEvents", StringComparison.OrdinalIgnoreCase))
        {
            if (!options.Model.IsProcessEventModel || !string.Equals(options.Model.Mode, "REST", StringComparison.OrdinalIgnoreCase)
                || !new Uri(options.Model.RestEndpoint).AbsolutePath.TrimEnd('/').Equals("/predict-process-events", StringComparison.Ordinal))
                throw new InvalidOperationException("SILRAD process event profiles require the process event schema and /predict-process-events REST endpoint.");
            if (options.SysmonFiltering.IgnoreEventCodes.Count > 0 || options.SysmonFiltering.OnlyEvaluateEventCodes.Count > 0)
                throw new InvalidOperationException("Process event model event codes are fixed by the shared schema; event-code filtering would change its inputs.");
            if (options.SilradModel.DecisionMode is not ("ReportingOnly" or "MlAdvisory" or "MlEnforced"))
                throw new InvalidOperationException("Unsupported process event decision mode.");
            options.SilradModel.Aggregation.Enabled = false;
            options.SilradModel.Aggregation.EnforcementEnabled = false;
            options.Monitoring.EnableFileActivityMonitor = false;
            options.FileActivityModel.EnableFileActivityModel = false;
            warnings.Add("Experimental SILRAD process event model; consult the held-out results before interpreting detections as protection.");
        }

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

            if (!string.Equals(
                    options.Response.AllowedTerminationProcessName,
                    "RansomwareDefense.SafeWorker",
                    StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add($"{requestedProfile} allowed termination process name was reset to SafeWorker.");
                options.Response.AllowedTerminationProcessName = "RansomwareDefense.SafeWorker";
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

        if (isIsolatedLabProfile)
        {
            warnings.Add($"{requestedProfile} is a lab-only full-machine monitoring profile. Do not use it on production systems.");
            if (!string.Equals(options.MonitoringScope.Mode, "FullMachineLab", StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add($"{requestedProfile} requires MonitoringScope.Mode=FullMachineLab.");
            }

            if (!options.MonitoringScope.LabOnly)
            {
                warnings.Add($"{requestedProfile} requires MonitoringScope.LabOnly=true.");
            }

            if (options.Response.AllowProcessTermination)
            {
                warnings.Add($"{requestedProfile} does not use general process termination; resetting AllowProcessTermination=false.");
                options.Response.AllowProcessTermination = false;
            }
        }

        if (!isControlledSafeWorkerDemo && !isIsolatedLabEnforced)
        {
            options.DryRun = true;
            options.Response.DryRun = true;
            options.Response.AllowControlledTestTermination = false;
        }
        else if (!options.Response.AllowControlledTestTermination)
        {
            warnings.Add($"{requestedProfile} selected, but AllowControlledTestTermination is false.");
        }

        if (isIsolatedLabObserveOnly)
        {
            options.Response.EnableResponseEngine = false;
            options.SilradModel.Aggregation.EnforcementEnabled = false;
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
