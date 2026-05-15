using RansomwareDefense.Agent.Configuration;
using Xunit;

namespace RansomwareDefense.Agent.Tests;

public sealed class ProfileValidatorTests
{
    [Theory]
    [InlineData("DemoSafe")]
    [InlineData("Research")]
    [InlineData("QuietMonitoring")]
    [InlineData("ControlledTerminationDemo")]
    [InlineData("ControlledEncryptionDemo")]
    public void Validate_AcceptsKnownProfiles(string profile)
    {
        var options = SafeOptions(profile);
        var result = new ProfileValidator().Validate(options);

        Assert.Equal(profile, result.ActiveProfile);
        Assert.Equal(profile, options.Profile);
        if (profile is "ControlledTerminationDemo" or "ControlledEncryptionDemo")
        {
            Assert.Contains(result.Warnings, warning => warning.Contains("SafeWorker", StringComparison.Ordinal));
        }
        else
        {
            Assert.Empty(result.Warnings);
        }
    }

    [Fact]
    public void Validate_FallsBackToDemoSafe_WhenProfileIsUnknown()
    {
        var options = SafeOptions("Experimental");
        var result = new ProfileValidator().Validate(options);

        Assert.Equal("DemoSafe", result.ActiveProfile);
        Assert.Equal("DemoSafe", options.Profile);
        Assert.Contains(result.Warnings, warning => warning.Contains("Unknown profile 'Experimental'", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_WarnsAndDisablesProcessTermination()
    {
        var options = SafeOptions("DemoSafe");
        options.Response.AllowProcessTermination = true;

        var result = new ProfileValidator().Validate(options);

        Assert.False(options.Response.AllowProcessTermination);
        Assert.Contains("Process termination is enabled in config but DryRun prevents real actions.", result.Warnings);
        Assert.Contains("General process termination is not supported in this prototype.", result.Warnings);
    }

    [Fact]
    public void Validate_ControlledTerminationDemo_AllowsOnlySafeWorker()
    {
        var options = SafeOptions("ControlledTerminationDemo");
        options.DryRun = false;
        options.Response.DryRun = false;
        options.Response.AllowControlledTestTermination = true;
        options.Response.AllowedTestProcessNames = ["RansomwareDefense.SafeWorker", "notepad"];

        var result = new ProfileValidator().Validate(options);

        Assert.Equal("ControlledTerminationDemo", result.ActiveProfile);
        Assert.False(options.DryRun);
        Assert.False(options.Response.DryRun);
        Assert.True(options.Response.AllowControlledTestTermination);
        Assert.Equal(["RansomwareDefense.SafeWorker"], options.Response.AllowedTestProcessNames);
        Assert.Contains(result.Warnings, warning => warning.Contains("SafeWorker", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_ControlledEncryptionDemo_AllowsOnlySafeWorker()
    {
        var options = SafeOptions("ControlledEncryptionDemo");
        options.DryRun = false;
        options.Response.DryRun = false;
        options.Response.AllowControlledTestTermination = true;
        options.Response.AllowedTestProcessNames = ["RansomwareDefense.SafeWorker", "calc"];

        var result = new ProfileValidator().Validate(options);

        Assert.Equal("ControlledEncryptionDemo", result.ActiveProfile);
        Assert.False(options.DryRun);
        Assert.False(options.Response.DryRun);
        Assert.True(options.Response.AllowControlledTestTermination);
        Assert.Equal(["RansomwareDefense.SafeWorker"], options.Response.AllowedTestProcessNames);
        Assert.Contains(result.Warnings, warning => warning.Contains("SafeWorker", StringComparison.Ordinal));
    }

    private static AgentOptions SafeOptions(string profile)
    {
        return new AgentOptions
        {
            Profile = profile,
            DryRun = true,
            Monitoring =
            {
                EnableFileActivityMonitor = true,
                EnableSysmonEventMonitor = true
            },
            Model =
            {
                Mode = "REST"
            },
            Notifications =
            {
                EnableConsoleNotifications = true,
                MinSeverity = "medium"
            },
            Response =
            {
                DryRun = true,
                EnableResponseEngine = true,
                AllowProcessTermination = false
            },
            SysmonFiltering =
            {
                LogIgnoredEvents = false
            }
        };
    }
}
