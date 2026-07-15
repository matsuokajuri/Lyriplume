using System.Numerics;
using System.Runtime.InteropServices;
using AppleMusicDesktopLyrics.Core.Models;
using AppleMusicDesktopLyrics.Core.Services;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics;

namespace AppleMusicDesktopLyrics_WinUI;

public sealed partial class MainWindow : Window
{
    private const int GwlExStyle = -20;
    private const long WsExTransparent = 0x20;
    private const long WsExLayered = 0x80000;
    private const long WsExToolWindow = 0x80;
    private const long WsExAppWindow = 0x40000;
    private const int WmNcLButtonDown = 0x00A1;
    private const int HtCaption = 2;
    private const int HtLeft = 10;
    private const int HtRight = 11;
    private const int SwHide = 0;
    private const int SwShowNoActivate = 4;
    private static readonly TimeSpan InterludeThreshold = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan LyricAnimationLead =
        TimeSpan.FromMilliseconds(180);

    private readonly LyricsCoordinator _coordinator = new();
    private readonly LyricsAppearanceSettingsStore _appearanceStore = new();
    private readonly AppleMusicMediaUserTokenStore _appleMusicTokenStore = new();
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _lyricTimer;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _lockedHoverTimer;
    private readonly List<LyricsDisplayEntry> _displayEntries = [];
    private LyricsAppearanceSettings _appearance;
    private CandidateWindow? _candidateWindow;
    private SettingsWindow? _settingsWindow;
    private IntPtr _hwnd;
    private double _dpiScale = 1;
    private int _displayedLyricIndex = int.MinValue;
    private bool _isLocked;
    private bool _clickThroughEnabled;
    private bool _isWindowVisible = true;
    private bool _exitRequested;
    private bool _disposed;
    private bool _initialized;

    public MainWindow()
    {
        _appearance = _appearanceStore.Load();
        InitializeComponent();
        SystemBackdrop = null;
        ExtendsContentIntoTitleBar = true;

        _lyricTimer = DispatcherQueue.CreateTimer();
        _lyricTimer.Interval = TimeSpan.FromMilliseconds(16);
        _lyricTimer.Tick += (_, _) => UpdateCurrentLine();

        _lockedHoverTimer = DispatcherQueue.CreateTimer();
        _lockedHoverTimer.Interval = TimeSpan.FromMilliseconds(50);
        _lockedHoverTimer.Tick += (_, _) => UpdateLockedHover();

        Root.Loaded += OnLoaded;
        Closed += OnClosed;
        _coordinator.SelectionChanged += OnSelectionChanged;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        ConfigureOverlayWindow();
        LyricsViewport.ApplyAppearance(_appearance);
        LyricsViewport.ShowMessage("正在连接 Apple Music…");
        try
        {
            await _coordinator.InitializeAsync();
            if (_coordinator.CurrentSelection is null)
            {
                LyricsViewport.ShowMessage("请先在 Apple Music 中播放一首歌");
            }

            _lyricTimer.Start();
            TrayIcon.ForceCreate();
        }
        catch (Exception exception)
        {
            LyricsViewport.ShowMessage($"连接失败：{exception.Message}");
        }
    }

    private void ConfigureOverlayWindow()
    {
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        _dpiScale = GetDpiForWindow(_hwnd) / 96d;
        var presenter = (OverlappedPresenter)AppWindow.Presenter;
        presenter.SetBorderAndTitleBar(false, false);
        presenter.IsAlwaysOnTop = true;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.IsResizable = true;
        presenter.PreferredMinimumWidth = (int)Math.Round(560 * _dpiScale);
        presenter.PreferredMaximumWidth = (int)Math.Round(1600 * _dpiScale);

        var width = (int)Math.Round(_appearance.OverlayWidth * _dpiScale);
        var height = (int)Math.Round(GetOverlayHeightDips() * _dpiScale);
        AppWindow.Resize(new SizeInt32(width, height));
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        var workArea = area.WorkArea;
        AppWindow.Move(new PointInt32(
            workArea.X + (workArea.Width - width) / 2,
            workArea.Y + workArea.Height - height - (int)Math.Round(38 * _dpiScale)));

        var margins = new Margins(-1, -1, -1, -1);
        DwmExtendFrameIntoClientArea(_hwnd, ref margins);
        var style = GetWindowLongPtr(_hwnd, GwlExStyle).ToInt64();
#if DEBUG
        style |= WsExLayered;
#else
        style = (style | WsExToolWindow | WsExLayered) & ~WsExAppWindow;
#endif
        SetWindowLongPtr(_hwnd, GwlExStyle, new IntPtr(style));
        AppWindow.Changed += OnAppWindowChanged;
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (!args.DidSizeChange || _dpiScale <= 0)
        {
            return;
        }

        _appearance = (_appearance with
        {
            OverlayWidth = sender.Size.Width / _dpiScale
        }).Normalize();
    }

