using System.Globalization;

namespace AppleMusicDesktopLyrics.Core.Localization;

/// <summary>
/// A text of the interface, looked up when it is shown, so that a message already on
/// screen can follow a change of the language.
/// </summary>
public sealed class UiMessage(string key, params object[] arguments)
{
    public string Key { get; } = key;

    /// <summary>The text in the language in use.</summary>
    public override string ToString() => arguments.Length == 0
        ? UiText.Get(Key)
        // The same decimal point as in the fields and on the buttons.
        : string.Format(CultureInfo.InvariantCulture, UiText.Get(Key), arguments);
}
