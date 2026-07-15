using System.Runtime.InteropServices;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using AppleMusicDesktopLyrics.Core.Models;
using AppleMusicDesktopLyrics.Core.Services;
using Forms = System.Windows.Forms;

namespace AppleMusicDesktopLyrics.App;

public partial class MainWindow : Window
{
    private const int GwlExStyle = -20;
    private const long WsExTransparent = 0x20;
    private const long WsExLayered = 0x80000;

    private readonly LyricsCoordinator _coordinator = new();
    private readonly DispatcherTimer _lyricTimer;
    private readonly Forms.NotifyIcon _trayIcon;
    private readonly Forms.ToolStripMenuItem _clickThroughItem;
    private CandidateWindow? _candidateWindow;
    private int _displayedLyricIndex = int.MinValue;
    private int _transitionVersion;
    private bool _isLineTransitioning;
    private bool _disposed;
    private bool _exitRequested;

    public MainWindow()
    {
        InitializeComponent();

        _lyricTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(100)
        };
        _lyricTimer.Tick += (_, _) => UpdateCurrentLine();

        var trayMenu = new Forms.ContextMenuStrip();
        trayMenu.Items.Add("显示 / 隐藏", null, (_, _) => Dispatcher.Invoke(ToggleVisibility));
        trayMenu.Items.Add("切换歌词…", null, (_, _) => Dispatcher.Invoke(OpenCandidateWindow));
        trayMenu.Items.Add("恢复自动匹配", null, async (_, _) => await ResetToAutomaticAsync());
        var timingMenu = new Forms.ToolStripMenuItem("歌词时间");
        timingMenu.DropDownItems.Add("歌词提前 0.5 秒", null,
            async (_, _) => await AdjustOffsetAsync(TimeSpan.FromMilliseconds(500)));
        timingMenu.DropDownItems.Add("歌词延后 0.5 秒", null,
            async (_, _) => await AdjustOffsetAsync(TimeSpan.FromMilliseconds(-500)));
        timingMenu.DropDownItems.Add("重置时间偏移", null,
            async (_, _) => await ResetOffsetAsync());
        trayMenu.Items.Add(timingMenu);
        trayMenu.Items.Add(new Forms.ToolStripSeparator());
        _clickThroughItem = new Forms.ToolStripMenuItem("鼠标穿透")
        {
            CheckOnClick = true
        };
        _clickThroughItem.CheckedChanged += (_, _) =>
            Dispatcher.Invoke(() => SetClickThrough(_clickThroughItem.Checked));
        trayMenu.Items.Add(_clickThroughItem);
        trayMenu.Items.Add("退出", null, (_, _) => Dispatcher.Invoke(ExitApplication));

        _trayIcon = new Forms.NotifyIcon
        {
            Text = "Apple Music 桌面歌词",
            Icon = System.Drawing.SystemIcons.Information,
            ContextMenuStrip = trayMenu,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => Dispatcher.Invoke(ToggleVisibility);

        Loaded += OnLoaded;
        Closing += OnClosing;
        Closed += OnClosed;
        _coordinator.SelectionChanged += OnSelectionChanged;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        PositionAtBottomCenter();
        CurrentLyricText.Text = "正在连接 Apple Music…";
        try
        {
            await _coordinator.InitializeAsync();
            if (_coordinator.CurrentSelection is null)
            {
                CurrentLyricText.Text = "请先在 Apple Music 中播放一首歌";
            }

            _lyricTimer.Start();
        }
        catch (Exception exception)
        {
            CurrentLyricText.Text = $"连接失败：{exception.Message}";
        }
    }

    private void OnSelectionChanged(object? sender, LyricsSelection selection)
    {
        Dispatcher.Invoke(() => ApplySelection(selection));
    }

    private void ApplySelection(LyricsSelection selection)
    {
        CancelLineTransition();
        _displayedLyricIndex = int.MinValue;
        Title = $"{selection.Track.Title} — {selection.Track.Artist}" +
            (selection.Selected is null
                ? string.Empty
                : $" · {selection.Selected.ProviderDisplayName}");
        ChooseButton.IsEnabled = selection.Candidates.Count > 0;
        var effectiveOffset = _coordinator.DefaultPlaybackOffset + selection.PlaybackOffset;
        DelayButton.ToolTip =
            $"歌词延后 0.5 秒（当前 {effectiveOffset.TotalSeconds:+0.0;-0.0;0.0}s）";
        AdvanceButton.ToolTip =
            $"歌词提前 0.5 秒（当前 {effectiveOffset.TotalSeconds:+0.0;-0.0;0.0}s）";
        if (!string.IsNullOrWhiteSpace(selection.StatusMessage))
        {
            CurrentLyricText.Text = selection.StatusMessage;
            CurrentLyricText.Progress = 1;
            NextLyricText.Text = string.Empty;
            NextLyricText.Progress = 0;
        }
        else
        {
            UpdateCurrentLine();
        }

        _candidateWindow?.Refresh(selection);
    }

