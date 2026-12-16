using System.Diagnostics;
using System.Text.Json;
using AppleMusicDesktopLyrics.Core.Services;

/// <summary>
/// Replays the steady SMTC publications of a diagnostics log through
/// <see cref="PublishedPositionPhaseTracker"/> and reports, per local-clock
/// segment, how far the logged clock was from the inferred playback phase.
/// Positive errors mean the logged clock (and the overlay) was early.
/// </summary>
internal static class ClockPhaseReplay
{
    public static void Run(string path, DateTimeOffset? before = null)
    {
        var tracker = new PublishedPositionPhaseTracker();
        var segments = new List<Segment>();
        Segment? segment = null;
        var frequency = Stopwatch.Frequency;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            JsonDocument document;
            try { document = JsonDocument.Parse(line); }
            catch (JsonException) { continue; } // A live writer may have an unfinished tail.
            using (document)
            {
                var root = document.RootElement;
                var time = root.GetProperty("timestampUtc").GetDateTimeOffset();
                if (before is { } limit && time > limit) break;
                var eventName = root.GetProperty("eventName").GetString();
                var data = root.GetProperty("data");
                if (eventName == "monitor.start")
                {
                    frequency = data.GetProperty("stopwatchFrequency").GetInt64();
                    continue;
                }

                if (eventName == "playback.audio-edge")
                {
                    // The local anchor moved inside the epoch; its origin changed.
                    tracker.Reset();
                    segment = null;
                    continue;
                }

                if (eventName != "playback.anchor") continue;
                var decision = data.GetProperty("decision").GetString();
                if (decision is "ignore-stale" or "ignore-discontinuity-echo"
                    or "ignore-observer-mismatch" or "ignore-stale-track-rebase")
                {
                    continue;
                }

                var epoch = data.TryGetProperty("playbackEpoch", out var epochValue)
                    && epochValue.ValueKind == JsonValueKind.Number ? epochValue.GetInt64() : -1;
                if (decision is not ("preserve-local-clock" or "ignore-repeated-position")
                    || !data.GetProperty("isPlaying").GetBoolean()
                    || segment?.Epoch != epoch)
                {
                    tracker.Reset();
                    segment = null;
                    if (decision is not ("preserve-local-clock" or "ignore-repeated-position")) continue;
                }

                if (data.GetProperty("rawPositionRepeated").GetBoolean()) continue;
                var receivedTicks = root.GetProperty("stopwatchTicks").GetInt64();
                var age = time - data.GetProperty("timelineUpdatedTime").GetDateTimeOffset();
                if (age < TimeSpan.Zero || age > TimeSpan.FromSeconds(1)) age = TimeSpan.Zero;
                var published = ToLocalTicks(receivedTicks, frequency) - ToLocalTicks(age);
                var raw = TimeSpan.FromMilliseconds(data.GetProperty("rawPositionMilliseconds").GetDouble());
                var predicted = TimeSpan.FromMilliseconds(
                    data.GetProperty("predictedPositionMilliseconds").GetDouble());
                if (segment is null)
                {
                    segment = new Segment(time, epoch);
                    segments.Add(segment);
                }

                segment.Reports++;
                tracker.Observe(published, raw);
                if (!tracker.TryGetEstimate(out var estimate)) continue;
                var localOrigin = ToLocalTicks(receivedTicks, frequency) - ToLocalTicks(predicted);
                double Error(long origin) =>
                    Math.Round((origin - localOrigin) * 1000.0 / Stopwatch.Frequency, 1);
                segment.MaximumError = Error(estimate.UpperOrigin);
                segment.MinimumError = estimate.LowerOrigin is { } lower ? Error(lower) : null;
                if (estimate.TightOrigin is { } tight)
                {
                    segment.FirstEstimateAt ??= time;
                    segment.FirstEstimatedError ??= Error(tight);
                    segment.LastEstimatedError = Error(tight);
                }
            }
        }

        Console.WriteLine(JsonSerializer.Serialize(new
        {
            qualification = "Errors are relative to the logged local clock; positive means early.",
            segments = segments.Where(segment => segment.Reports >= 3).Select(segment => new
            {
                segment.StartedAt,
                segment.Epoch,
                segment.Reports,
                segment.FirstEstimateAt,
                segment.FirstEstimatedError,
                segment.LastEstimatedError,
                segment.MinimumError,
                segment.MaximumError
            })
        }, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static long ToLocalTicks(long ticks, long frequency) =>
        frequency == Stopwatch.Frequency
            ? ticks
            : (long)Math.Round(ticks * (double)Stopwatch.Frequency / frequency);

    private static long ToLocalTicks(TimeSpan value) =>
        (long)Math.Round(value.TotalSeconds * Stopwatch.Frequency);

    private sealed class Segment(DateTimeOffset startedAt, long epoch)
    {
        public DateTimeOffset StartedAt { get; } = startedAt;
        public long Epoch { get; } = epoch;
        public int Reports { get; set; }
        public DateTimeOffset? FirstEstimateAt { get; set; }
        public double? FirstEstimatedError { get; set; }
        public double? LastEstimatedError { get; set; }
        public double? MinimumError { get; set; }
        public double MaximumError { get; set; }
    }
}
