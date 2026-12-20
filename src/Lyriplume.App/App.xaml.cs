using System.Threading;
using System.Windows;
using Lyriplume.Core.Localization;
using Lyriplume.Core.Services;

namespace Lyriplume.App;

public partial class App : System.Windows.Application
{
    // Per-session names: a second launch (for example autostart plus a manual
    // start) must not create a second overlay, tray icon and hotkey. With the name of
    // the app until version 2.3, so that this is also true next to such a copy.
    private const string InstanceMutexName = @"Local\AppleMusicDesktopLyrics.Instance";
    private const string ShowEventName = @"Local\AppleMusicDesktopLyrics.Show";

    private Mutex? _instanceMutex;
    private EventWaitHandle? _showEvent;
    private RegisteredWaitHandle? _showRegistration;

    protected override void OnStartup(StartupEventArgs e)
    {
        // Started by Windows at sign-in: stay out of sight until music plays.
        var startInBackground = e.Args.Contains(AutostartRegistration.BackgroundArgument);
        _instanceMutex = new Mutex(initiallyOwned: true, InstanceMutexName, out var createdNew);
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        if (!createdNew)
        {
            // Ask the running instance to show its overlay, then leave.
            if (!startInBackground)
            {
                _showEvent.Set();
            }

            _showEvent.Dispose();
            _showEvent = null;
            _instanceMutex.Dispose();
            _instanceMutex = null;
            Shutdown();
            return;
        }

        base.OnStartup(e);
        UserData.TakeOverFormerFolder();
        new AutostartRegistration().RepairPath();
        var settings = new LyricsAppearanceSettingsStore().Load();
        AppThemeManager.Initialize(settings.ThemeMode);
        InterfaceLanguage.Apply(settings.UiLanguage);
        var reported = new HashSet<string>();
        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            // Once each: a failing timer would raise it again behind the message.
            if (!reported.Add(args.Exception.Message))
            {
                return;
            }

            System.Windows.MessageBox.Show(
                args.Exception.Message,
                UiText.Get("app.name"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        };

        var window = new MainWindow(startInBackground);
        MainWindow = window;
        window.Show();
        _showRegistration = ThreadPool.RegisterWaitForSingleObject(
            _showEvent,
            (_, _) => Dispatcher.BeginInvoke(() => (MainWindow as MainWindow)?.BringToFront()),
            null,
            Timeout.Infinite,
            executeOnlyOnce: false);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _showRegistration?.Unregister(null);
        _showEvent?.Dispose();
        if (_instanceMutex is not null)
        {
            _instanceMutex.ReleaseMutex();
            _instanceMutex.Dispose();
        }

        base.OnExit(e);
    }
}
