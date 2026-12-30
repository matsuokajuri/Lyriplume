using System.IO;
using System.Text.Json;
using Lyriplume.Core.Services;

namespace Lyriplume.App;

/// <summary>A look of the lyrics that was saved under a name.</summary>
/// <param name="Look">What concerns the app as a whole is at its default there, see
/// <see cref="LyricsAppearanceSettings.WithLookOf"/>.</param>
/// <param name="Placement">Where the lyrics are, or null for the default position.</param>
public sealed record LyricsPreset(string Name, LyricsAppearanceSettings Look, OverlayPlacement? Placement)
{
    public static LyricsPreset Of(string name, LyricsAppearanceSettings settings, OverlayPlacement? placement) =>
        new(name, new LyricsAppearanceSettings().WithLookOf(settings), placement);
}

/// <summary>Keeps the presets, in the order in which they were first saved.</summary>
public sealed class LyricsPresetStore(string? path = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _path = path ?? UserData.PathOf("presets.json");
    private IReadOnlyList<LyricsPreset>? _presets;

    public IReadOnlyList<LyricsPreset> Presets => _presets ??= Load();

    /// <summary>Adds a preset, or replaces the one with this name.</summary>
    /// <returns>Whether it could be written.</returns>
    public bool Put(LyricsPreset preset)
    {
        var presets = Presets.ToList();
        var index = presets.FindIndex(other => HasName(other, preset.Name));
        if (index < 0)
        {
            presets.Add(preset);
        }
        else
        {
            presets[index] = preset;
        }

        return Save(presets);
    }

    public bool Remove(LyricsPreset preset) =>
        Save(Presets.Where(other => !HasName(other, preset.Name)).ToArray());

    private static bool HasName(LyricsPreset preset, string name) =>
        string.Equals(preset.Name, name, StringComparison.CurrentCultureIgnoreCase);

    private IReadOnlyList<LyricsPreset> Load()
    {
        try
        {
            return !File.Exists(_path)
                ? []
                : (JsonSerializer.Deserialize<LyricsPreset?[]>(File.ReadAllText(_path)) ?? [])
                    .OfType<LyricsPreset>()
                    .Where(preset => !string.IsNullOrWhiteSpace(preset.Name) && preset.Look is not null)
                    .Select(preset => LyricsPreset.Of(preset.Name, preset.Look.Normalize(), preset.Placement))
                    .ToArray();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    private bool Save(IReadOnlyList<LyricsPreset> presets)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temporaryPath = _path + ".tmp";
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(presets, JsonOptions));
            File.Move(temporaryPath, _path, overwrite: true);
            _presets = presets;
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
