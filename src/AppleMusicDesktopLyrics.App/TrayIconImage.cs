using System.Drawing;
using Microsoft.Win32;

namespace AppleMusicDesktopLyrics.App;

/// <summary>
/// The icon in the notification area: white on a dark taskbar, black on a light one.
/// The taskbar has a setting of its own in Windows, apart from that of the apps.
/// </summary>
internal static class TrayIconImage
{
    public static bool IsTaskbarLight => Registry.GetValue(
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
        "SystemUsesLightTheme",
        0) is 1;

    /// <param name="onLight">Whether the taskbar is light.</param>
    /// <param name="size">The size it is shown at. Scaling it would blur the small shape.</param>
    public static Icon Load(bool onLight, System.Drawing.Size size)
    {
        var name = onLight ? "TrayIconOnLight" : "TrayIconOnDark";
        var resource = System.Windows.Application.GetResourceStream(new Uri(
            $"pack://application:,,,/AppleMusicDesktopLyrics.App;component/Assets/{name}.ico", UriKind.Absolute));
        if (resource is null)
        {
            return (Icon)SystemIcons.Application.Clone();
        }

        using var stream = resource.Stream;
        return new Icon(stream, size);
    }
}
