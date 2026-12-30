using Lyriplume.Core.Models;
using Lyriplume.Core.Services;

namespace Lyriplume.App;

/// <summary>One line of the overlay: a lyric line, or an interlude.</summary>
internal sealed record LyricsDisplayEntry(
    TimeSpan Start,
    string Text,
    LyricsLanguage Language,
    IReadOnlyList<FuriganaSegment>? FuriganaSegments = null,
    IReadOnlyList<LyricWord>? Words = null,
    TimeSpan? End = null,
    string? Singer = null,
    bool IsInterlude = false)
{
    public LyricsDisplayLine ToDisplayLine() => new(Text, Language, FuriganaSegments, Words)
    {
        Interlude = this is { IsInterlude: true, End: { } end } ? (Start, end) : null
    };
}

/// <param name="Stages">What the two rows show over time, as indices of
/// <paramref name="Entries"/>.</param>
internal sealed record LyricsDisplay(
    IReadOnlyList<LyricsDisplayEntry> Entries,
    IReadOnlyList<LyricsStage> Stages,
    bool HasJapanese)
{
    public static readonly LyricsDisplay Empty = new([], [], false);
}

/// <summary>
/// Turns the lyrics of a song into what the overlay shows with the user's
/// settings: Chinese conversion, furigana, word timing and interludes.
/// </summary>
internal sealed class LyricsDisplayBuilder
{
    private readonly LyricsLanguageService _languages = new();
    private readonly JapaneseFuriganaService _furigana = new();

    /// <summary>Loads the Japanese dictionaries, which takes a moment the first
    /// time.</summary>
    public void WarmUp() => _furigana.CreateSegments("日本語の歌詞");

    public LyricsDisplay Build(
        IReadOnlyList<LyricLine> lines,
        TimeSpan trackDuration,
        LyricsAppearanceSettings appearance)
    {
        if (lines.Count == 0)
        {
            return LyricsDisplay.Empty;
        }

        var entries = new List<LyricsDisplayEntry>(lines.Count + 4);
        var languageProfile = _languages.Analyze(lines);
        var interludeLanguage = LyricsLanguageService.ResolveDisplayLanguage(
            languageProfile.OverallLanguage,
            appearance.ChineseConversionMode);
        var firstStart = lines[0].Start;
        if (firstStart > TimeSpan.Zero)
        {
            entries.Add(new LyricsDisplayEntry(
                TimeSpan.Zero,
                firstStart >= InterludeMotion.MinimumDuration ? string.Empty : "♪",
                interludeLanguage,
                End: firstStart,
                IsInterlude: firstStart >= InterludeMotion.MinimumDuration));
        }

        var sungUntil = TimeSpan.Zero;
        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            entries.Add(CreateEntry(line, languageProfile.LineLanguages[index], appearance));

            var nextStart = index + 1 < lines.Count ? lines[index + 1].Start : trackDuration;
            // Another voice can still be singing an earlier line.
            var lineEnd = line.End ?? nextStart;
            sungUntil = lineEnd > sungUntil ? lineEnd : sungUntil;
            if (nextStart - sungUntil >= InterludeMotion.MinimumDuration)
            {
                entries.Add(new LyricsDisplayEntry(
                    sungUntil,
                    string.Empty,
                    interludeLanguage,
                    End: nextStart,
                    IsInterlude: true));
            }
        }

        if (PlaybackDiagnostics.Enabled)
        {
            PlaybackDiagnostics.Write("lyrics.language", new
            {
                overallLanguage = languageProfile.OverallLanguage.ToString(),
                conversionMode = appearance.ChineseConversionMode.ToString(),
                lineLanguages = languageProfile.LineLanguages
                    .GroupBy(language => language)
                    .ToDictionary(group => group.Key.ToString(), group => group.Count())
            });
        }

        var staged = entries.Select(entry => new StagedLine(entry.Start, entry.End, entry.Singer)).ToArray();
        return new LyricsDisplay(
            entries,
            appearance.SingleLine ? LyricsStaging.BuildSingleRow(staged) : LyricsStaging.Build(staged),
            languageProfile.OverallLanguage == LyricsLanguage.Japanese
                || languageProfile.LineLanguages.Contains(LyricsLanguage.Japanese));
    }

    private LyricsDisplayEntry CreateEntry(
        LyricLine line,
        LyricsLanguage language,
        LyricsAppearanceSettings appearance)
    {
        var displayLanguage = LyricsLanguageService.ResolveDisplayLanguage(
            language,
            appearance.ChineseConversionMode);
        var text = _languages.ConvertForDisplay(
            line.Text,
            language,
            appearance.ChineseConversionMode);
        // Word ranges and readings index the source text. Display conversion that
        // changes the length (some phrase conversions) falls back to whole-line
        // highlighting for that line.
        var keepsIndices = text.Length == line.Text.Length;
        IReadOnlyList<FuriganaSegment>? furigana = null;
        if (appearance.FuriganaEnabled && displayLanguage == LyricsLanguage.Japanese)
        {
            var generated = _furigana.CreateSegments(text, keepsIndices ? line.Readings : null);
            furigana = generated.Any(segment => segment.HasReading) ? generated : null;
        }

        return new LyricsDisplayEntry(
            line.Start,
            text,
            displayLanguage,
            furigana,
            appearance.WordByWordEnabled && keepsIndices && line.Words is { Count: > 0 } words
                ? LyricWordSplitter.Split(line.Text, words)
                : null,
            line.End,
            line.Singer);
    }
}
