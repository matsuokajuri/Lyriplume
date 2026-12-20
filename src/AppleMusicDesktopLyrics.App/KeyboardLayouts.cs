using System.Runtime.InteropServices;

namespace AppleMusicDesktopLyrics.App;

/// <summary>The keyboards set up in Windows, as far as shortcuts are concerned.</summary>
internal static class KeyboardLayouts
{
    public const int Control = 0x11;
    public const int Alt = 0x12;
    // Leaves accents that are being typed alone (Windows 10 1607 and later).
    private const uint KeepKeyboardState = 4;

    /// <summary>Whether a key types a character on one of the keyboards while the
    /// other keys are held. Ctrl+Alt is the same as AltGr.</summary>
    public static bool Types(uint virtualKey, params int[] heldKeys)
    {
        var state = new byte[256];
        foreach (var held in heldKeys)
        {
            state[held] = 0x80;
        }

        var layouts = new nint[GetKeyboardLayoutList(0, null)];
        _ = GetKeyboardLayoutList(layouts.Length, layouts);
        var text = new char[8];
        return layouts.Any(layout =>
        {
            var length = ToUnicodeEx(
                virtualKey, MapVirtualKeyEx(virtualKey, 0, layout), state, text, text.Length, KeepKeyboardState, layout);
            // Negative for an accent that waits for its letter.
            return length < 0 || length > 0 && !char.IsControl(text[0]);
        });
    }

    [DllImport("user32.dll")]
    private static extern int GetKeyboardLayoutList(int count, [Out] nint[]? layouts);

    [DllImport("user32.dll", EntryPoint = "MapVirtualKeyExW")]
    private static extern uint MapVirtualKeyEx(uint code, uint mapType, nint layout);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ToUnicodeEx(
        uint virtualKey, uint scanCode, byte[] keyState, [Out] char[] buffer, int bufferLength, uint flags, nint layout);
}
