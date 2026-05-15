using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Features;
using RansomwareDefense.Agent.Monitoring;
using Xunit;

namespace RansomwareDefense.Agent.Tests;

public sealed class SysmonFeatureMapperTests
{
    [Fact]
    public void Map_UsesKnownFieldsAndSafeDefaults()
    {
        var mapper = new SysmonFeatureMapper(new FeatureColumnProvider(
            Options.Create(new AgentOptions()),
            NullLogger<FeatureColumnProvider>.Instance));
        var record = new SysmonEventRecord
        {
            EventCode = 1,
            Image = @"C:\Tools\app.exe",
            ProcessId = 1234
        };

        var features = mapper.Map(record, ["event.code", "Image", "CommandLine", "ProcessId", "MissingColumn", "class"]);

        Assert.Equal(1, features["event.code"]);
        Assert.True(features["Image"] > 0);
        Assert.Equal(0, features["CommandLine"]);
        Assert.Equal(1234, features["ProcessId"]);
        Assert.Equal(0, features["MissingColumn"]);
        Assert.False(features.ContainsKey("class"));
    }

    [Fact]
    public void Map_ReturnsValueForEveryNonClassFeatureColumn()
    {
        var mapper = new SysmonFeatureMapper(new FeatureColumnProvider(
            Options.Create(new AgentOptions()),
            NullLogger<FeatureColumnProvider>.Instance));
        var columns = new[]
        {
            "event.code",
            "CallTrace",
            "CommandLine",
            "Image",
            "Signed",
            "TargetProcessGUID",
            "task",
            "class"
        };
        var record = new SysmonEventRecord
        {
            EventCode = 13,
            CallTrace = "trace",
            CommandLine = "cmd.exe /c echo safe",
            Image = @"C:\Windows\System32\cmd.exe",
            Signed = "true",
            TargetProcessGUID = "{target-guid}",
            Task = "Registry Value Set"
        };

        var features = mapper.Map(record, columns);

        Assert.Equal(columns.Length - 1, features.Count);
        Assert.DoesNotContain("class", features.Keys);
        Assert.All(features.Values, value => Assert.True(value >= 0));
        Assert.Equal(1, features["Signed"]);
    }

    [Fact]
    public void Encode_UsesDeterministicStableHashForNonNumericStrings()
    {
        var first = SysmonFeatureMapper.Encode(@"C:\Windows\System32\cmd.exe");
        var second = SysmonFeatureMapper.Encode(@"C:\Windows\System32\cmd.exe");
        var different = SysmonFeatureMapper.Encode(@"C:\Windows\System32\notepad.exe");

        Assert.Equal(first, second);
        Assert.NotEqual(first, different);
        Assert.InRange(first, 1, 99999);
    }

    [Theory]
    [InlineData("", 0)]
    [InlineData("42.5", 42.5)]
    [InlineData("true", 1)]
    [InlineData("false", 0)]
    public void Encode_HandlesEmptyNumericAndBoolValues(string input, double expected)
    {
        Assert.Equal(expected, SysmonFeatureMapper.Encode(input));
    }
}
