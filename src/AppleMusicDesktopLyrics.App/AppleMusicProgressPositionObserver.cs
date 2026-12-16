using System.Diagnostics;
using System.Windows.Automation;
using AppleMusicDesktopLyrics.Core.Services;

namespace AppleMusicDesktopLyrics.App;

internal sealed class AppleMusicProgressPositionObserver : IPlaybackPositionObserver
{
    private static readonly PropertyCondition ProgressSliderCondition = new(
        AutomationElement.AutomationIdProperty,
        "LCDScrubber");

    private readonly object _gate = new();
    private RangeValuePattern? _cachedPattern;

    public bool TryGetPosition(out TimeSpan position)
    {
        lock (_gate)
        {
            // Searching the window tree (TreeScope.Descendants) is the slow part
            // and runs while the playback clock is locked, so the slider found
            // last time is reused until it stops answering.
            if (_cachedPattern is { } cached && TryRead(cached, out position))
            {
                return true;
            }

            _cachedPattern = FindSliderPattern();
            if (_cachedPattern is { } fresh && TryRead(fresh, out position))
            {
                return true;
            }

            _cachedPattern = null;
            position = TimeSpan.Zero;
            return false;
        }
    }

    private static bool TryRead(RangeValuePattern pattern, out TimeSpan position)
    {
        position = TimeSpan.Zero;
        try
        {
            var value = pattern.Current.Value;
            if (!double.IsFinite(value) || value < 0)
            {
                return false;
            }

            position = TimeSpan.FromSeconds(value);
            return true;
        }
        catch
        {
            // The element went away (window closed, visual tree rebuilt).
            return false;
        }
    }

    private static RangeValuePattern? FindSliderPattern()
    {
        var processes = Process.GetProcessesByName("AppleMusic");
        try
        {
            var window = processes
                .Select(process =>
                {
                    try
                    {
                        return process.MainWindowHandle;
                    }
                    catch (InvalidOperationException)
                    {
                        return IntPtr.Zero;
                    }
                })
                .FirstOrDefault(handle => handle != IntPtr.Zero);
            if (window == IntPtr.Zero)
            {
                return null;
            }

            var slider = AutomationElement.FromHandle(window)
                .FindFirst(TreeScope.Descendants, ProgressSliderCondition);
            return slider is not null
                && slider.TryGetCurrentPattern(RangeValuePattern.Pattern, out var patternObject)
                && patternObject is RangeValuePattern pattern
                    ? pattern
                    : null;
        }
        catch
        {
            // UI Automation is an optional corroborating signal. Apple Music can
            // rebuild its visual tree during navigation or shutdown, so any UIA
            // failure must fall back to GSMTC instead of escaping an event handler.
            return null;
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }
    }
}