    private void OnSelectionChanged(object? sender, LyricsSelection selection) =>
        DispatcherQueue.TryEnqueue(() => ApplySelection(selection));

    private void ApplySelection(LyricsSelection selection)
    {
        _displayedLyricIndex = int.MinValue;
        _displayEntries.Clear();
        Title = $"{selection.Track.Title} — {selection.Track.Artist}" +
            (selection.Selected is null ? string.Empty : $" · {selection.Selected.ProviderDisplayName}");
        ChooseButton.IsEnabled = selection.Candidates.Count > 0 || selection.Selected is not null;
        UpdateOffsetIndicators(selection.PlaybackOffset);
        if (!string.IsNullOrWhiteSpace(selection.StatusMessage))
        {
            LyricsViewport.ShowMessage(selection.StatusMessage);
        }
        else
        {
            BuildDisplayEntries(selection);
            LyricsViewport.SetLines(_displayEntries.Select(entry => entry.Text));
            UpdateCurrentLine();
        }

        _candidateWindow?.Refresh(selection);
    }

    private void UpdateCurrentLine()
    {
        PlayPauseIcon.Glyph = _coordinator.Playback.IsPlaying ? "\uE769" : "\uE768";
        var selection = _coordinator.CurrentSelection;
        if (selection is null || selection.Lines.Count == 0 || _displayEntries.Count == 0)
        {
            return;
        }

        // Keep the lyric timeline tied to the track clock. Only begin the
        // 400 ms visual transition slightly early so its motion, rather than
        // its first frame, meets the timestamp.
        var position = _coordinator.GetLyricsPosition() + LyricAnimationLead;
        var index = ResolveDisplayIndex(position);
        if (index == _displayedLyricIndex)
        {
            return;
        }

        LyricsViewport.ShowIndex(index, _displayedLyricIndex != int.MinValue);
        _displayedLyricIndex = index;
    }

    private void BuildDisplayEntries(LyricsSelection selection)
    {
        if (selection.Lines.Count == 0)
        {
            return;
        }

        var firstStart = selection.Lines[0].Start;
        if (firstStart > TimeSpan.Zero)
        {
            _displayEntries.Add(new LyricsDisplayEntry(
                TimeSpan.Zero,
                firstStart > InterludeThreshold ? "•••" : "♪"));
        }

        for (var index = 0; index < selection.Lines.Count; index++)
        {
            var line = selection.Lines[index];
            _displayEntries.Add(new LyricsDisplayEntry(line.Start, line.Text));
            var nextStart = index + 1 < selection.Lines.Count
                ? selection.Lines[index + 1].Start
                : selection.Track.Duration;
            var lineEnd = line.End ?? nextStart;
            if (nextStart > lineEnd && nextStart - lineEnd > InterludeThreshold)
            {
                _displayEntries.Add(new LyricsDisplayEntry(lineEnd, "•••"));
            }
        }
    }

