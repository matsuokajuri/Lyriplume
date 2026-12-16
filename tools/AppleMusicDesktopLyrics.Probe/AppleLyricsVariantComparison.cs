using System.Reflection;
using System.Text.Json;
using System.Xml.Linq;
using AppleMusicDesktopLyrics.Core.Services;

internal static class AppleLyricsVariantComparison
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private const BindingFlags PrivateStatic = BindingFlags.Static | BindingFlags.NonPublic;

    private static readonly string[] SongIds = ["1662493126", "756564663"];
    private static readonly MethodInfo ParseTtmlTimeMethod =
        typeof(LrcParser).GetMethod("TryParseTtmlTime", PrivateStatic)
        ?? throw new InvalidOperationException("LrcParser TTML time parser not found.");

    public static async Task RunAsync(CancellationToken cancellationToken = default)
    {
        using var provider = new AppleMusicCatalogLyricsProvider();
        var tokenStoreField = typeof(AppleMusicCatalogLyricsProvider)
            .GetField("_tokenStore", PrivateInstance)
            ?? throw new InvalidOperationException("Apple Music token store field not found.");
        var tokenStore = tokenStoreField.GetValue(provider)
            ?? throw new InvalidOperationException("Apple Music token store is unavailable.");
        var mediaUserToken = tokenStore.GetType()
            .GetMethod("Load", BindingFlags.Instance | BindingFlags.Public)
            ?.Invoke(tokenStore, null) as string;
        if (string.IsNullOrWhiteSpace(mediaUserToken))
        {
            throw new InvalidOperationException(
                "Apple Music media-user-token is unavailable; no request was made.");
        }

        var developerToken = (string)(await InvokePrivateTaskAsync(
            provider,
            "GetDeveloperTokenAsync",
            cancellationToken) ?? throw new InvalidOperationException(
                "Apple Music developer token could not be acquired."));
        var storefront = await InvokePrivateTaskAsync(
            provider,
            "GetStorefrontAsync",
            developerToken,
            mediaUserToken,
            cancellationToken)
            ?? throw new InvalidOperationException("Apple Music storefront is unavailable.");

        var storefrontType = storefront.GetType();
        var storefrontId = storefrontType.GetProperty("Id")?.GetValue(storefront) as string
            ?? throw new InvalidOperationException("Apple Music storefront ID is missing.");
        var language = storefrontType.GetProperty("Language")?.GetValue(storefront) as string
            ?? "en-US";
        var apiOrigin = typeof(AppleMusicCatalogLyricsProvider)
            .GetField("ApiOrigin", PrivateStatic)?.GetValue(null) as string
            ?? throw new InvalidOperationException("Apple Music API origin is unavailable.");

        var reports = new List<object>(SongIds.Length);
        foreach (var songId in SongIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var include = Uri.EscapeDataString("include[songs]");
            var includeValue = Uri.EscapeDataString("albums,lyrics,syllable-lyrics");
            var url = apiOrigin + "/v1/catalog/" + Uri.EscapeDataString(storefrontId)
                + "/songs/" + Uri.EscapeDataString(songId)
                + "?" + include + "=" + includeValue
                + "&l=" + Uri.EscapeDataString(language);
            using var document = (JsonDocument)(await InvokePrivateTaskAsync(
                provider,
                "SendJsonAsync",
                url,
                developerToken,
                mediaUserToken,
                cancellationToken)
                ?? throw new InvalidOperationException("Apple Music returned no response."));

            if (!document.RootElement.TryGetProperty("data", out var data)
                || data.ValueKind != JsonValueKind.Array
                || data.GetArrayLength() == 0
                || !data[0].TryGetProperty("relationships", out var relationships))
            {
                reports.Add(new
                {
                    songId,
                    lyrics = VariantSummary.Unavailable,
                    syllableLyrics = VariantSummary.Unavailable,
                    matchedLineCount = 0,
                    pBeginDeltaMs = (object?)null,
                    firstSpanBeginDeltaMs = (object?)null,
                    examples = Array.Empty<object>()
                });
                continue;
            }

            var lyrics = AnalyzeVariant(GetRelationshipTtml(relationships, "lyrics"));
            var syllables = AnalyzeVariant(GetRelationshipTtml(relationships, "syllable-lyrics"));
            var matches = MatchLines(lyrics.Lines, syllables.Lines);
            var pDeltas = matches
                .Select(match => (match.Syllable.Begin - match.Lyrics.Begin).TotalMilliseconds)
                .ToArray();
            var spanDeltas = matches
                .Where(match => match.Lyrics.FirstSpanBegin is not null
                    && match.Syllable.FirstSpanBegin is not null)
                .Select(match => (
                    match.Syllable.FirstSpanBegin!.Value
                    - match.Lyrics.FirstSpanBegin!.Value).TotalMilliseconds)
                .ToArray();
            var examples = matches
                .OrderByDescending(match => Math.Abs(
                    (match.Syllable.Begin - match.Lyrics.Begin).TotalMilliseconds))
                .Take(12)
                .Select(match => new
                {
                    lyricsLine = match.Lyrics.LineNumber,
                    syllableLine = match.Syllable.LineNumber,
                    lyricsBeginMs = RoundMilliseconds(match.Lyrics.Begin),
                    lyricsFirstSpanBeginMs = RoundMilliseconds(match.Lyrics.FirstSpanBegin),
                    syllableBeginMs = RoundMilliseconds(match.Syllable.Begin),
                    syllableFirstSpanBeginMs = RoundMilliseconds(match.Syllable.FirstSpanBegin),
                    pBeginDeltaMs = RoundMilliseconds(
                        match.Syllable.Begin - match.Lyrics.Begin),
                    firstSpanBeginDeltaMs = match.Lyrics.FirstSpanBegin is { } leftSpan
                        && match.Syllable.FirstSpanBegin is { } rightSpan
                            ? RoundMilliseconds(rightSpan - leftSpan)
                            : (double?)null
                })
                .ToArray();

            reports.Add(new
            {
                songId,
                lyrics = new VariantSummary(lyrics.TimingMode, lyrics.Lines.Count),
                syllableLyrics = new VariantSummary(syllables.TimingMode, syllables.Lines.Count),
                matchedLineCount = matches.Count,
                pBeginDeltaMs = GetStatistics(pDeltas),
                firstSpanBeginDeltaMs = GetStatistics(spanDeltas),
                examples
            });
        }

        Console.WriteLine(JsonSerializer.Serialize(new
        {
            status = "APPLE_LYRICS_VARIANTS_COMPARED",
            reports
        }, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static async Task<object?> InvokePrivateTaskAsync(
        object target,
        string methodName,
        params object?[] arguments)
    {
        var method = target.GetType().GetMethod(methodName, PrivateInstance)
            ?? throw new InvalidOperationException($"Required Apple Music method not found: {methodName}.");
        var task = method.Invoke(target, arguments) as Task
            ?? throw new InvalidOperationException($"Apple Music method {methodName} did not return a task.");
        await task.ConfigureAwait(false);
        return task.GetType().GetProperty("Result")?.GetValue(task);
    }

    private static string? GetRelationshipTtml(JsonElement relationships, string name)
    {
        if (!relationships.TryGetProperty(name, out var relationship)
            || !relationship.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Array
            || data.GetArrayLength() == 0
            || !data[0].TryGetProperty("attributes", out var attributes)
            || !attributes.TryGetProperty("ttml", out var ttml)
            || ttml.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return ttml.GetString();
    }

    private static VariantData AnalyzeVariant(string? ttml)
    {
        if (string.IsNullOrWhiteSpace(ttml))
        {
            return new VariantData("unavailable", []);
        }

        XDocument document;
        try
        {
            document = XDocument.Parse(ttml, LoadOptions.PreserveWhitespace);
        }
        catch (System.Xml.XmlException)
        {
            return new VariantData("unparseable", []);
        }

        var declaredMode = document.Root?.DescendantsAndSelf()
            .SelectMany(element => element.Attributes())
            .FirstOrDefault(attribute => attribute.Name.LocalName == "timing")?.Value;
        var lines = new List<LineTiming>();
        var lineNumber = 0;
        foreach (var paragraph in document.Descendants()
            .Where(element => element.Name.LocalName == "p"))
        {
            lineNumber++;
            var text = NormalizeLineText(string.Concat(
                paragraph.DescendantNodes().OfType<XText>().Select(node => node.Value)));
            var beginText = paragraph.Attributes()
                .FirstOrDefault(attribute => attribute.Name.LocalName == "begin")?.Value;
            if (text.Length == 0 || !TryParseTtmlTime(beginText, out var begin))
            {
                continue;
            }

            var firstSpanBeginText = paragraph.Descendants()
                .Where(element => element.Name.LocalName == "span")
                .Select(element => element.Attributes()
                    .FirstOrDefault(attribute => attribute.Name.LocalName == "begin")?.Value)
                .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
            TimeSpan? firstSpanBegin = TryParseTtmlTime(firstSpanBeginText, out var spanBegin)
                ? spanBegin
                : null;
            lines.Add(new LineTiming(lineNumber, text, begin, firstSpanBegin));
        }

        var hasSyllableTiming = document.Descendants()
            .Where(element => element.Name.LocalName == "span")
            .Any(element => element.Attributes().Any(attribute =>
                attribute.Name.LocalName == "begin"
                && !string.IsNullOrWhiteSpace(attribute.Value)));
        var timingMode = !string.IsNullOrWhiteSpace(declaredMode)
            ? declaredMode
            : hasSyllableTiming ? "syllable (inferred)" : "line (inferred)";
        return new VariantData(timingMode, lines);
    }

    private static bool TryParseTtmlTime(string? value, out TimeSpan time)
    {
        object?[] arguments = [value, TimeSpan.Zero];
        var parsed = ParseTtmlTimeMethod.Invoke(null, arguments) is true;
        time = parsed && arguments[1] is TimeSpan result ? result : TimeSpan.Zero;
        return parsed;
    }

    private static string NormalizeLineText(string text) =>
        string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static List<LineMatch> MatchLines(
        IReadOnlyList<LineTiming> lyrics,
        IReadOnlyList<LineTiming> syllables)
    {
        var queues = syllables
            .GroupBy(line => line.Text, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => new Queue<LineTiming>(group),
                StringComparer.Ordinal);
        var matches = new List<LineMatch>();
        foreach (var line in lyrics)
        {
            if (queues.TryGetValue(line.Text, out var queue) && queue.TryDequeue(out var match))
            {
                matches.Add(new LineMatch(line, match));
            }
        }

        return matches;
    }

    private static object? GetStatistics(IReadOnlyCollection<double> values)
    {
        if (values.Count == 0)
        {
            return null;
        }

        var sorted = values.Order().ToArray();
        var median = sorted.Length % 2 == 1
            ? sorted[sorted.Length / 2]
            : (sorted[sorted.Length / 2 - 1] + sorted[sorted.Length / 2]) / 2;
        return new
        {
            count = sorted.Length,
            min = Math.Round(sorted[0], 3),
            median = Math.Round(median, 3),
            mean = Math.Round(sorted.Average(), 3),
            max = Math.Round(sorted[^1], 3)
        };
    }

    private static double? RoundMilliseconds(TimeSpan? time) => time is { } value
        ? Math.Round(value.TotalMilliseconds, 3)
        : null;

    private sealed record VariantSummary(string TimingMode, int LineCount)
    {
        public static VariantSummary Unavailable { get; } = new("unavailable", 0);
    }

    private sealed record VariantData(string TimingMode, IReadOnlyList<LineTiming> Lines);

    private sealed record LineTiming(
        int LineNumber,
        string Text,
        TimeSpan Begin,
        TimeSpan? FirstSpanBegin);

    private sealed record LineMatch(LineTiming Lyrics, LineTiming Syllable);
}
