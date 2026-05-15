using RansomwareDefense.Agent.Monitoring;
using Xunit;

namespace RansomwareDefense.Agent.Tests;

public sealed class SysmonEventRecordTests
{
    [Fact]
    public void SysmonEventRecord_StoresSilradAlignedFields()
    {
        var utcTime = DateTimeOffset.Parse("2026-05-06T10:00:00Z");
        var record = new SysmonEventRecord
        {
            EventCode = 1,
            EventType = "Process Create",
            Image = @"C:\Tools\app.exe",
            CommandLine = "app.exe --safe",
            Company = "Example Ltd",
            ParentImage = @"C:\Windows\explorer.exe",
            ParentCommandLine = "explorer.exe",
            CurrentDirectory = @"C:\Tools",
            Description = "Safe test executable",
            Details = "CreatedFile",
            ImageLoaded = @"C:\Windows\System32\kernel32.dll",
            IntegrityLevel = "Medium",
            IsExecutable = "true",
            OriginalFileName = "app.exe",
            User = "LAB\\User",
            ProcessGuid = "{process-guid}",
            ProcessId = 1234,
            ParentProcessGuid = "{parent-guid}",
            ParentProcessId = 100,
            ParentUser = "LAB\\Parent",
            Product = "Example Product",
            TargetObject = @"HKCU\Software\Test",
            TargetImage = @"C:\Tools\target.exe",
            TargetProcessGUID = "{target-guid}",
            TargetProcessId = 4321,
            TargetUser = "LAB\\Target",
            GrantedAccess = "0x1000",
            SourceThreadId = 55,
            SourceUser = "LAB\\Source",
            TerminalSessionId = 1,
            CallTrace = "trace",
            Signature = "Microsoft",
            SignatureStatus = "Valid",
            Signed = "true",
            RuleName = "test-rule",
            Task = "Process Create",
            UtcTime = utcTime
        };

        Assert.Equal(1, record.EventCode);
        Assert.Equal("Process Create", record.EventType);
        Assert.Equal(1234, record.ProcessId);
        Assert.Equal("Example Ltd", record.Company);
        Assert.Equal("{target-guid}", record.TargetProcessGUID);
        Assert.Equal(55, record.SourceThreadId);
        Assert.Equal(utcTime, record.UtcTime);
    }
}
