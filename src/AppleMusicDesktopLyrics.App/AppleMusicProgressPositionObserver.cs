using System.Diagnostics;
using System.Windows.Automation;
using AppleMusicDesktopLyrics.Core.Services;

namespace AppleMusicDesktopLyrics.App;

internal sealed class AppleMusicProgressPositionObserver : IPlaybackPositionObserver
{
    private static readonly PropertyCondition ProgressSliderCondition = new(
        AutomationElement.AutomationIdProperty,
        "LCDScrubber");

    public bool TryGetPosition(out TimeSpan position)
    {
        position = TimeSpan.Zero;
        try
        {
            using var process = Process.GetProcessesByName("AppleMusic")
                .FirstOrDefault(candidate => candidate.MainWindowHandle != IntPtr.Zero);
            if (process is null)
            {
                return false;
            }

            var root = AutomationElement.FromHandle(process.MainWindowHandle);
            var slider = root.FindFirst(TreeScope.Descendants, ProgressSliderCondition);
            if (slider is null
                || !slider.TryGetCurrentPattern(
                    RangeValuePattern.Pattern,
                    out var patternObject)
                || patternObject is not RangeValuePattern pattern)
            {
                return false;
            }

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
            // UI Automation is an optional corroborating signal. Apple Music can
            // rebuild its visual tree during navigation or shutdown, so any UIA
            // failure must fall back to GSMTC instead of escaping an event handler.
            return false;
        }
    }
}
