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
    public void SysmonEventMonitor_UsesFullConfiguredSilradEventCodeList()
    {
        var options = new AgentOptions();

#pragma warning disable CA1416
        var eventIds = SysmonEventMonitor.ResolveConfiguredScoredEventIds(options);
        var query = SysmonEventMonitor.BuildEventLogQuery(eventIds);
#pragma warning restore CA1416

        Assert.Equal(new[] { 1, 7, 10, 11, 12, 13, 17, 22, 23, 25 }, eventIds);
        Assert.Contains("EventID=13", query);
        Assert.Contains("EventID=17", query);
        Assert.Contains("EventID=25", query);
    }

    [Theory]
    [InlineData(13, "Registry Value Set")]
    [InlineData(17, "Pipe Created")]
    [InlineData(25, "Process Tampering")]
    public void Map_HandlesAdditionalSilradRelevantSysmonEvents(int eventCode, string eventType)
    {
        var mapper = new SysmonFeatureMapper(new FeatureColumnProvider(
            Options.Create(new AgentOptions()),
            NullLogger<FeatureColumnProvider>.Instance));
        var targetObject = eventCode == 17
            ? @"\ransomware-defense-test-pipe"
            : @"C:\RansomwareDefenseTest\sample.txt";
        var record = new SysmonEventRecord
        {
            EventCode = eventCode,
            EventType = eventType,
            Image = @"C:\Users\KomPhone\Documents\GitHub\ransomware_defender\simulator\RansomwareDefense.SafeWorker\bin\Debug\net8.0\RansomwareDefense.SafeWorker.exe",
            ProcessGuid = "{process-guid}",
            ProcessId = 4242,
            TargetObject = targetObject,
            Details = eventCode == 25 ? "Image is replaced" : "safe test value",
            User = @"TEST\User"
        };

        var features = mapper.Map(record, [
            "event.code",
            "Image",
            "TargetObject",
            "Details",
            "EventType",
            "PipeName",
            "Type",
            "User",
            "ProcessGuid",
            "ProcessId",
            "MissingColumn",
            "class"
        ]);

        Assert.Equal(eventCode, features["event.code"]);
        Assert.True(features["Image"] > 0);
        Assert.True(features["TargetObject"] > 0);
        Assert.True(features["EventType"] > 0);
        Assert.True(features["User"] > 0);
        Assert.True(features["ProcessGuid"] > 0);
        Assert.Equal(4242, features["ProcessId"]);
        Assert.Equal(0, features["MissingColumn"]);
        Assert.False(features.ContainsKey("class"));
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
