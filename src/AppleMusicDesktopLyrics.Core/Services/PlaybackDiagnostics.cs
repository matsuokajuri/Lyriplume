using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace AppleMusicDesktopLyrics.Core.Services;

public static class PlaybackDiagnostics
{
    private const string DiagnosticsPathVariable = "AMDL_DIAGNOSTICS_PATH";
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static Channel<string>? _channel;
    private static Task? _writerTask;
    private static string? _path;

    public static bool Enabled => Volatile.Read(ref _channel) is not null;
    public static string? Path => Volatile.Read(ref _path);

    public static string? StartFromEnvironment()
    {
        var path = Environment.GetEnvironmentVariable(DiagnosticsPathVariable);
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        lock (Gate)
        {
            if (_channel is not null)
            {
                return _path;
            }

            path = System.IO.Path.GetFullPath(path.Trim());
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            var channel = Channel.CreateUnbounded<string>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false
            });
            _path = path;
            _channel = channel;
            _writerTask = Task.Run(() => WriteLoopAsync(path, channel.Reader));
        }

        Write("monitor.start", new
        {
            processId = Environment.ProcessId,
            stopwatchFrequency = Stopwatch.Frequency
        });
        return path;
    }

    public static void Write(string eventName, object? data = null)
    {
        var channel = Volatile.Read(ref _channel);
        if (channel is null)
        {
            return;
        }

        var line = JsonSerializer.Serialize(new
        {
            timestampUtc = DateTimeOffset.UtcNow,
            stopwatchTicks = Stopwatch.GetTimestamp(),
            eventName,
            data
        }, JsonOptions);
        channel.Writer.TryWrite(line);
    }

    public static void Stop()
    {
        Channel<string>? channel;
        Task? writerTask;
        lock (Gate)
        {
            channel = _channel;
            writerTask = _writerTask;
            _channel = null;
            _writerTask = null;
            _path = null;
        }

        if (channel is null)
        {
            return;
        }

        channel.Writer.TryComplete();
        try
        {
            writerTask?.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
        }
    }

    private static async Task WriteLoopAsync(string path, ChannelReader<string> reader)
    {
        await using var stream = new FileStream(
            path,
            FileMode.Create,
            FileAccess.Write,
            FileShare.ReadWrite,
            bufferSize: 16 * 1024,
            useAsync: true);
        await using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        await foreach (var line in reader.ReadAllAsync())
        {
            await writer.WriteLineAsync(line);
            await writer.FlushAsync();
        }
    }
}
