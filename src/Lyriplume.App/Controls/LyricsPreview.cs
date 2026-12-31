using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Lyriplume.Core.Localization;
using Lyriplume.Core.Models;
using Color = System.Windows.Media.Color;

namespace Lyriplume.App.Controls;

/// <summary>
/// Two made-up lines, drawn and animated by the same control as on the desktop, so
/// that a setting shows its effect while it is being changed.
/// </summary>
public sealed class LyricsPreview : Border
{
    private static readonly TimeSpan LineLength = TimeSpan.FromSeconds(3.4);

    // Words, and for each its readings per character ("-" for none).
    private static readonly (string Word, string Reading)[][] JapaneseLines =
    [
        [("歌詞", "か し"), ("が", "-"), ("画面", "が めん"), ("に", "-"), ("浮かぶ", "う - -")],
        [("声", "こえ"), ("に", "-"), ("合わせて", "あ - - -"), ("光る", "ひか -")]
    ];

    private readonly RetainedLyricsControl _lyrics = new();
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private LyricsAppearanceSettings _appearance = new LyricsAppearanceSettings().Normalize();
    private int _shown = -1;

    public LyricsPreview()
    {
        Height = 148;
        CornerRadius = new CornerRadius(10);
        ClipToBounds = true;
        Background = new LinearGradientBrush(Color.FromRgb(44, 52, 92), Color.FromRgb(122, 74, 112), 20);
        // Large text makes the whole picture smaller instead of cutting it off.
        Child = new Viewbox
        {
            Child = _lyrics,
            StretchDirection = StretchDirection.DownOnly,
            Margin = new Thickness(12, 0, 12, 0)
        };
        _lyrics.PlaybackPositionSource = () => Position;
        _timer.Tick += (_, _) => ShowCurrentLine();
        IsVisibleChanged += (_, _) => _timer.IsEnabled = IsVisible && SystemParameters.ClientAreaAnimation;
        Unloaded += (_, _) => _timer.Stop();
        PropertyChangedEventManager.AddHandler(UiText.Current, OnLanguageChanged, nameof(UiText.Language));
    }

    /// <summary>Shows Japanese lines, which can have furigana, instead of the language
    /// of the interface.</summary>
    public bool IsJapanese { get; set; }

    // Through the lines A B A, and near the end of the second A back to the same
    // place of the first, which looks the same.
    private TimeSpan Position
    {
        get
        {
            if (!SystemParameters.ClientAreaAnimation)
            {
                return LineLength * 0.45;
            }

            var elapsed = _clock.Elapsed;
            var repeatsFrom = LineLength * 0.9;
            return elapsed < repeatsFrom
                ? elapsed
                : repeatsFrom + TimeSpan.FromTicks((elapsed - repeatsFrom).Ticks % (LineLength * 2).Ticks);
        }
    }

    public void Show(LyricsAppearanceSettings appearance)
    {
        var keepsLines = _shown >= 0
            && appearance.FuriganaEnabled == _appearance.FuriganaEnabled
            && appearance.WordByWordEnabled == _appearance.WordByWordEnabled
            && appearance.SingleLine == _appearance.SingleLine;
        _appearance = appearance;
        _lyrics.ApplyAppearance(appearance);
        if (!keepsLines)
        {
            SetLines();
        }

        FitLines();
    }

    private void FitLines()
    {
        // The control keeps room below the lines; the picture looks best without.
        (_lyrics.Width, _lyrics.Height, Child.RenderTransform) = _appearance.Vertical
            ? (_lyrics.PreferredViewportHeight, _lyrics.WidestLine + 48, new TranslateTransform(_appearance.IsMirrored ? 5 : -5, 0))
            : (560, _lyrics.PreferredViewportHeight, new TranslateTransform(0, 13));
    }

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e) => SetLines();

    private void SetLines()
    {
        var lines = IsJapanese
            ? JapaneseLines
            : new[] { "settings.preview.first", "settings.preview.second" }
                .Select(key => UiText.Get(key).Split('|').Select(word => (word, "-")).ToArray())
                .ToArray();
        _lyrics.SetLines(Enumerable.Range(0, 4).Select(index => CreateLine(lines[index % 2], LineLength * index)));
        // Lines in another language have another length.
        FitLines();
        _shown = -1;
        ShowCurrentLine();
    }

    private LyricsDisplayLine CreateLine((string Word, string Reading)[] words, TimeSpan start)
    {
        var text = string.Concat(words.Select(word => word.Word));
        var perCharacter = (LineLength - TimeSpan.FromSeconds(1.1)) / text.Length;
        var timed = new List<LyricWord>();
        var readings = new List<FuriganaSegment>();
        var place = 0;
        foreach (var (word, reading) in words)
        {
            var from = start + TimeSpan.FromSeconds(0.45) + perCharacter * place;
            timed.Add(new LyricWord(from, from + perCharacter * word.Length, place, word.Length));
            place += word.Length;
            var parts = reading.Split(' ');
            readings.AddRange(parts.Length == word.Length
                ? word.Zip(parts, (character, part) => new FuriganaSegment(character.ToString(), part == "-" ? null : part))
                : [new FuriganaSegment(word, null)]);
        }

        return new LyricsDisplayLine(
            text,
            IsJapanese ? LyricsLanguage.Japanese : InterfaceLanguage.OfMessages,
            IsJapanese && _appearance.FuriganaEnabled ? readings : null,
            _appearance.WordByWordEnabled ? timed : null);
    }

    private void ShowCurrentLine()
    {
        var position = Position;
        var index = (int)(position / LineLength);
        if (index != _shown)
        {
            _lyrics.ShowIndex(index, animate: index == _shown + 1 && _shown >= 0);
            _shown = index;
        }

        _lyrics.UpdatePlayback(position, SystemParameters.ClientAreaAnimation);
    }
}
