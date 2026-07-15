using System.Runtime.InteropServices;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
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
    private static readonly TimeSpan InterludeThreshold = TimeSpan.FromSeconds(5);

    private readonly LyricsCoordinator _coordinator = new();
    private readonly DispatcherTimer _lyricTimer;
    private readonly Forms.NotifyIcon _trayIcon;
    private readonly Forms.ToolStripMenuItem _clickThroughItem;
    private readonly List<LyricsDisplayEntry> _displayEntries = [];
    private CandidateWindow? _candidateWindow;
    private int _displayedLyricIndex = int.MinValue;
    private bool _disposed;
    private bool _exitRequested;

    public MainWindow()
    {
        InitializeComponent();

        _lyricTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(50)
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
        LyricsViewport.ShowMessage("正在连接 Apple Music…");
        try
        {
            await _coordinator.InitializeAsync();
            if (_coordinator.CurrentSelection is null)
            {
                LyricsViewport.ShowMessage("请先在 Apple Music 中播放一首歌");
            }

            _lyricTimer.Start();
        }
        catch (Exception exception)
        {
            LyricsViewport.ShowMessage($"连接失败：{exception.Message}");
        }
    }

    private void OnSelectionChanged(object? sender, LyricsSelection selection)
    {
        Dispatcher.Invoke(() => ApplySelection(selection));
    }

    private void ApplySelection(LyricsSelection selection)
    {
        _displayedLyricIndex = int.MinValue;
        _displayEntries.Clear();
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
        PlayPauseButton.Content = _coordinator.Playback.IsPlaying
            ? "\uE769"
            : "\uE768";
        var selection = _coordinator.CurrentSelection;
        if (selection is null || selection.Lines.Count == 0 || _displayEntries.Count == 0)
        {
            return;
        }

        var position = _coordinator.GetLyricsPosition();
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
            LyricsViewport.ShowMessage($"播放控制失败：{exception.Message}");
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
            Dispatcher.Invoke(() =>
                LyricsViewport.ShowMessage($"调整失败：{exception.Message}"));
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
            Dispatcher.Invoke(() =>
                LyricsViewport.ShowMessage($"重置失败：{exception.Message}"));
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
            Dispatcher.Invoke(() =>
                LyricsViewport.ShowMessage($"恢复失败：{exception.Message}"));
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

    private sealed record LyricsDisplayEntry(TimeSpan Start, string Text);
}
