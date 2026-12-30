namespace Lyriplume.Core.Services;

/// <summary>A displayed line as far as the choice of rows is concerned.</summary>
/// <param name="Singer">Apple's agent id ("v1", "v2", "v1000" for everyone), or
/// null when the source does not say who sings.</param>
public sealed record StagedLine(TimeSpan Start, TimeSpan? End, string? Singer);

/// <summary>What the two rows of the overlay show from a point in time on.</summary>
/// <param name="Top">The line being sung.</param>
/// <param name="Bottom">The line in the lower row, or -1.</param>
/// <param name="BottomIsSung">True when the lower line is sung at the same time
/// as the upper one; false when it is the preview of the next line.</param>
public sealed record LyricsStage(TimeSpan Start, int Top, int Bottom, bool BottomIsSung);

/// <summary>
/// Decides which lines the two rows show. One voice at a time: the current line
/// above the next one. Where two voices sing different lines at the same time,
/// each has a row of its own until they part again, and a new line replaces only
/// its own voice's row.
/// </summary>
public static class LyricsStaging
{
    // Lines of two singers that overlap at least this much are sung together. A
    // shorter overlap is the end of one line running into the next.
    private static readonly TimeSpan TogetherOverlap = TimeSpan.FromSeconds(0.5);
    private const double TogetherShare = 0.3;

    // Apple sometimes credits both voices of a duet to one singer. There the
    // overlap has to be longer to mean more than a held last note.
    private static readonly TimeSpan SameSingerOverlap = TimeSpan.FromSeconds(1.2);
    private const double SameSingerShare = 0.4;

    // Lines starting this close together appear at once.
    private static readonly TimeSpan SameStart = TimeSpan.FromSeconds(0.3);

    // A row counts as free this long before its line ends.
    private static readonly TimeSpan RowTolerance = TimeSpan.FromSeconds(0.5);

    // A finished lower line makes room for the preview once its last word has
    // settled, unless the preview would hardly be seen.
    private static readonly TimeSpan SettleTime = WordMotion.Release;
    private static readonly TimeSpan MinimumPreview = TimeSpan.FromSeconds(0.6);

    /// <param name="lines">The displayed lines in order of their start.</param>
    public static IReadOnlyList<LyricsStage> Build(IReadOnlyList<StagedLine> lines)
    {
        var (rows, sections) = AssignRows(lines);
        var stages = new List<LyricsStage>(lines.Count);
        for (var index = 0; index < lines.Count;)
        {
            if (sections[index] < 0)
            {
                stages.Add(new LyricsStage(
                    lines[index].Start, index, Preview(lines, rows, sections, index + 1), false));
                index++;
                continue;
            }

            var end = index;
            while (end < lines.Count && sections[end] == sections[index])
            {
                end++;
            }

            AddSection(stages, lines, rows, sections, index, end);
            index = end;
        }

        return stages;
    }

    /// <summary>
    /// The same for an overlay with one row, which shows the line that began last. Of
    /// two that begin at once it shows the upper one. It never goes back to a line that
    /// is still held after a later one has ended.
    /// </summary>
    public static IReadOnlyList<LyricsStage> BuildSingleRow(IReadOnlyList<StagedLine> lines)
    {
        var single = new List<LyricsStage>(lines.Count);
        var shown = -1;
        foreach (var stage in Build(lines))
        {
            var line = stage.BottomIsSung
                && lines[stage.Bottom].Start - lines[stage.Top].Start > SameStart
                    ? stage.Bottom
                    : stage.Top;
            if (line > shown)
            {
                shown = line;
                single.Add(new LyricsStage(stage.Start, line, -1, false));
            }
        }

        return single;
    }

