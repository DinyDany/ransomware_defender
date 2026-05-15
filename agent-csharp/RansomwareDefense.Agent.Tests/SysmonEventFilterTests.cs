using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Monitoring;
using Xunit;

namespace RansomwareDefense.Agent.Tests;

public sealed class SysmonEventFilterTests
{
    [Fact]
    public void Evaluate_SkipsEvent_WhenImageStartsWithIgnoredPrefix()
    {
        var filter = new SysmonEventFilter(Options.Create(new AgentOptions
        {
            SysmonFiltering = new SysmonFilteringOptions
            {
                IgnoreImages = [@"C:\Program Files\Git\"],
                OnlyEvaluateEventCodes = [1, 11]
            }
        }));

        var result = filter.Evaluate(new SysmonEventRecord
        {
            EventCode = 1,
            Image = @"C:\Program Files\Git\cmd\git.exe"
        });

        Assert.False(result.ShouldEvaluate);
        Assert.Contains("IgnoreImages", result.Reason);
    }

    [Fact]
    public void Evaluate_AllowsEvent_WhenEventCodeIsInOnlyEvaluateList()
    {
        var filter = new SysmonEventFilter(Options.Create(new AgentOptions
        {
            SysmonFiltering = new SysmonFilteringOptions
            {
                OnlyEvaluateEventCodes = [1, 11, 15, 22]
            }
        }));

        var result = filter.Evaluate(new SysmonEventRecord
        {
            EventCode = 11,
            Image = @"C:\Windows\System32\notepad.exe"
        });

        Assert.True(result.ShouldEvaluate);
    }

    [Fact]
    public void Evaluate_SkipsEvent_WhenEventCodeIsOutsideOnlyEvaluateList()
    {
        var filter = new SysmonEventFilter(Options.Create(new AgentOptions
        {
            SysmonFiltering = new SysmonFilteringOptions
            {
                OnlyEvaluateEventCodes = [1, 11]
            }
        }));

        var result = filter.Evaluate(new SysmonEventRecord
        {
            EventCode = 22,
            Image = @"C:\Windows\System32\dns.exe"
        });

        Assert.False(result.ShouldEvaluate);
        Assert.Contains("OnlyEvaluateEventCodes", result.Reason);
    }
}
