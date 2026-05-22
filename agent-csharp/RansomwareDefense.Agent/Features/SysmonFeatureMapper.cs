using System.Globalization;
using System.Text;
using RansomwareDefense.Agent.Monitoring;

namespace RansomwareDefense.Agent.Features;

public sealed class SysmonFeatureMapper(FeatureColumnProvider featureColumnProvider)
{
    public IReadOnlyDictionary<string, double> Map(SysmonEventRecord record)
    {
        var columns = featureColumnProvider.GetFeatureColumns();
        return Map(record, columns);
    }

    public IReadOnlyDictionary<string, double> Map(SysmonEventRecord record, IEnumerable<string> featureColumns)
    {
        var values = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var column in featureColumns)
        {
            if (string.Equals(column, "class", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            values[column] = Encode(GetRawValue(record, column));
        }

        return values;
    }

    public static double Encode(object? value)
    {
        if (value is null)
        {
            return 0;
        }

        if (value is bool boolean)
        {
            return boolean ? 1 : 0;
        }

        if (value is int integer)
        {
            return integer;
        }

        if (value is long longInteger)
        {
            return longInteger;
        }

        if (value is double doubleValue)
        {
            return doubleValue;
        }

        var text = Convert.ToString(value, CultureInfo.InvariantCulture);
        if (string.IsNullOrWhiteSpace(text) || string.Equals(text, "unknown", StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        if (bool.TryParse(text, out var parsedBoolean))
        {
            return parsedBoolean ? 1 : 0;
        }

        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedDouble))
        {
            return parsedDouble;
        }

        return StableHash(text) % 100000;
    }

    private static object? GetRawValue(SysmonEventRecord record, string column)
    {
        return column switch
        {
            "event.code" => record.EventCode,
            "CallTrace" => record.CallTrace,
            "CommandLine" => record.CommandLine,
            "Company" => record.Company,
            "CurrentDirectory" => record.CurrentDirectory,
            "Description" => record.Description,
            "Details" => record.Details,
            "EventType" => record.EventType,
            "GrantedAccess" => record.GrantedAccess,
            "Image" => record.Image,
            "ImageLoaded" => record.ImageLoaded,
            "IntegrityLevel" => record.IntegrityLevel,
            "IsExecutable" => record.IsExecutable,
            "OriginalFileName" => record.OriginalFileName,
            "ParentCommandLine" => record.ParentCommandLine,
            "ParentImage" => record.ParentImage,
            "ParentProcessGuid" => record.ParentProcessGuid,
            "ParentProcessId" => record.ParentProcessId,
            "ParentUser" => record.ParentUser,
            "PipeName" => record.TargetObject,
            "ProcessGuid" => record.ProcessGuid,
            "ProcessId" => record.ProcessId,
            "Product" => record.Product,
            "RuleName" => record.RuleName,
            "Signature" => record.Signature,
            "SignatureStatus" => record.SignatureStatus,
            "Signed" => record.Signed,
            "SourceThreadId" => record.SourceThreadId,
            "SourceUser" => record.SourceUser,
            "TargetImage" => record.TargetImage,
            "TargetObject" => record.TargetObject,
            "TargetProcessGUID" => record.TargetProcessGUID,
            "TargetProcessId" => record.TargetProcessId,
            "TargetUser" => record.TargetUser,
            "TerminalSessionId" => record.TerminalSessionId,
            "Type" => record.Details,
            "User" => record.User,
            "task" => record.Task,
            "Task" => record.Task,
            _ => null
        };
    }

    private static double StableHash(string value)
    {
        const ulong offset = 14695981039346656037;
        const ulong prime = 1099511628211;

        var hash = offset;
        foreach (var currentByte in Encoding.UTF8.GetBytes(value))
        {
            hash ^= currentByte;
            hash *= prime;
        }

        return hash & 0x7FFFFFFFFFFFFFFF;
    }
}
