using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace AppleMusicDesktopLyrics_WinUI;

internal static class WindowUtilities
{
    public static double GetDpiScale(Window window)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
        return GetDpiForWindow(hwnd) / 96d;
    }

    public static void ResizeAndCenter(Window window, double width, double height)
    {
        var scale = GetDpiScale(window);
        window.AppWindow.Resize(new SizeInt32(
            (int)Math.Round(width * scale),
            (int)Math.Round(height * scale)));
        var area = DisplayArea.GetFromWindowId(window.AppWindow.Id, DisplayAreaFallback.Primary);
        window.AppWindow.Move(new PointInt32(
            area.WorkArea.X + (area.WorkArea.Width - window.AppWindow.Size.Width) / 2,
            area.WorkArea.Y + (area.WorkArea.Height - window.AppWindow.Size.Height) / 2));
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
}