    private int ResolveDisplayIndex(TimeSpan position)
    {
        var low = 0;
        var high = _displayEntries.Count - 1;
        var answer = 0;
        while (low <= high)
        {
            var middle = low + (high - low) / 2;
            if (_displayEntries[middle].Start <= position)
            {
                answer = middle;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return answer;
    }

    private async void PreviousButton_OnClick(object sender, RoutedEventArgs e) =>
        await RunPlaybackCommandAsync(_coordinator.Playback.SkipPreviousAsync);

    private async void PlayPauseButton_OnClick(object sender, RoutedEventArgs e) =>
        await RunPlaybackCommandAsync(_coordinator.Playback.TogglePlayPauseAsync);

    private async void NextButton_OnClick(object sender, RoutedEventArgs e) =>
        await RunPlaybackCommandAsync(_coordinator.Playback.SkipNextAsync);

    private async Task RunPlaybackCommandAsync(Func<Task<bool>> command)
    {
        try
        {
            await command();
        }
        catch (Exception exception)
        {
            LyricsViewport.ShowMessage($"播放控制失败：{exception.Message}");
        }
    }

    private async void DelayButton_OnClick(object sender, RoutedEventArgs e) =>
        await AdjustPlaybackOffsetAsync(TimeSpan.FromMilliseconds(-500));

    private async void AdvanceButton_OnClick(object sender, RoutedEventArgs e) =>
        await AdjustPlaybackOffsetAsync(TimeSpan.FromMilliseconds(500));

    private async Task AdjustPlaybackOffsetAsync(TimeSpan delta)
    {
        await _coordinator.AdjustPlaybackOffsetAsync(delta);
        UpdateOffsetIndicators(_coordinator.CurrentSelection?.PlaybackOffset ?? TimeSpan.Zero);
    }

    private async Task ResetPlaybackOffsetAsync()
    {
        await _coordinator.ResetPlaybackOffsetAsync();
        UpdateOffsetIndicators(TimeSpan.Zero);
    }

    private void UpdateOffsetIndicators(TimeSpan offset)
    {
        var value = $"{offset.TotalSeconds:+0.0;-0.0;0.0}s";
        ToolTipService.SetToolTip(DelayButton, $"歌词延后 0.5 秒 · 当前 {value}");
        ToolTipService.SetToolTip(AdvanceButton, $"歌词提前 0.5 秒 · 当前 {value}");
        _settingsWindow?.UpdatePlaybackOffset(offset);
    }

    private void ChooseButton_OnClick(object sender, RoutedEventArgs e) => OpenCandidateWindow();

    private void OpenCandidateWindow()
    {
        var selection = _coordinator.CurrentSelection;
        if (selection is null)
        {
            return;
        }

        if (_candidateWindow is null)
        {
            _candidateWindow = new CandidateWindow(_coordinator, selection);
            _candidateWindow.Closed += (_, _) => _candidateWindow = null;
        }
        else
        {
            _candidateWindow.Refresh(selection);
        }

        _candidateWindow.Activate();
    }

    private void SettingsButton_OnClick(object sender, RoutedEventArgs e) => OpenSettingsWindow();
    private void TraySettings_OnClick(object sender, RoutedEventArgs e) => OpenSettingsWindow();

    private void OpenSettingsWindow()
    {
        if (_settingsWindow is null)
        {
            _settingsWindow = new SettingsWindow(_appearance, _appleMusicTokenStore.HasToken);
            _settingsWindow.SettingsChanged += settings =>
            {
                _appearance = settings.Normalize();
                LyricsViewport.ApplyAppearance(_appearance);
                ResizeOverlayForAppearance();
                _appearanceStore.Save(_appearance);
            };
            _settingsWindow.OffsetAdjustmentRequested += async delta =>
                await AdjustPlaybackOffsetAsync(delta);
            _settingsWindow.OffsetResetRequested += async () =>
                await ResetPlaybackOffsetAsync();
            _settingsWindow.SourcesRequested += OpenCandidateWindow;
            _settingsWindow.RestoreAutomaticRequested += async () =>
                await ResetToAutomaticAsync();
            _settingsWindow.RefreshProvidersRequested += async () =>
                await RefreshFromProvidersAsync();
            _settingsWindow.ToggleLyricsRequested += ToggleVisibility;
            _settingsWindow.AuthorizationRequested += OpenAppleMusicAuthorizationAsync;
            _settingsWindow.UpdatePlaybackOffset(
                _coordinator.CurrentSelection?.PlaybackOffset ?? TimeSpan.Zero);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        }

        _settingsWindow.Activate();
    }

    private async Task ResetToAutomaticAsync()
    {
        try
        {
            await _coordinator.ResetToAutomaticAsync();
        }
        catch (Exception exception)
        {
            LyricsViewport.ShowMessage($"恢复失败：{exception.Message}");
        }
    }

    private async Task RefreshFromProvidersAsync()
    {
        try
        {
            await _coordinator.RefreshFromProvidersAsync();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            LyricsViewport.ShowMessage($"重新查询失败：{exception.Message}");
        }
    }

    private async Task OpenAppleMusicAuthorizationAsync()
    {
        if (_settingsWindow is null)
        {
            return;
        }

        var result = await _settingsWindow.ShowAuthorizationDialogAsync(
            _appleMusicTokenStore.HasToken);
        if (result is null)
        {
            return;
        }

        if (result.ClearRequested)
        {
            _appleMusicTokenStore.Clear();
            _settingsWindow.SetAuthorizationState(false);
            await RefreshFromProvidersAsync();
            return;
        }

        if (string.IsNullOrWhiteSpace(result.Token))
        {
            return;
        }

        LyricsViewport.ShowMessage("正在验证 Apple Music 登录令牌…");
        using var validator = new AppleMusicCatalogLyricsProvider(tokenStore: _appleMusicTokenStore);
        if (!await validator.ValidateAuthorizationAsync(result.Token))
        {
            await _settingsWindow.ShowMessageAsync(
                "授权失败",
                "media-user-token 验证失败，请确认复制的是完整值。");
            return;
        }

        _appleMusicTokenStore.Save(result.Token);
        _settingsWindow.SetAuthorizationState(true);
        await RefreshFromProvidersAsync();
    }

    private void Root_OnPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (!_isLocked)
        {
            ShowToolbar();
        }
    }

    private void Root_OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (!_isLocked)
        {
            HideToolbar();
        }
    }

