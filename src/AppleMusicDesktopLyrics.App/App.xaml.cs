using System.Windows;

namespace AppleMusicDesktopLyrics.App;

public partial class App : System.Windows.Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var settings = new LyricsAppearanceSettingsStore().Load();
        AppThemeManager.Initialize(settings.ThemeMode);
        DispatcherUnhandledException += (_, args) =>
        {
            System.Windows.MessageBox.Show(
                args.Exception.Message,
                "Apple Music 桌面歌词",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            args.Handled = true;
        };
    }
}
