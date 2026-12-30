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
/// of a program does when it is opened, and when a window of Apple Music goes away. Its
/// process can go on for many seconds after that, so its end alone would be noticed late.
/// </summary>
internal sealed class AppleMusicWatcher(string processName = "AppleMusic") : IAppleMusicWatcher
{
    private const uint EventSystemForeground = 3;
    private const uint EventObjectDestroy = 0x8001;
    private const uint EventObjectHide = 0x8003;

    private Dispatcher? _dispatcher;
    // While it has a window.
    private Process? _process;
    private IntPtr _hook;
    // Windows calls it for as long as the hook is there.
    private WinEventProc? _onWindowEvent;

    public event Action? Opened;
    public event Action? Closed;

    public bool IsRunning => _process is not null;

    /// <summary>One window can take the place of another, as with the mini player.</summary>
    internal TimeSpan WindowChange { get; init; } = TimeSpan.FromSeconds(0.7);

    internal Func<Process[]> FindProcesses { get; init; } = () => Process.GetProcessesByName(processName);

    public void Start()
    {
        if (_dispatcher is not null)
        {
            return;
        }

        _dispatcher = Dispatcher.CurrentDispatcher;
        Find();
        Listen();
    }

    public void Stop()
    {
        _dispatcher = null;
        StopListening();
        _process?.Dispose();
        _process = null;
    }

    public void Dispose() => Stop();

    public void Check()
    {
        if (_dispatcher is not null && _process is null && Find())
        {
            Listen();
            Opened?.Invoke();
        }
    }

    private bool Find()
    {
        foreach (var process in FindProcesses())
        {
            if (_process is not null || !HasWindow(process) || !Watch(process))
            {
                process.Dispose();
            }
        }

        return _process is not null;
    }

    // Also a minimized one.
    private static bool HasWindow(Process process)
    {
        try
        {
            process.Refresh();
            return process.MainWindowHandle != IntPtr.Zero;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private bool Watch(Process process)
    {
        try
        {
            var dispatcher = _dispatcher!;
            // Also raised when it has ended in the meantime.
            process.Exited += (_, _) => dispatcher.BeginInvoke(() => Leave(process));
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

    private void Leave(Process process)
    {
        if (process != _process)
        {
            return;
        }

        _process = null;
        process.Dispose();
        // Another one can have taken over, as after an update.
        var isOpen = Find();
        Listen();
        if (!isOpen)
        {
            Closed?.Invoke();
        }
    }

    /// <summary>Waits for a window to come to the front, or for those of Apple Music to
    /// go.</summary>
    private void Listen()
    {
        StopListening();
        _onWindowEvent = _process is null ? OnForeground : OnWindowGone;
        _hook = _process is null
            ? SetWinEventHook(EventSystemForeground, EventSystemForeground, IntPtr.Zero, _onWindowEvent, 0, 0, 0)
            : SetWinEventHook(
                EventObjectDestroy, EventObjectHide, IntPtr.Zero, _onWindowEvent, (uint)_process.Id, 0, 0);
    }

    private void StopListening()
    {
        if (_hook != IntPtr.Zero)
        {
            UnhookWinEvent(_hook);
            _hook = IntPtr.Zero;
        }

        _onWindowEvent = null;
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

    private async void OnWindowGone(
        IntPtr hook, uint type, IntPtr window, int objectId, int childId, uint thread, uint time)
    {
        // A window itself, not something in it.
        if (objectId != 0 || childId != 0 || type is not (EventObjectDestroy or EventObjectHide)
            || _process is not { } process || HasWindow(process))
        {
            return;
        }

        await Task.Delay(WindowChange);
        if (process == _process && !HasWindow(process))
        {
            Leave(process);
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
