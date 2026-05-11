using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace RansomwareDefense.Agent.Logging;

public sealed class JsonEventLogger(IOptions<AgentOptions> options)
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> PathLocks = new();
    
    private readonly AgentOptions _options = options.Value;

    public async Task WriteAsync(
        string eventType,
        object payload,
        CancellationToken cancellationToken = default)
    {
        var path = Path.GetFullPath(_options.JsonLogPath);
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var entry = new
        {
            timestamp = DateTimeOffset.UtcNow,
            eventType,
            payload
        };

        var line = JsonSerializer.Serialize(entry, SerializerOptions);

        var semaphore = PathLocks.GetOrAdd(path, _ => new SemaphoreSlim(1, 1));
        await semaphore.WaitAsync(cancellationToken);
        try
        {
            await using var stream = new FileStream(
                path,
                FileMode.Append,
                FileAccess.Write,
                FileShare.ReadWrite,
                bufferSize: 4096,
                useAsync: true);
            await using var writer = new StreamWriter(stream, Encoding.UTF8);
            await writer.WriteLineAsync(line);
            await writer.FlushAsync();
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine($"JsonEventLogger write failed for {path}: {exception.Message}");
        }
        finally
        {
            semaphore.Release();
        }
    }
}
