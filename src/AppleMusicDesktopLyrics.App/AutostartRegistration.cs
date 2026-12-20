using Microsoft.Win32;

namespace AppleMusicDesktopLyrics.App;

/// <summary>
/// Starting with Windows, through the per-user Run key. Windows keeps its own
/// on/off switch for such entries (Task Manager, Settings), which is respected:
/// an entry switched off there counts as off here.
/// </summary>
internal sealed class AutostartRegistration(
    string valueName = AutostartRegistration.DefaultValueName,
    string runKey = @"Software\Microsoft\Windows\CurrentVersion\Run",
    string approvalKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run")
{
    public const string BackgroundArgument = "--background";

    // The installer removes this value when the app is uninstalled.
    private const string DefaultValueName = "AppleMusicDesktopLyrics";

    public bool IsEnabled
    {
        get
        {
            using var run = Registry.CurrentUser.OpenSubKey(runKey);
            if (run?.GetValue(valueName) is not string { Length: > 0 })
            {
                return false;
            }

            // Binary, first byte: even when on, odd when switched off.
            using var approval = Registry.CurrentUser.OpenSubKey(approvalKey);
            return approval?.GetValue(valueName) is not byte[] { Length: > 0 } state
                || (state[0] & 1) == 0;
        }
    }

    public void SetEnabled(bool enabled)
    {
        using (var approval = Registry.CurrentUser.OpenSubKey(approvalKey, writable: true))
        {
            approval?.DeleteValue(valueName, throwOnMissingValue: false);
        }

        using var run = Registry.CurrentUser.CreateSubKey(runKey);
        if (enabled)
        {
            run.SetValue(valueName, $"\"{Environment.ProcessPath}\" {BackgroundArgument}");
        }
        else
        {
            run.DeleteValue(valueName, throwOnMissingValue: false);
        }
    }
}
