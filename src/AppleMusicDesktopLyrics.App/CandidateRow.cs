using System.ComponentModel;
using System.Windows;
using AppleMusicDesktopLyrics.Core.Models;

namespace AppleMusicDesktopLyrics.App;

/// <summary>A version of the lyrics, as listed for choosing.</summary>
public sealed record CandidateRow(LyricsCandidate Candidate, bool IsInUse, bool IsBest)
{
    public string Source => Candidate.ProviderDisplayName;
    public string Timing => Candidate.TimingDisplayName;
    public string Song => $"{Candidate.TrackName} — {Candidate.ArtistName}";
    public string Release => string.Join(" · ", new[] { Candidate.AlbumName, Candidate.DurationText }
        .Where(part => part.Length > 0));
    public Visibility BestVisibility => IsBest ? Visibility.Visible : Visibility.Collapsed;
    public Visibility InUseVisibility => IsInUse ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>For screen readers.</summary>
    public string Description => Release.Length == 0
        ? $"{Source}, {Timing}, {Song}"
        : $"{Source}, {Timing}, {Song}, {Release}";
}

/// <summary>A line of the lyrics being looked at.</summary>
public sealed class PreviewLine(string text, TimeSpan start) : INotifyPropertyChanged
{
    private bool _isCurrent;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Text { get; } = text;
    public TimeSpan Start { get; } = start;

    /// <summary>Being sung now.</summary>
    public bool IsCurrent
    {
        get => _isCurrent;
        set
        {
            if (_isCurrent != value)
            {
                _isCurrent = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsCurrent)));
            }
        }
    }
}