    /// <returns>The index of the stage shown at <paramref name="position"/>.</returns>
    public static int Find(IReadOnlyList<LyricsStage> stages, TimeSpan position)
    {
        var low = 0;
        var high = stages.Count - 1;
        var answer = 0;
        while (low <= high)
        {
            var middle = low + (high - low) / 2;
            if (stages[middle].Start <= position)
            {
                answer = middle;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return answer;
    }

    private static (int[] Rows, int[] Sections) AssignRows(IReadOnlyList<StagedLine> lines)
    {
        var rows = new int[lines.Count];
        var sections = new int[lines.Count];
        var section = -1;
        // Line in the upper and lower row of the open section.
        int[] shown = [-1, -1];
        var rowOfSinger = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var index = 0; index < lines.Count; index++)
        {
            if (shown[0] >= 0 || shown[1] >= 0)
            {
                if (Continues(lines, shown, index))
                {
                    Place(index, ChooseRow(lines, shown, rowOfSinger, index));
                    continue;
                }

                shown = [-1, -1];
                rowOfSinger.Clear();
            }

            if (FindCompanion(lines, index) is not { } companion)
            {
                sections[index] = -1;
                continue;
            }

            section++;
            // The first voice gets the upper row; of two that start at once, the
            // one Apple lists first, whichever is a few milliseconds ahead.
            var companionFirst = lines[companion].Start - lines[index].Start <= SameStart
                && companion == index + 1
                && SingerOrder(lines[companion].Singer) < SingerOrder(lines[index].Singer);
            Place(index, companionFirst ? 1 : 0);
            if (companionFirst)
            {
                index = companion;
                Place(index, 0);
            }
        }

        return (rows, sections);

        void Place(int index, int row)
        {
            rows[index] = row;
            sections[index] = section;
            shown[row] = index;
            if (lines[index].Singer is { } singer)
            {
                rowOfSinger[singer] = row;
            }
        }
    }

    private static bool Continues(IReadOnlyList<StagedLine> lines, int[] shown, int index)
    {
        var stillSung = false;
        foreach (var line in shown)
        {
            if (line < 0)
            {
                continue;
            }

            if (AreTogether(lines[line], lines[index]))
            {
                return true;
            }

            stillSung |= lines[line].End > lines[index].Start;
        }

        return stillSung && FindCompanion(lines, index) is not null;
    }

    private static int ChooseRow(
        IReadOnlyList<StagedLine> lines,
        int[] shown,
        Dictionary<string, int> rowOfSinger,
        int index)
    {
        bool IsFree(int row) => shown[row] < 0
            || lines[shown[row]].End is not { } end
            || end <= lines[index].Start + RowTolerance;

        if (lines[index].Singer is { } singer
            && rowOfSinger.TryGetValue(singer, out var own)
            && IsFree(own))
        {
            return own;
        }

        if (IsFree(0) != IsFree(1))
        {
            return IsFree(0) ? 0 : 1;
        }

        // Three lines at once: replace the one that ends first.
        return shown[1] < 0 || (shown[0] >= 0 && lines[shown[1]].End < lines[shown[0]].End) ? 1 : 0;
    }

    private static void AddSection(
        List<LyricsStage> stages,
        IReadOnlyList<StagedLine> lines,
        int[] rows,
        int[] sections,
        int first,
        int end)
    {
        int[] shown = [-1, -1];
        for (var index = first; index < end;)
        {
            var start = lines[index].Start;
            MakeRoomForPreview(start, index);
            shown[rows[index]] = index;
            index++;
            if (index < end
                && rows[index] != rows[index - 1]
                && lines[index].Start - start <= SameStart)
            {
                shown[rows[index]] = index;
                index++;
            }

            var bottomIsSung = shown[1] >= 0 && lines[shown[1]].End + SettleTime > start;
            stages.Add(new LyricsStage(
                start,
                shown[0],
                bottomIsSung ? shown[1] : Preview(lines, rows, sections, index),
                bottomIsSung));
        }

        MakeRoomForPreview(end < lines.Count ? lines[end].Start : null, end);

        void MakeRoomForPreview(TimeSpan? nextStart, int next)
        {
            if (stages.Count == 0
                || stages[^1] is not { BottomIsSung: true } stage
                || shown[1] != stage.Bottom
                || lines[stage.Bottom].End is not { } sungUntil)
            {
                return;
            }

            var free = sungUntil + SettleTime;
            if (nextStart is { } until && free + MinimumPreview <= until && free > stage.Start)
            {
                stages.Add(new LyricsStage(free, stage.Top, Preview(lines, rows, sections, next), false));
            }
        }
    }

    /// <summary>The line that comes next: of two starting at once, the one that
    /// will move into the upper row.</summary>
    private static int Preview(IReadOnlyList<StagedLine> lines, int[] rows, int[] sections, int next)
    {
        if (next >= lines.Count)
        {
            return -1;
        }

        return next + 1 < lines.Count
            && sections[next] >= 0
            && sections[next] == sections[next + 1]
            && rows[next] == 1
            && rows[next + 1] == 0
            && lines[next + 1].Start - lines[next].Start <= SameStart
                ? next + 1
                : next;
    }

    /// <summary>The first later line sung together with this one.</summary>
    private static int? FindCompanion(IReadOnlyList<StagedLine> lines, int index)
    {
        for (var other = index + 1;
            other < lines.Count && lines[other].Start < lines[index].End;
            other++)
        {
            if (AreTogether(lines[index], lines[other]))
            {
                return other;
            }
        }

        return null;
    }

    private static bool AreTogether(StagedLine earlier, StagedLine later)
    {
        if (earlier.End is not { } earlierEnd || later.End is not { } laterEnd)
        {
            return false;
        }

        var overlap = (earlierEnd < laterEnd ? earlierEnd : laterEnd) - later.Start;
        var shorter = Math.Min(
            (earlierEnd - earlier.Start).TotalSeconds,
            (laterEnd - later.Start).TotalSeconds);
        var share = shorter <= 0 ? 0 : overlap.TotalSeconds / shorter;
        if (earlier.Singer is not null
            && later.Singer is not null
            && !string.Equals(earlier.Singer, later.Singer, StringComparison.Ordinal))
        {
            return overlap >= TogetherOverlap && share >= TogetherShare;
        }

        // Without singers, lines with the same start are a lyric and its
        // translation rather than two voices.
        return (earlier.Singer is not null || earlier.Start < later.Start)
            && overlap >= SameSingerOverlap
            && share >= SameSingerShare;
    }

    private static int SingerOrder(string? singer) =>
        singer is { Length: > 1 } && int.TryParse(singer.AsSpan(1), out var number)
            ? number
            : int.MaxValue;
}
