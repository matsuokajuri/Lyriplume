namespace AppleMusicDesktopLyrics.Core.Services;

/// <summary>
/// Tells the playing track's duration apart from the previous track's. When the
/// track changes, Apple Music announces the new title first and goes on reporting
/// the old timeline for a moment: in 70 of 86 recorded track changes the duration
/// read together with the new title was the previous track's.
/// </summary>
internal sealed class TrackDurationTracker
{
    // An unchanged duration is accepted after this many new publications over at
    // least this time: two songs in a row can be equally long.
    private const int SameDurationPublications = 3;
    private static readonly TimeSpan SameDurationTime = TimeSpan.FromSeconds(1.5);

    private readonly object _gate = new();
    private TimeSpan _reported;
    private DateTimeOffset _publishedAt;
    private DateTimeOffset _changedAt;
    private int _publications;

    /// <summary>The duration of the current track, or zero while only the
    /// previous track's is known.</summary>
    public TimeSpan Confirmed { get; private set; }

    /// <param name="isFirst">No track was playing before, so the reported
    /// duration cannot be left over from one.</param>
    public void ChangeTrack(
        TimeSpan reported,
        DateTimeOffset publishedAt,
        DateTimeOffset now,
        bool isFirst)
    {
        lock (_gate)
        {
            Confirmed = isFirst || (reported > TimeSpan.Zero && reported != _reported)
                ? reported
                : TimeSpan.Zero;
            _reported = reported;
            _publishedAt = publishedAt;
            _changedAt = now;
            _publications = 0;
        }
    }

    /// <returns>True when this publication settles the track's duration or
    /// corrects it.</returns>
    public bool Observe(TimeSpan reported, DateTimeOffset publishedAt, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (reported <= TimeSpan.Zero)
            {
                return false;
            }

            if (publishedAt > _publishedAt)
            {
                _publishedAt = publishedAt;
                _publications++;
            }

            var isNew = reported != _reported;
            _reported = reported;
            if (reported == Confirmed
                || (!isNew
                    && (_publications < SameDurationPublications || now - _changedAt < SameDurationTime)))
            {
                return false;
            }

            Confirmed = reported;
            return true;
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            Confirmed = TimeSpan.Zero;
            _reported = TimeSpan.Zero;
            _publishedAt = default;
            _publications = 0;
        }
    }
}