    private void UpdateCurrentLine()
    {
        PlayPauseButton.Content = _coordinator.Playback.IsPlaying
            ? "\uE769"
            : "\uE768";
        var selection = _coordinator.CurrentSelection;
        if (selection is null || selection.Lines.Count == 0)
        {
            return;
        }

        var position = _coordinator.GetLyricsPosition();
        var index = _coordinator.Parser.FindCurrentLine(selection.Lines, position);
        if (_isLineTransitioning)
        {
            return;
        }

        if (_displayedLyricIndex != int.MinValue && index != _displayedLyricIndex)
        {
            AnimateLineTransition(selection, index);
            return;
        }

        ApplyLine(selection, position, index);
    }

    private void ApplyLine(LyricsSelection selection, TimeSpan position, int index)
    {
        _displayedLyricIndex = index;
        if (index < 0)
        {
            CurrentLyricText.Text = "♪";
            CurrentLyricText.Progress = 0;
            NextLyricText.Text = selection.Lines[0].Text;
            NextLyricText.Progress = 0;
            return;
        }

        CurrentLyricText.Text = selection.Lines[index].Text;
        var lineStart = selection.Lines[index].Start;
        var lineEnd = index + 1 < selection.Lines.Count
            ? selection.Lines[index + 1].Start
            : selection.Track.Duration;
        var lineDuration = lineEnd - lineStart;
        CurrentLyricText.Progress = lineDuration > TimeSpan.Zero
            ? Math.Clamp((position - lineStart).TotalMilliseconds
                / lineDuration.TotalMilliseconds, 0, 1)
            : 1;
        NextLyricText.Text = index + 1 < selection.Lines.Count
            ? selection.Lines[index + 1].Text
            : string.Empty;
        NextLyricText.Progress = 0;
    }

    private void AnimateLineTransition(LyricsSelection selection, int targetIndex)
    {
        _isLineTransitioning = true;
        _displayedLyricIndex = targetIndex;
        var version = ++_transitionVersion;
        var duration = new Duration(TimeSpan.FromMilliseconds(280));
        var easing = new QuadraticEase { EasingMode = EasingMode.EaseOut };

        CurrentLyricTransform.BeginAnimation(
            System.Windows.Media.TranslateTransform.YProperty,
            new DoubleAnimation(0, -30, duration) { EasingFunction = easing });
        CurrentLyricText.BeginAnimation(
            OpacityProperty,
            new DoubleAnimation(1, 0, duration) { EasingFunction = easing });

        NextLyricTransform.BeginAnimation(
            System.Windows.Media.TranslateTransform.YProperty,
            new DoubleAnimation(0, -46, duration) { EasingFunction = easing });
        NextLyricText.BeginAnimation(
            OpacityProperty,
            new DoubleAnimation(0.78, 1, duration) { EasingFunction = easing });
        var growAnimation = new DoubleAnimation(18, 32, duration)
        {
            EasingFunction = easing
        };
        growAnimation.Completed += (_, _) =>
        {
            if (version != _transitionVersion)
            {
                return;
            }

            ClearLineAnimations();
            _isLineTransitioning = false;
            var current = _coordinator.CurrentSelection;
            if (current is null || !string.Equals(
                    current.Fingerprint,
                    selection.Fingerprint,
                    StringComparison.Ordinal))
            {
                return;
            }

            ApplyLine(current, _coordinator.GetLyricsPosition(), targetIndex);
        };
        NextLyricText.BeginAnimation(KaraokeTextControl.FontSizeProperty, growAnimation);
    }

    private void CancelLineTransition()
    {
        _transitionVersion++;
        _isLineTransitioning = false;
        ClearLineAnimations();
    }

    private void ClearLineAnimations()
    {
        CurrentLyricTransform.BeginAnimation(
            System.Windows.Media.TranslateTransform.YProperty,
            null);
        NextLyricTransform.BeginAnimation(
            System.Windows.Media.TranslateTransform.YProperty,
            null);
        CurrentLyricText.BeginAnimation(OpacityProperty, null);
        NextLyricText.BeginAnimation(OpacityProperty, null);
        NextLyricText.BeginAnimation(KaraokeTextControl.FontSizeProperty, null);
        CurrentLyricTransform.Y = 0;
        NextLyricTransform.Y = 0;
        CurrentLyricText.Opacity = 1;
        NextLyricText.Opacity = 0.78;
        NextLyricText.FontSize = 18;
    }

