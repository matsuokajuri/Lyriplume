using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace Lyriplume.App;

/// <summary>Tells when Apple Music is opened and closed. To be used on one thread, which
/// also gets the events.</summary>
internal interface IAppleMusicWatcher : IDisposable
{
    /// <summary>As far as is known since <see cref="Start"/>.</summary>
    bool IsRunning { get; }

    event Action? Opened;
    event Action? Closed;

    /// <summary>Starts watching. Apple Music being open already is not an event.</summary>
    void Start();

    void Stop();

    /// <summary>Looks for Apple Music now, when something hints that it is open.</summary>
    void Check();
}

/// <summary>
/// Nothing is asked repeatedly: Windows reports which window comes to the front, as that
/// of a program does when it is opened, and when the process has ended.
/// </summary>
internal sealed class AppleMusicWatcher(string processName = "AppleMusic") : IAppleMusicWatcher
{
    private const uint EventSystemForeground = 3;

    private Dispatcher? _dispatcher;
    private Process? _process;
    private IntPtr _hook;
    // Windows calls it for as long as the hook is there.
    private WinEventProc? _onForeground;

    public event Action? Opened;
    public event Action? Closed;

    public bool IsRunning => _process is not null;

    public void Start()
    {
        if (_dispatcher is not null)
        {
            return;
        }

        _dispatcher = Dispatcher.CurrentDispatcher;
        if (!FindProcess())
        {
            WaitForWindow();
        }
    }

    public void Stop()
    {
        _dispatcher = null;
        StopWaiting();
        _process?.Dispose();
        _process = null;
    }

    public void Dispose() => Stop();

    public void Check()
    {
        if (_dispatcher is not null && _process is null && FindProcess())
        {
            StopWaiting();
            Opened?.Invoke();
        }
    }

    private bool FindProcess()
    {
        foreach (var process in Process.GetProcessesByName(processName))
        {
            if (_process is not null || !Watch(process))
            {
                process.Dispose();
            }
        }

        return _process is not null;
    }

    private bool Watch(Process process)
    {
        try
        {
            var dispatcher = _dispatcher!;
            // Also raised when it has ended in the meantime.
            process.Exited += (_, _) => dispatcher.BeginInvoke(() => OnExited(process));
            _process = process;
            process.EnableRaisingEvents = true;
            return true;
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
        {
            _process = null;
            return false;
        }
    }

    private void OnExited(Process process)
    {
        if (process != _process)
        {
            return;
        }

        _process = null;
        process.Dispose();
        // Another one can have taken over, as after an update.
        if (!FindProcess())
        {
            WaitForWindow();
            Closed?.Invoke();
        }
    }

    private void WaitForWindow()
    {
        _onForeground = OnForeground;
        _hook = SetWinEventHook(
            EventSystemForeground, EventSystemForeground, IntPtr.Zero, _onForeground, 0, 0, 0);
    }

    private void StopWaiting()
    {
        if (_hook != IntPtr.Zero)
        {
            UnhookWinEvent(_hook);
            _hook = IntPtr.Zero;
        }

        _onForeground = null;
    }

    private void OnForeground(
        IntPtr hook, uint type, IntPtr window, int objectId, int childId, uint thread, uint time)
    {
        GetWindowThreadProcessId(window, out var id);
        try
        {
            using var process = Process.GetProcessById((int)id);
            if (string.Equals(process.ProcessName, processName, StringComparison.OrdinalIgnoreCase))
            {
                // Not from within the hook, which this removes.
                _dispatcher?.BeginInvoke(Check);
            }
        }
        catch (Exception exception) when (exception is ArgumentException
            or InvalidOperationException
            or Win32Exception)
        {
            // It has ended already.
        }
    }

    private delegate void WinEventProc(
        IntPtr hook, uint type, IntPtr window, int objectId, int childId, uint thread, uint time);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(
        uint first, uint last, IntPtr module, WinEventProc callback, uint process, uint thread, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWinEvent(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
}
