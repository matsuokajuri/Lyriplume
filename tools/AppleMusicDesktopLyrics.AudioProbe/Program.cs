using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

var options = ParseArguments(args);
if (options is null)
{
    return;
}

using var cancellation = new CancellationTokenSource();
ConsoleCancelEventHandler cancelHandler = (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancellation.Cancel();
};
Console.CancelKeyPress += cancelHandler;

try
{
    await SampleAsync(options, cancellation.Token);
}
catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
{
    // Ctrl+C closes the output cleanly, leaving a valid JSONL prefix.
}
finally
{
    Console.CancelKeyPress -= cancelHandler;
}

static ProbeOptions? ParseArguments(string[] args)
{
    if (args.Length == 1 && args[0] is "--help" or "-h")
    {
        Console.Error.WriteLine(
            "Usage: dotnet run --project tools/AppleMusicDesktopLyrics.AudioProbe -c Release -- " +
            "--seconds 120 --output <path>");
        return null;
    }

    int? seconds = null;
    string? output = null;
    for (var index = 0; index < args.Length; index++)
    {
        switch (args[index])
        {
            case "--seconds" when index + 1 < args.Length:
                if (!int.TryParse(args[++index], out var parsedSeconds)
                    || parsedSeconds is < 1 or > 3600)
                {
                    throw new ArgumentException("--seconds must be an integer from 1 to 3600.");
                }

                seconds = parsedSeconds;
                break;
            case "--output" when index + 1 < args.Length:
                output = args[++index];
                break;
            default:
                throw new ArgumentException($"Unexpected or incomplete argument: {args[index]}");
        }
    }

    if (seconds is null || string.IsNullOrWhiteSpace(output))
    {
        throw new ArgumentException("Both --seconds and --output are required.");
    }

    return new ProbeOptions(seconds.Value, Path.GetFullPath(output));
}

static async Task SampleAsync(ProbeOptions options, CancellationToken cancellationToken)
{
    var directory = Path.GetDirectoryName(options.OutputPath);
    if (!string.IsNullOrEmpty(directory))
    {
        Directory.CreateDirectory(directory);
    }

    // CreateNew avoids silently overwriting an earlier diagnostic capture.
    await using var stream = new FileStream(
        options.OutputPath,
        FileMode.CreateNew,
        FileAccess.Write,
        FileShare.Read,
        bufferSize: 16 * 1024,
        useAsync: true);
    await using var writer = new StreamWriter(stream);
    using var enumerator = new MMDeviceEnumerator();

    var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };
    var start = Stopwatch.GetTimestamp();
    var duration = TimeSpan.FromSeconds(options.Seconds);
    var sessions = new List<CachedSession>();
    var nextEnumeration = start;
    try
    {
    while (Stopwatch.GetElapsedTime(start) < duration)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var loopStarted = Stopwatch.GetTimestamp();
        if (loopStarted >= nextEnumeration)
        {
            DisposeSessions(sessions);
            sessions = EnumerateAppleMusicSessions(enumerator);
            nextEnumeration = loopStarted + Stopwatch.Frequency;
        }

        var observations = ReadAppleMusicSessions(sessions, out var refreshRequested);
        if (observations.Count == 0)
        {
            await WriteAsync(writer, new AudioObservation(
                DateTimeOffset.UtcNow,
                Stopwatch.GetTimestamp(),
                Available: false,
                State: null,
                Peak: null,
                Pid: null,
                ProcessName: null,
                SessionHash: null), jsonOptions, cancellationToken);
        }
        else
        {
            foreach (var observation in observations)
            {
                await WriteAsync(writer, observation, jsonOptions, cancellationToken);
            }
        }

        await writer.FlushAsync(cancellationToken);
        if (refreshRequested)
        {
            nextEnumeration = Stopwatch.GetTimestamp();
        }

        await Task.Delay(TimeSpan.FromMilliseconds(10), cancellationToken);
    }
    }
    finally
    {
        DisposeSessions(sessions);
    }
}

