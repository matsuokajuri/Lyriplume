using System.Windows.Input;

namespace AppleMusicDesktopLyrics.App;

internal readonly record struct GlobalHotkeyGesture(
    ModifierKeys Modifiers,
    Key Key)
{
    public const string DefaultText = "Ctrl+Alt+D";

    public static GlobalHotkeyGesture Default =>
        new(ModifierKeys.Control | ModifierKeys.Alt, Key.D);

    public string CanonicalText => string.Join(
        "+",
        GetParts(GetKeyText(Key)));

    public string DisplayText => string.Join(
        " + ",
        GetParts(GetKeyText(Key)));

    public uint NativeModifiers
    {
        get
        {
            uint result = 0x4000; // MOD_NOREPEAT
            if (Modifiers.HasFlag(ModifierKeys.Alt))
            {
                result |= 0x0001;
            }

            if (Modifiers.HasFlag(ModifierKeys.Control))
            {
                result |= 0x0002;
            }

            if (Modifiers.HasFlag(ModifierKeys.Shift))
            {
                result |= 0x0004;
            }

            if (Modifiers.HasFlag(ModifierKeys.Windows))
            {
                result |= 0x0008;
            }

            return result;
        }
    }

    public uint VirtualKey => (uint)KeyInterop.VirtualKeyFromKey(Key);

    public static bool TryCreate(
        ModifierKeys modifiers,
        Key key,
        out GlobalHotkeyGesture gesture)
    {
        modifiers &= ModifierKeys.Alt
            | ModifierKeys.Control
            | ModifierKeys.Shift
            | ModifierKeys.Windows;
        gesture = new GlobalHotkeyGesture(modifiers, key);
        return modifiers != ModifierKeys.None
            && !IsModifierKey(key)
            && gesture.VirtualKey != 0;
    }

    public static bool TryParse(string? value, out GlobalHotkeyGesture gesture)
    {
        gesture = Default;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var tokens = value.Split(
            '+',
            StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length < 2)
        {
            return false;
        }

        var modifiers = ModifierKeys.None;
        for (var index = 0; index < tokens.Length - 1; index++)
        {
            modifiers |= tokens[index].ToUpperInvariant() switch
            {
                "CTRL" or "CONTROL" => ModifierKeys.Control,
                "ALT" => ModifierKeys.Alt,
                "SHIFT" => ModifierKeys.Shift,
                "WIN" or "WINDOWS" => ModifierKeys.Windows,
                _ => ModifierKeys.None
            };
        }

        if (modifiers == ModifierKeys.None
            || !TryParseKey(tokens[^1], out var key))
        {
            return false;
        }

        return TryCreate(modifiers, key, out gesture);
    }

    public static string NormalizeOrDefault(string? value) =>
        TryParse(value, out var gesture)
            ? gesture.CanonicalText
            : DefaultText;

    private IEnumerable<string> GetParts(string keyText)
    {
        if (Modifiers.HasFlag(ModifierKeys.Control))
        {
            yield return "Ctrl";
        }

        if (Modifiers.HasFlag(ModifierKeys.Alt))
        {
            yield return "Alt";
        }

        if (Modifiers.HasFlag(ModifierKeys.Shift))
        {
            yield return "Shift";
        }

        if (Modifiers.HasFlag(ModifierKeys.Windows))
        {
            yield return "Win";
        }

        yield return keyText;
    }

    private static bool TryParseKey(string value, out Key key)
    {
        if (value.Length == 1 && char.IsDigit(value[0]))
        {
            key = (Key)((int)Key.D0 + value[0] - '0');
            return true;
        }

        return Enum.TryParse(value, true, out key);
    }

    private static string GetKeyText(Key key) =>
        key is >= Key.D0 and <= Key.D9
            ? ((int)(key - Key.D0)).ToString()
            : key.ToString();

    private static bool IsModifierKey(Key key) =>
        key is Key.LeftAlt
            or Key.RightAlt
            or Key.LeftCtrl
            or Key.RightCtrl
            or Key.LeftShift
            or Key.RightShift
            or Key.LWin
            or Key.RWin
            or Key.System;
}