    private void ShowToolbar()
    {
        HoverBackground.Opacity = 1;
        ToolbarPanel.Opacity = 1;
        ToolbarPanel.IsHitTestVisible = true;
        LeftResizeRegion.Visibility = Visibility.Visible;
        RightResizeRegion.Visibility = Visibility.Visible;
    }

    private void HideToolbar()
    {
        HoverBackground.Opacity = 0;
        ToolbarPanel.Opacity = 0;
        ToolbarPanel.IsHitTestVisible = false;
        LeftResizeRegion.Visibility = Visibility.Collapsed;
        RightResizeRegion.Visibility = Visibility.Collapsed;
    }

    private void Root_OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_isLocked || HasButtonAncestor(e.OriginalSource as DependencyObject))
        {
            return;
        }

        ReleaseCapture();
        SendMessage(_hwnd, WmNcLButtonDown, new IntPtr(HtCaption), IntPtr.Zero);
        e.Handled = true;
    }

    private static bool HasButtonAncestor(DependencyObject? source)
    {
        for (var current = source; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is Button)
            {
                return true;
            }
        }

        return false;
    }

    private void LeftResizeRegion_OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        BeginResize(HtLeft);
        e.Handled = true;
    }

    private void RightResizeRegion_OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        BeginResize(HtRight);
        e.Handled = true;
    }

    private void BeginResize(int hitTest)
    {
        ReleaseCapture();
        SendMessage(_hwnd, WmNcLButtonDown, new IntPtr(hitTest), IntPtr.Zero);
    }

    private void LockButton_OnClick(object sender, RoutedEventArgs e)
    {
        _isLocked = true;
        HideToolbar();
        UnlockButton.Visibility = Visibility.Collapsed;
        SetClickThroughStyle(true);
        _lockedHoverTimer.Start();
    }

    private void UnlockButton_OnClick(object sender, RoutedEventArgs e)
    {
        _isLocked = false;
        _lockedHoverTimer.Stop();
        UnlockButton.Visibility = Visibility.Collapsed;
        SetClickThroughStyle(false);
    }

    private void UpdateLockedHover()
    {
        if (!_isLocked || !_isWindowVisible || !GetCursorPos(out var cursor)
            || !GetWindowRect(_hwnd, out var windowRect))
        {
            UnlockButton.Visibility = Visibility.Collapsed;
            return;
        }

        var insideWindow = cursor.X >= windowRect.Left && cursor.X < windowRect.Right
            && cursor.Y >= windowRect.Top && cursor.Y < windowRect.Bottom;
        UnlockButton.Visibility = insideWindow ? Visibility.Visible : Visibility.Collapsed;
        if (!insideWindow)
        {
            SetClickThroughStyle(true);
            return;
        }

        var relative = UnlockButton.TransformToVisual(Root).TransformPoint(new Point(0, 0));
        var left = windowRect.Left + (int)Math.Round(relative.X * _dpiScale);
        var top = windowRect.Top + (int)Math.Round(relative.Y * _dpiScale);
        var right = left + (int)Math.Round(UnlockButton.ActualWidth * _dpiScale);
        var bottom = top + (int)Math.Round(UnlockButton.ActualHeight * _dpiScale);
        var insideUnlock = cursor.X >= left && cursor.X < right
            && cursor.Y >= top && cursor.Y < bottom;
        SetClickThroughStyle(!insideUnlock);
    }

    private void SetClickThroughStyle(bool enabled)
    {
        if (_hwnd == IntPtr.Zero || enabled == _clickThroughEnabled)
        {
            return;
        }

        var style = GetWindowLongPtr(_hwnd, GwlExStyle).ToInt64();
        style = enabled
            ? style | WsExTransparent | WsExLayered
            : style & ~WsExTransparent;
        SetWindowLongPtr(_hwnd, GwlExStyle, new IntPtr(style));
        _clickThroughEnabled = enabled;
    }

    private void HideButton_OnClick(object sender, RoutedEventArgs e) => HideWindow();

    private void ToggleVisibility()
    {
        if (_isWindowVisible)
        {
            HideWindow();
        }
        else
        {
            ShowWindow();
        }
    }

    private void HideWindow()
    {
        ShowWindow(_hwnd, SwHide);
        _isWindowVisible = false;
        UnlockButton.Visibility = Visibility.Collapsed;
    }

    private void ShowWindow()
    {
        ShowWindow(_hwnd, SwShowNoActivate);
        _isWindowVisible = true;
    }

    private void TrayExit_OnClick(object sender, RoutedEventArgs e) => ExitApplication();

    private void ExitApplication()
    {
        if (_exitRequested)
        {
            return;
        }

        _exitRequested = true;
        _candidateWindow?.Close();
        _settingsWindow?.Close();
        DisposeResources();
        Close();
        Application.Current.Exit();
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        if (_exitRequested)
        {
            return;
        }

        _exitRequested = true;
        _candidateWindow?.Close();
        _settingsWindow?.Close();
        DisposeResources();
        Application.Current.Exit();
    }

    private void DisposeResources()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _appearanceStore.Save(_appearance);
        TrayIcon.Dispose();
        _lyricTimer.Stop();
        _lockedHoverTimer.Stop();
        _coordinator.SelectionChanged -= OnSelectionChanged;
        _coordinator.Dispose();
    }

    private double GetOverlayHeightDips()
    {
        var lineSlotHeight = Math.Max(52, _appearance.CurrentFontSize * 1.35);
        return Math.Clamp(53 + lineSlotHeight * 2, 160, 240);
    }

    private void ResizeOverlayForAppearance()
    {
        if (_hwnd == IntPtr.Zero || _dpiScale <= 0)
        {
            return;
        }

        var newHeight = (int)Math.Round(GetOverlayHeightDips() * _dpiScale);
        var currentPosition = AppWindow.Position;
        var currentSize = AppWindow.Size;
        var bottom = currentPosition.Y + currentSize.Height;
        AppWindow.Resize(new SizeInt32(currentSize.Width, newHeight));
        AppWindow.Move(new PointInt32(currentPosition.X, bottom - newHeight));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr newLong);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins(int left, int right, int top, int bottom)
    {
        public int Left = left;
        public int Right = right;
        public int Top = top;
        public int Bottom = bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private sealed record LyricsDisplayEntry(TimeSpan Start, string Text);
}
