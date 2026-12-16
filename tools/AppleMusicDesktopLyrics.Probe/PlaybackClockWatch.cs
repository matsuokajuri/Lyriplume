using AppleMusicDesktopLyrics.Core.Services;

/// <summary>
/// Runs the production playback clock without UI for a fixed time and writes
/// its diagnostics (including <c>playback.phase</c>) to a JSONL log.
/// </summary>
internal static class PlaybackClockWatch
{
    public static async Task RunAsync(TimeSpan duration, string logPath)
    {
        Environment.SetEnvironmentVariable("AMDL_DIAGNOSTICS_PATH", logPath);
        var path = PlaybackDiagnostics.StartFromEnvironment();
        try
        {
            using var source = new AppleMusicPlaybackSource();
            await source.InitializeAsync();
            var track = await source.GetCurrentTrackAsync();
            Console.WriteLine($"log: {path}");
            Console.WriteLine(track is null
                ? "Apple Music session: none"
                : $"track: {track.Title} — {track.Artist}; playing: {source.IsPlaying}");
            var deadline = DateTime.UtcNow + duration;
            while (DateTime.UtcNow < deadline)
            {
                await Task.Delay(TimeSpan.FromSeconds(1));
                PlaybackDiagnostics.Write("watch.sample", new
                {
                    isPlaying = source.IsPlaying,
                    positionMilliseconds = source.GetCurrentPosition().TotalMilliseconds
                });
            }
        }
        finally
        {
            PlaybackDiagnostics.Stop();
        }
    }
}
