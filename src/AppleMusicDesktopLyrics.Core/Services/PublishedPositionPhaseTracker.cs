using System.Diagnostics;

namespace AppleMusicDesktopLyrics.Core.Services;

/// <summary>
/// Infers the playback phase hidden behind Apple Music's whole-second SMTC
/// position publications. All timestamps are <see cref="Stopwatch"/> ticks.
/// </summary>
/// <remarks>
/// Recorded sessions show that Apple Music for Windows publishes steady progress
/// from a timer whose period is about 1.029 s, and that each steady publication
/// reports the whole second reached about one second earlier. For a report
/// <c>r</c> published at time <c>t</c>:
/// <c>truth(t) = r + PublicationLag + phase</c>, with <c>phase</c> in [0, 1) s.
/// Because the timer period exceeds one second, <c>phase</c> rises by the excess
/// (~29 ms) on every tick and wraps every ~35 ticks, which skips one integer.
///
/// Each steady report therefore bounds the playback origin, the instant at which
/// the track position would have been zero:
/// <c>origin &lt;= t - r - PublicationLag</c> (late delivery only loosens it), and
/// <c>origin &gt; t - r - PublicationLag - 1 s</c>. The report that follows a skipped
/// integer has <c>phase</c> close to zero, which pins the origin to within one
/// timer excess. <see cref="PublicationLag"/> was calibrated against Apple Music's
/// own lyric view in 18 recorded playback segments (990 ± 29 ms).
///
/// Reports published right after a status change, track change or seek do not
/// follow this pattern. Only reports that are both preceded and followed by an
/// ordinary timer tick are used.
/// </remarks>
public sealed class PublishedPositionPhaseTracker
{
    public static readonly TimeSpan PublicationLag = TimeSpan.FromSeconds(1);

    private const int MaximumSamples = 80;
    private const int MaximumSlopeSamples = 32;
    private const int MaximumTightTicksSinceSkip = 3;
    private static readonly TimeSpan MinimumTickInterval = TimeSpan.FromMilliseconds(800);
    private static readonly TimeSpan MaximumTickInterval = TimeSpan.FromMilliseconds(1300);
    private static readonly TimeSpan MaximumSkipInterval = TimeSpan.FromMilliseconds(1150);
    private static readonly TimeSpan DefaultTickExcess = TimeSpan.FromMilliseconds(29);
    private static readonly TimeSpan MaximumTickExcess = TimeSpan.FromMilliseconds(80);
    private static readonly TimeSpan StallThreshold = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan ConsistencyTolerance = TimeSpan.FromMilliseconds(60);

    private readonly List<Sample> _samples = [];
    private readonly List<long> _tickExcesses = [];
    private Report? _previous;

    public int SampleCount => _samples.Count;

    public void Reset()
    {
        _samples.Clear();
        _tickExcesses.Clear();
        _previous = null;
    }

    /// <summary>Observes one fresh SMTC publication made while playing.</summary>
    public void Observe(long publicationTimestamp, TimeSpan rawPosition)
    {
        if (rawPosition < TimeSpan.Zero
            || rawPosition.Ticks % TimeSpan.TicksPerSecond != 0)
        {
            // The model only describes whole-second publications.
            Reset();
            return;
        }

        var current = new Report(publicationTimestamp, rawPosition, false, null);
        if (_previous is { } previous)
        {
            if (rawPosition == previous.RawPosition)
            {
                // Apple Music republishes an unchanged integer between ticks.
                return;
            }

            if (publicationTimestamp <= previous.Timestamp)
            {
                return;
            }

            var interval = Stopwatch.GetElapsedTime(previous.Timestamp, publicationTimestamp);
            var advance = rawPosition - previous.RawPosition;
            var isNormalTick = interval >= MinimumTickInterval
                && interval <= MaximumTickInterval
                && (advance == TimeSpan.FromSeconds(1) || advance == TimeSpan.FromSeconds(2));
            if (isNormalTick)
            {
                var isSkip = advance == TimeSpan.FromSeconds(2)
                    && interval <= MaximumSkipInterval;
                int? ticksSinceSkip = isSkip
                    ? 0
                    : previous.TicksSinceSkip is { } count ? count + 1 : null;
                current = current with
                {
                    FollowsNormalTick = true,
                    TicksSinceSkip = ticksSinceSkip
                };
                if (advance == TimeSpan.FromSeconds(1))
                {
                    RecordTickExcess(ToStopwatchTicks(interval - advance));
                }

                if (previous.FollowsNormalTick)
                {
                    AddSample(previous);
                }
            }
            else if (interval - advance > StallThreshold)
            {
                // Progress fell behind wall time (a stall or buffering). Earlier
                // bounds no longer describe the current origin.
                _samples.Clear();
            }
        }

        _previous = current;
    }

