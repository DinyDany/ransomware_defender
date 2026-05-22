using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace RansomwareDefense.Agent.Logging;

public sealed class JsonEventLogger(IOptions<AgentOptions> options)
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> PathLocks = new();
    private static readonly SemaphoreSlim DiagnosticsLock = new(1, 1);
    private static long _writeFailureCount;
    private static readonly TimeSpan[] RetryDelays =
    [
        TimeSpan.FromMilliseconds(50),
        TimeSpan.FromMilliseconds(100),
        TimeSpan.FromMilliseconds(200)
    ];
    
    private readonly AgentOptions _options = options.Value;

    public static long WriteFailureCount => Interlocked.Read(ref _writeFailureCount);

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
            await AppendWithRetryAsync(path, line, cancellationToken);
        }
        catch (Exception exception)
        {
            await RecordWriteFailureAsync(path, exception, cancellationToken);
        }
        finally
        {
            semaphore.Release();
        }
    }

    private static async Task AppendWithRetryAsync(
        string path,
        string line,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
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
                await writer.FlushAsync(cancellationToken);
                return;
            }
            catch (IOException) when (attempt < RetryDelays.Length)
            {
                await Task.Delay(RetryDelays[attempt], cancellationToken);
            }
        }
    }

    private async Task RecordWriteFailureAsync(
        string path,
        Exception exception,
        CancellationToken cancellationToken)
    {
        var failureCount = Interlocked.Increment(ref _writeFailureCount);
        var message = $"JsonEventLogger write failed for {path}: {exception.Message}";
        System.Diagnostics.Debug.WriteLine(message);
        Console.Error.WriteLine(message);

        await WriteDiagnosticsAsync(path, exception, failureCount, cancellationToken);
    }

    private async Task WriteDiagnosticsAsync(
        string failedPath,
        Exception exception,
        long failureCount,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_options.LoggerDiagnosticsPath))
        {
            return;
        }

        try
        {
            var diagnosticsPath = Path.GetFullPath(_options.LoggerDiagnosticsPath);
            var directory = Path.GetDirectoryName(diagnosticsPath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var diagnostics = new
            {
                generated_at = DateTimeOffset.UtcNow,
                logging_write_failures = failureCount,
                last_failed_path = failedPath,
                last_error = exception.Message
            };
            var json = JsonSerializer.Serialize(diagnostics, SerializerOptions);

            await DiagnosticsLock.WaitAsync(cancellationToken);
            try
            {
                await File.WriteAllTextAsync(diagnosticsPath, json + Environment.NewLine, cancellationToken);
            }
            finally
            {
                DiagnosticsLock.Release();
            }
        }
        catch (Exception diagnosticsException) when (diagnosticsException is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            System.Diagnostics.Debug.WriteLine($"JsonEventLogger diagnostics write failed: {diagnosticsException.Message}");
            Console.Error.WriteLine($"JsonEventLogger diagnostics write failed: {diagnosticsException.Message}");
        }
    }
}