    private void ChooseButton_OnClick(object sender, RoutedEventArgs e) => OpenCandidateWindow();

    private async void DelayButton_OnClick(object sender, RoutedEventArgs e) =>
        await AdjustOffsetAsync(TimeSpan.FromMilliseconds(-500));

    private async void AdvanceButton_OnClick(object sender, RoutedEventArgs e) =>
        await AdjustOffsetAsync(TimeSpan.FromMilliseconds(500));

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
            CurrentLyricText.Text = $"播放控制失败：{exception.Message}";
            CurrentLyricText.Progress = 1;
            NextLyricText.Text = string.Empty;
        }
    }

    private async Task AdjustOffsetAsync(TimeSpan delta)
    {
        try
        {
            await _coordinator.AdjustPlaybackOffsetAsync(delta);
        }
        catch (Exception exception)
        {
            Dispatcher.Invoke(() => CurrentLyricText.Text = $"调整失败：{exception.Message}");
        }
    }

    private async Task ResetOffsetAsync()
    {
        try
        {
            await _coordinator.ResetPlaybackOffsetAsync();
        }
        catch (Exception exception)
        {
            Dispatcher.Invoke(() => CurrentLyricText.Text = $"重置失败：{exception.Message}");
        }
    }

    private void OpenCandidateWindow()
    {
        var selection = _coordinator.CurrentSelection;
        if (selection is null)
        {
            return;
        }

        if (_candidateWindow is null)
        {
            _candidateWindow = new CandidateWindow(_coordinator, selection)
            {
                Owner = this
            };
            _candidateWindow.Closed += (_, _) => _candidateWindow = null;
        }
        else
        {
            _candidateWindow.Refresh(selection);
        }

        _candidateWindow.Show();
        _candidateWindow.Activate();
    }

    private async Task ResetToAutomaticAsync()
    {
        try
        {
            await _coordinator.ResetToAutomaticAsync();
        }
        catch (Exception exception)
        {
            Dispatcher.Invoke(() => CurrentLyricText.Text = $"恢复失败：{exception.Message}");
        }
    }

    private void ToggleVisibility()
    {
        if (IsVisible)
        {
            Hide();
        }
        else
        {
            Show();
            Activate();
            PositionAtBottomCenter();
        }
    }

    private void PositionAtBottomCenter()
    {
        var workArea = SystemParameters.WorkArea;
        Left = workArea.Left + (workArea.Width - ActualWidth) / 2;
        Top = workArea.Bottom - ActualHeight - 38;
    }

    private void Window_OnMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_clickThroughItem.Checked)
        {
            HoverBackground.Opacity = 1;
            ToolbarPanel.Opacity = 1;
        }
    }

    private void Window_OnMouseLeave(object sender, System.Windows.Input.MouseEventArgs e) => HideToolbar();

    private void HideToolbar()
    {
        HoverBackground.Opacity = 0;
        ToolbarPanel.Opacity = 0;
    }

    private void OverlayRoot_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed
            && e.OriginalSource is not System.Windows.Controls.Button)
        {
            DragMove();
        }
    }

    private void LockButton_OnClick(object sender, RoutedEventArgs e)
    {
        HideToolbar();
        _clickThroughItem.Checked = true;
    }

    private void HideButton_OnClick(object sender, RoutedEventArgs e) => Hide();

    private void SetClickThrough(bool enabled)
    {
        if (enabled)
        {
            HideToolbar();
        }

        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        var style = GetWindowLongPtr(handle, GwlExStyle).ToInt64();
        style = enabled
            ? style | WsExTransparent | WsExLayered
            : style & ~WsExTransparent;
        SetWindowLongPtr(handle, GwlExStyle, new IntPtr(style));
    }

    private void ExitApplication()
    {
        _exitRequested = true;
        DisposeResources();
        System.Windows.Application.Current.Shutdown();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_exitRequested)
        {
            return;
        }

        e.Cancel = true;
        Hide();
    }

    private void OnClosed(object? sender, EventArgs e) => DisposeResources();

    private void DisposeResources()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _lyricTimer.Stop();
        _coordinator.SelectionChanged -= OnSelectionChanged;
        _coordinator.Dispose();
        _trayIcon.Visible = false;
        _trayIcon.Dispose();
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr newLong);
}