    public bool TryGetEstimate(out PublishedPhaseEstimate estimate)
    {
        if (_samples.Count == 0)
        {
            estimate = default;
            return false;
        }

        var upper = long.MaxValue;
        foreach (var sample in _samples)
        {
            upper = Math.Min(upper, sample.OriginUpperBound);
        }

        var lower = GetLowerBound();
        var tickExcess = GetTickExcess();
        long? tight = null;
        foreach (var sample in _samples)
        {
            if (sample.TicksSinceSkip is not { } count || count > MaximumTightTicksSinceSkip)
            {
                continue;
            }

            var origin = sample.OriginUpperBound - count * tickExcess;
            tight = tight is { } value ? Math.Min(value, origin) : origin;
        }

        if (tight is { } tightOrigin)
        {
            tightOrigin = Math.Min(tightOrigin, upper);
            if (lower is { } lowerOrigin)
            {
                tightOrigin = Math.Max(tightOrigin, lowerOrigin);
            }

            tight = tightOrigin;
        }

        estimate = new PublishedPhaseEstimate(upper, lower, tight, _samples.Count, tickExcess);
        return true;
    }

    private void AddSample(Report report)
    {
        var bound = report.Timestamp - ToStopwatchTicks(report.RawPosition + PublicationLag);
        _samples.Add(new Sample(bound, report.TicksSinceSkip));
        if (_samples.Count > MaximumSamples)
        {
            _samples.RemoveAt(0);
        }

        if (_samples.Count >= 3)
        {
            var latestLower = MinimumOfLastThree(_samples.Count - 1)
                - ToStopwatchTicks(TimeSpan.FromSeconds(1));
            var upper = _samples.Min(sample => sample.OriginUpperBound);
            if (latestLower > upper + ToStopwatchTicks(ConsistencyTolerance))
            {
                // The origin moved later than every older bound allows. Keep only
                // the recent evidence instead of reconciling contradictory bounds.
                _samples.RemoveRange(0, _samples.Count - 3);
            }
        }
    }

    private long? GetLowerBound()
    {
        if (_samples.Count < 3)
        {
            return null;
        }

        // One late delivery can raise a single bound. Requiring three consecutive
        // samples keeps that from moving the origin later than it is.
        var lower = long.MinValue;
        for (var index = 2; index < _samples.Count; index++)
        {
            lower = Math.Max(lower, MinimumOfLastThree(index));
        }

        return lower - ToStopwatchTicks(TimeSpan.FromSeconds(1));
    }

    private long MinimumOfLastThree(int index) =>
        Math.Min(_samples[index].OriginUpperBound,
            Math.Min(_samples[index - 1].OriginUpperBound, _samples[index - 2].OriginUpperBound));

    private void RecordTickExcess(long excess)
    {
        _tickExcesses.Add(excess);
        if (_tickExcesses.Count > MaximumSlopeSamples)
        {
            _tickExcesses.RemoveAt(0);
        }
    }

    private long GetTickExcess()
    {
        if (_tickExcesses.Count < 5)
        {
            return ToStopwatchTicks(DefaultTickExcess);
        }

        var ordered = _tickExcesses.Order().ToArray();
        var median = ordered[ordered.Length / 2];
        return Math.Clamp(median, 0, ToStopwatchTicks(MaximumTickExcess));
    }

    private static long ToStopwatchTicks(TimeSpan value) =>
        (long)Math.Round(value.TotalSeconds * Stopwatch.Frequency);

    private readonly record struct Report(
        long Timestamp,
        TimeSpan RawPosition,
        bool FollowsNormalTick,
        int? TicksSinceSkip);

    private readonly record struct Sample(long OriginUpperBound, int? TicksSinceSkip);
}

/// <summary>
/// Bounds on the playback origin (the Stopwatch timestamp at which the track
/// position would be zero). <see cref="TightOrigin"/> is available once a skipped
/// integer has been observed.
/// </summary>
public readonly record struct PublishedPhaseEstimate(
    long UpperOrigin,
    long? LowerOrigin,
    long? TightOrigin,
    int SampleCount,
    long TickExcess);
