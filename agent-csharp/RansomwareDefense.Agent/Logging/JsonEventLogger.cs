using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Monitoring;

namespace RansomwareDefense.Agent.Logging;

public sealed class JsonEventLogger : IAsyncDisposable, IDisposable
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
    
    private readonly AgentOptions _options;
    private readonly MonitoringRuntimeStatus? _status;
    private readonly Channel<PendingLine> _queue = Channel.CreateBounded<PendingLine>(
        new BoundedChannelOptions(65536) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
    private readonly Lazy<Task> _pump;
    private long _instanceFailures;
    public long InstanceWriteFailureCount => Interlocked.Read(ref _instanceFailures);

    public JsonEventLogger(IOptions<AgentOptions> options, MonitoringRuntimeStatus? status = null)
    {
        _options = options.Value;
        _status = status;
        _pump = new Lazy<Task>(() => Task.Run(PumpAsync));
    }

    public static long WriteFailureCount => Interlocked.Read(ref _writeFailureCount);

    public async Task WriteAsync(
        string eventType,
        object payload,
        CancellationToken cancellationToken = default)
    {
        var pending = await EnqueueLineAsync(eventType, payload, cancellationToken);
        await pending.Completion.Task.WaitAsync(cancellationToken);
    }

    public async Task EnqueueAsync(string eventType, object payload, CancellationToken cancellationToken = default)
        => _ = await EnqueueLineAsync(eventType, payload, cancellationToken);

    private async Task<PendingLine> EnqueueLineAsync(string eventType, object payload, CancellationToken cancellationToken)
    {
        var entry = new
        {
            timestamp = DateTimeOffset.UtcNow,
            eventType,
            payload
        };

        var line = JsonSerializer.Serialize(entry, SerializerOptions);

        _ = _pump.Value;
        var pending = new PendingLine(line, DateTimeOffset.UtcNow);
        await _queue.Writer.WriteAsync(pending, cancellationToken);
        _status?.Received("json_logging");
        return pending;
    }

    public async Task FlushAsync(CancellationToken cancellationToken = default)
    {
        if (!_pump.IsValueCreated) return;
        var barrier = new PendingLine(null, DateTimeOffset.UtcNow);
        await _queue.Writer.WriteAsync(barrier, cancellationToken);
        await barrier.Completion.Task.WaitAsync(cancellationToken);
    }

    private async Task PumpAsync()
    {
        var path = Path.GetFullPath(_options.JsonLogPath);
        await foreach (var first in _queue.Reader.ReadAllAsync())
        {
            var batch = new List<PendingLine> { first };
            while (batch.Count < 256 && _queue.Reader.TryRead(out var next)) batch.Add(next);
            var semaphore = PathLocks.GetOrAdd(path, _ => new SemaphoreSlim(1, 1));
            await semaphore.WaitAsync();
            try
            {
                var lines = batch.Where(item => item.Line is not null).Select(item => item.Line);
                var text = string.Join(Environment.NewLine, lines);
                if (text.Length > 0)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    await AppendWithRetryAsync(path, text, CancellationToken.None);
                }
            }
            catch (Exception exception)
            {
                Interlocked.Increment(ref _instanceFailures);
                _status?.Fail("JSON event logging failed; measurement records may be missing.");
                await RecordWriteFailureAsync(path, exception, CancellationToken.None);
            }
            finally
            {
                semaphore.Release();
                foreach (var item in batch)
                {
                    if (item.Line is not null) _status?.Processed("json_logging", item.ReceivedAt);
                    item.Completion.TrySetResult();
                }
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _queue.Writer.TryComplete();
        if (_pump.IsValueCreated) await _pump.Value;
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    private sealed record PendingLine(string? Line, DateTimeOffset ReceivedAt)
    {
        public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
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
                await using var writer = new StreamWriter(stream, new UTF8Encoding(false));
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
