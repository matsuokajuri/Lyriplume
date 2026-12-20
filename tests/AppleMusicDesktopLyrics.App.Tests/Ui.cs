using System.Collections.Concurrent;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

// One UI thread and one Application for the whole run.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace AppleMusicDesktopLyrics.App.Tests;

/// <summary>
/// Runs tests on a WPF thread with the app's resources. Windows are shown far off
/// screen and without taking the focus, so a run does not disturb the desktop.
/// </summary>
internal static class Ui
{
    private static readonly ConcurrentQueue<Exception> UnhandledExceptions = new();
    private static readonly Lazy<Dispatcher> LazyDispatcher = new(Start);

    public static async Task RunAsync(Func<Task> test)
    {
        await LazyDispatcher.Value.InvokeAsync(test).Task.Unwrap();
        // Let posted work finish, and fail for exceptions in event handlers.
        await LazyDispatcher.Value.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        if (UnhandledExceptions.TryDequeue(out var exception))
        {
            throw new InvalidOperationException("Unhandled exception on the UI thread.", exception);
        }
    }

    public static Task RunAsync(Action test) => RunAsync(() =>
    {
        test();
        return Task.CompletedTask;
    });

    /// <summary>Waits for something that animations, layout or searches bring
    /// about.</summary>
    public static async Task UntilAsync(Func<bool> condition, string what, int timeoutMilliseconds = 5000)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.ElapsedMilliseconds < timeoutMilliseconds, $"Timed out waiting until {what}.");
            await Task.Delay(15);
        }
    }

    /// <summary>Puts an element into an off-screen window and lays it out.</summary>
    public static async Task<Window> ShowAsync(FrameworkElement content, double width, double height)
    {
        var window = Offscreen(new Window
        {
            Width = width,
            Height = height,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            Background = Brushes.Black,
            Content = content
        });
        window.Show();
        await SettleAsync();
        return window;
    }

    public static T Offscreen<T>(T window) where T : Window
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -5000;
        window.Top = -5000;
        window.ShowInTaskbar = false;
        window.ShowActivated = false;
        return window;
    }

    public static async Task SettleAsync() =>
        await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);

    public static Pixels Capture(FrameworkElement element)
    {
        var (width, height) = ((int)element.ActualWidth, (int)element.ActualHeight);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var bytes = new byte[width * height * 4];
        bitmap.CopyPixels(bytes, width * 4, 0);
        return new Pixels(bytes, width, height);
    }

    public static void Click(Button button) =>
        button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

    public static void Click(CheckBox toggle)
    {
        toggle.IsChecked = toggle.IsChecked != true;
        toggle.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    }

    public static T Find<T>(this Window window, string name) where T : FrameworkElement =>
        Assert.IsType<T>(window.FindName(name), exactMatch: false);

    /// <summary>The nearest elements of a type below another one, as drawn.</summary>
    public static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject =>
        Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(parent))
            .Select(index => VisualTreeHelper.GetChild(parent, index))
            .SelectMany(child => child is T match ? [match] : Descendants<T>(child));

    private static Dispatcher Start()
    {
        var started = new TaskCompletionSource<Dispatcher>();
        var thread = new Thread(() =>
        {
            try
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
                CreateApplication(dispatcher);
                dispatcher.UnhandledException += (_, e) =>
                {
                    UnhandledExceptions.Enqueue(e.Exception);
                    e.Handled = true;
                };
                started.SetResult(dispatcher);
                Dispatcher.Run();
            }
            catch (Exception exception)
            {
                started.TrySetException(exception);
            }
        })
        {
            IsBackground = true,
            Name = "UI tests"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return started.Task.GetAwaiter().GetResult();
    }

    // Creating the App queues its normal startup: the single-instance check, the
    // tray icon, the connection to Apple Music. Only its resources are wanted.
    private static void CreateApplication(Dispatcher dispatcher)
    {
        var posted = new List<DispatcherOperation>();
        void Collect(object sender, DispatcherHookEventArgs e) => posted.Add(e.Operation);
        dispatcher.Hooks.OperationPosted += Collect;
        var app = new App();
        dispatcher.Hooks.OperationPosted -= Collect;
        foreach (var operation in posted)
        {
            operation.Abort();
        }

        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        AppThemeManager.SetMode(ApplicationThemeMode.Dark);
        InterfaceLanguage.Apply("zh-Hans");
        WindowFrame.UsesBackdrop = false;
    }
}

/// <summary>A rendered element, as premultiplied BGRA.</summary>
internal sealed record Pixels(byte[] Bytes, int Width, int Height)
{
    /// <summary>Brightest channel of a pixel; text is light on black.</summary>
    public int Brightness(int x, int y)
    {
        var index = (y * Width + x) * 4;
        return Math.Max(Bytes[index], Math.Max(Bytes[index + 1], Bytes[index + 2]));
    }

    public int Count(Func<int, int, bool> matches)
    {
        var count = 0;
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                count += matches(x, y) ? 1 : 0;
            }
        }

        return count;
    }

    public bool HasInkInRow(int y) => Enumerable.Range(0, Width).Any(x => Brightness(x, y) > 100);
    public bool HasInkInColumn(int x) => Enumerable.Range(0, Height).Any(y => Brightness(x, y) > 100);
}