static List<CachedSession> EnumerateAppleMusicSessions(MMDeviceEnumerator enumerator)
{
    var matches = new List<CachedSession>();
    var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
    for (var deviceIndex = 0; deviceIndex < devices.Count; deviceIndex++)
    {
        using var device = devices[deviceIndex];
        var sessions = device.AudioSessionManager.Sessions;
        for (var sessionIndex = 0; sessionIndex < sessions.Count; sessionIndex++)
        {
            var session = sessions[sessionIndex];
            uint processId;
            try
            {
                processId = session.GetProcessID;
            }
            catch (Exception exception) when (
                exception is COMException or InvalidOperationException or ObjectDisposedException)
            {
                // Session may expire between enumeration and property reads.
                session.Dispose();
                continue;
            }

            var processName = GetTargetProcessName(processId);
            if (processName is null)
            {
                session.Dispose();
                continue;
            }

            matches.Add(new CachedSession(
                session,
                processId,
                processName,
                GetSessionHash(session)));
        }
    }

    return matches;
}

static List<AudioObservation> ReadAppleMusicSessions(
    IReadOnlyList<CachedSession> sessions,
    out bool refreshRequested)
{
    refreshRequested = false;
    var observations = new List<AudioObservation>(sessions.Count);
    foreach (var cached in sessions)
    {
        AudioSessionState state;
        try
        {
            state = cached.Session.State;
        }
        catch (Exception exception) when (
            exception is COMException or InvalidOperationException or ObjectDisposedException)
        {
            refreshRequested = true;
            continue;
        }

        float? peak = null;
        try
        {
            peak = cached.Session.AudioMeterInformation.MasterPeakValue;
        }
        catch (Exception exception) when (
            exception is COMException or InvalidOperationException or NotSupportedException
                or ObjectDisposedException)
        {
            // Some sessions do not expose session-level meter information.
        }

        observations.Add(new AudioObservation(
            DateTimeOffset.UtcNow,
            Stopwatch.GetTimestamp(),
            Available: true,
            State: state.ToString(),
            Peak: peak,
            Pid: cached.ProcessId,
            ProcessName: cached.ProcessName,
            SessionHash: cached.SessionHash));
    }

    return observations;
}

static void DisposeSessions(IEnumerable<CachedSession> sessions)
{
    foreach (var cached in sessions)
    {
        cached.Session.Dispose();
    }
}

static string? GetTargetProcessName(uint processId)
{
    if (processId == 0 || processId > int.MaxValue)
    {
        return null;
    }

    try
    {
        using var process = Process.GetProcessById((int)processId);
        var processName = process.ProcessName;
        if (string.Equals(processName, "AppleMusic", StringComparison.OrdinalIgnoreCase))
        {
            return processName;
        }

        if (string.Equals(processName, "AMPLibraryAgent", StringComparison.OrdinalIgnoreCase)
            && process.MainModule?.FileName.Contains(
                "AppleInc.AppleMusicWin_",
                StringComparison.OrdinalIgnoreCase) == true)
        {
            return processName;
        }

        return null;
    }
    catch (ArgumentException)
    {
        return null;
    }
    catch (InvalidOperationException)
    {
        return null;
    }
    catch (System.ComponentModel.Win32Exception)
    {
        return null;
    }
}

static string? GetSessionHash(AudioSessionControl session)
{
    try
    {
        var identifierBytes = Encoding.UTF8.GetBytes(session.GetSessionInstanceIdentifier);
        return Convert.ToHexString(SHA256.HashData(identifierBytes))[..16].ToLowerInvariant();
    }
    catch (Exception exception) when (
        exception is COMException or InvalidOperationException or ObjectDisposedException)
    {
        return null;
    }
}

static async Task WriteAsync(
    StreamWriter writer,
    AudioObservation observation,
    JsonSerializerOptions jsonOptions,
    CancellationToken cancellationToken)
{
    var json = JsonSerializer.Serialize(observation, jsonOptions);
    await writer.WriteLineAsync(json.AsMemory(), cancellationToken);
}

internal sealed record ProbeOptions(int Seconds, string OutputPath);

internal sealed record CachedSession(
    AudioSessionControl Session,
    uint ProcessId,
    string ProcessName,
    string? SessionHash);

internal sealed record AudioObservation(
    DateTimeOffset TimestampUtc,
    long StopwatchTicks,
    bool Available,
    string? State,
    float? Peak,
    uint? Pid,
    string? ProcessName,
    string? SessionHash);
