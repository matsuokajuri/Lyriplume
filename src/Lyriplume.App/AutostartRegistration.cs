using System.IO;
using Microsoft.Win32;

namespace Lyriplume.App;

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

    // The installer removes this value when the app is uninstalled. The name of the app
    // until version 2.3, under which Windows also keeps its own switch.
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

    private static string Command => $"\"{Environment.ProcessPath}\" {BackgroundArgument}";

    /// <summary>Where the program to start is not there any more, because it was renamed
    /// or moved, Windows is to start this one. Its own switch stays as it is.</summary>
    public void RepairPath()
    {
        using var run = Registry.CurrentUser.OpenSubKey(runKey, writable: true);
        if (run?.GetValue(valueName) is string command
            && command.Split('"') is [_, { Length: > 0 } program, ..]
            && !File.Exists(program))
        {
            run.SetValue(valueName, Command);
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
            run.SetValue(valueName, Command);
        }
        else
        {
            run.DeleteValue(valueName, throwOnMissingValue: false);
        }
    }
}
