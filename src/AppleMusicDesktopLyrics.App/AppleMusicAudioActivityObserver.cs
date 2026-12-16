using System.Diagnostics;
using System.Runtime.InteropServices;
using AppleMusicDesktopLyrics.Core.Services;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace AppleMusicDesktopLyrics.App;

/// <summary>
/// Polls public Core Audio session state and session-level peak meters without
/// opening or copying the audio stream.
/// </summary>
internal sealed class AppleMusicAudioActivityObserver : IPlaybackActivityObserver, IDisposable
{
    private const float AudiblePeakThreshold = 0.001f;
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(20);
    // Sessions are re-enumerated periodically to pick up new ones; a failed
    // read re-enumerates at once. Meter polling above stays at 20 ms because
    // start/resume edge timing depends on it.
    private static readonly TimeSpan EnumerationInterval = TimeSpan.FromSeconds(3);
    private const int MaximumCachedProcesses = 256;
    private static readonly TimeSpan ErrorBackoff = TimeSpan.FromMilliseconds(250);

    private readonly CancellationTokenSource _cancellation = new();
    private readonly object _snapshotGate = new();
    // Worker-thread only. Reading another process's main module is expensive,
    // so whether a PID belongs to Apple Music is remembered per process start.
    private readonly Dictionary<uint, ProcessIdentity> _processIdentities = [];
    private PlaybackActivitySnapshot _snapshot;
    private bool _disposed;

    public AppleMusicAudioActivityObserver()
    {
        _ = Task.Run(() => RunWorkerAsync(_cancellation.Token));
    }

    public PlaybackActivitySnapshot GetSnapshot()
    {
        lock (_snapshotGate)
        {
            return _snapshot;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, true))
        {
            return;
        }

        // The polling worker owns and releases its COM objects in finally. Do not
        // block the UI thread waiting for COM or an outstanding meter read.
        _cancellation.Cancel();
    }

    private async Task RunWorkerAsync(CancellationToken cancellationToken)
    {
        var wasAudible = false;
        var wasActive = false;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var cachedSessions = new List<CachedSession>();
                try
                {
                    using var enumerator = new MMDeviceEnumerator();
                    cachedSessions = EnumerateTargetSessions(enumerator);
                    var nextEnumeration = Stopwatch.GetTimestamp()
                        + ToStopwatchTicks(EnumerationInterval);

                    while (!cancellationToken.IsCancellationRequested)
                    {
                        if (Stopwatch.GetTimestamp() >= nextEnumeration)
                        {
                            var refreshedSessions = EnumerateTargetSessions(enumerator);
                            var previousSessions = cachedSessions;
                            cachedSessions = refreshedSessions;
                            nextEnumeration = Stopwatch.GetTimestamp()
                                + ToStopwatchTicks(EnumerationInterval);
                            DisposeSessions(previousSessions);
                        }

                        if (cachedSessions.Count == 0)
                        {
                            PublishUnavailable();
                            wasAudible = false;
                            wasActive = false;
                        }
                        else if (!TryReadAggregateActivity(cachedSessions, out var isAudible, out var isActive))
                        {
                            // A session can expire between reads. Refresh after a
                            // bounded delay instead of spinning on a stale COM object.
                            PublishUnavailable();
                            wasAudible = false;
                            wasActive = false;
                            break;
                        }
                        else
                        {
                            PublishAvailable(isAudible, isActive, ref wasAudible, ref wasActive);
                        }

                        await Task.Delay(PollInterval, cancellationToken).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception) when (!cancellationToken.IsCancellationRequested)
                {
                    // Endpoint and session COM objects can disappear during device
                    // changes. Treat that sample as unavailable and retry slowly.
                    PublishUnavailable();
                    wasAudible = false;
                    wasActive = false;
                }
                finally
                {
                    DisposeSessions(cachedSessions);
                }

                if (!cancellationToken.IsCancellationRequested)
                {
                    try
                    {
                        await Task.Delay(ErrorBackoff, cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        break;
                    }
                }
            }
        }
        finally
        {
            _cancellation.Dispose();
        }
    }

    private List<CachedSession> EnumerateTargetSessions(MMDeviceEnumerator enumerator)
    {
        var matches = new List<CachedSession>();
        try
        {
            var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
            for (var deviceIndex = 0; deviceIndex < devices.Count; deviceIndex++)
            {
                using var device = devices[deviceIndex];
                var sessions = device.AudioSessionManager.Sessions;
                for (var sessionIndex = 0; sessionIndex < sessions.Count; sessionIndex++)
                {
                    var session = sessions[sessionIndex];
                    var retained = false;
                    try
                    {
                        var processId = session.GetProcessID;
                        if (GetTargetProcessName(processId) is { } processName)
                        {
                            matches.Add(new CachedSession(session, processId, processName));
                            retained = true;
                        }
                    }
                    catch (Exception exception) when (
                        exception is COMException or InvalidOperationException or ObjectDisposedException)
                    {
                        // Session may expire during enumeration.
                    }
                    finally
                    {
                        if (!retained)
                        {
                            session.Dispose();
                        }
                    }
                }
            }

            return matches;
        }
        catch
        {
            DisposeSessions(matches);
            throw;
        }
    }

    private static bool TryReadAggregateActivity(
        IReadOnlyList<CachedSession> sessions,
        out bool isAudible,
        out bool isActive)
    {
        isAudible = false;
        isActive = false;
        foreach (var cached in sessions)
        {
            try
            {
                isActive |= cached.Session.State == AudioSessionState.AudioSessionStateActive;
                var peak = cached.Session.AudioMeterInformation.MasterPeakValue;
                isAudible |= peak > AudiblePeakThreshold;
            }
            catch (Exception exception) when (
                exception is COMException or InvalidOperationException or NotSupportedException
                    or ObjectDisposedException)
            {
                return false;
            }
        }

        return true;
    }

    private void PublishAvailable(
        bool isAudible,
        bool isActive,
        ref bool wasAudible,
        ref bool wasActive)
    {
        var now = Stopwatch.GetTimestamp();
        PlaybackActivitySnapshot snapshot;
        bool transitioned;
        lock (_snapshotGate)
        {
            var previous = _snapshot;
            var lastAudible = isAudible ? now : _snapshot.LastAudibleTimestamp;
            var lastAudibleStarted = isAudible && !wasAudible
                ? now
                : _snapshot.LastAudibleStartedTimestamp;
            var lastActiveStarted = isActive && !wasActive
                ? now
                : _snapshot.LastActiveStartedTimestamp;
            snapshot = new PlaybackActivitySnapshot(
                IsAvailable: true,
                IsAudible: isAudible,
                LastAudibleTimestamp: lastAudible,
                LastAudibleStartedTimestamp: lastAudibleStarted,
                IsActive: isActive,
                LastActiveStartedTimestamp: lastActiveStarted);
            _snapshot = snapshot;
            transitioned = !previous.IsAvailable
                || previous.IsAudible != isAudible
                || previous.IsActive != isActive;
        }

        wasAudible = isAudible;
        wasActive = isActive;
        if (transitioned)
        {
            PlaybackDiagnostics.Write("playback.audio-activity", new
            {
                available = snapshot.IsAvailable,
                audible = snapshot.IsAudible,
                active = snapshot.IsActive,
                stopwatchTicks = now,
                onsetStopwatchTicks = snapshot.LastAudibleStartedTimestamp,
                lastAudibleStopwatchTicks = snapshot.LastAudibleTimestamp,
                activeStartedStopwatchTicks = snapshot.LastActiveStartedTimestamp
            });
        }
    }

    private void PublishUnavailable()
    {
        PlaybackActivitySnapshot previous;
        PlaybackActivitySnapshot snapshot;
        lock (_snapshotGate)
        {
            previous = _snapshot;
            snapshot = previous with
            {
                IsAvailable = false,
                IsAudible = false,
                IsActive = false
            };
            _snapshot = snapshot;
        }

        if (previous.IsAvailable || previous.IsAudible)
        {
            PlaybackDiagnostics.Write("playback.audio-activity", new
            {
                available = snapshot.IsAvailable,
                audible = snapshot.IsAudible,
                active = snapshot.IsActive,
                stopwatchTicks = Stopwatch.GetTimestamp(),
                onsetStopwatchTicks = snapshot.LastAudibleStartedTimestamp,
                lastAudibleStopwatchTicks = snapshot.LastAudibleTimestamp,
                activeStartedStopwatchTicks = snapshot.LastActiveStartedTimestamp
            });
        }
    }

    private static void DisposeSessions(IEnumerable<CachedSession> sessions)
    {
        foreach (var cached in sessions)
        {
            try
            {
                cached.Session.Dispose();
            }
            catch (Exception)
            {
                // Continue releasing the rest of this short-lived session cache.
            }
        }
    }

    private string? GetTargetProcessName(uint processId)
    {
        if (processId == 0 || processId > int.MaxValue)
        {
            return null;
        }

        try
        {
            using var process = Process.GetProcessById((int)processId);
            var startTime = process.StartTime;
            if (_processIdentities.TryGetValue(processId, out var known)
                && known.StartTime == startTime)
            {
                return known.TargetName;
            }

            var targetName = ResolveTargetProcessName(process);
            if (_processIdentities.Count >= MaximumCachedProcesses)
            {
                _processIdentities.Clear();
            }

            _processIdentities[processId] = new ProcessIdentity(startTime, targetName);
            return targetName;
        }
        catch (Exception exception) when (
            exception is ArgumentException or InvalidOperationException
                or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static string? ResolveTargetProcessName(Process process)
    {
        try
        {
            var processName = process.ProcessName;
            if (string.Equals(processName, "AppleMusic", StringComparison.OrdinalIgnoreCase))
            {
                return processName;
            }

            return string.Equals(processName, "AMPLibraryAgent", StringComparison.OrdinalIgnoreCase)
                && process.MainModule?.FileName.Contains(
                    "AppleInc.AppleMusicWin_",
                    StringComparison.OrdinalIgnoreCase) == true
                        ? processName
                        : null;
        }
        catch (Exception exception) when (
            exception is ArgumentException or InvalidOperationException
                or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static long ToStopwatchTicks(TimeSpan duration) =>
        checked((long)Math.Round(duration.TotalSeconds * Stopwatch.Frequency));

    private sealed record ProcessIdentity(DateTime StartTime, string? TargetName);

    private sealed record CachedSession(
        AudioSessionControl Session,
        uint ProcessId,
        string ProcessName);
}
