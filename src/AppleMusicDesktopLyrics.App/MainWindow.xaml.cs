using System.Diagnostics;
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
    private const int WmHotkey = 0x0312;
    private const int ShowLyricsHotkeyId = 0x4C59;
    private const double ToolbarHeight = 40;

    private readonly LyricsCoordinator _coordinator = new(
        new AppleMusicPlaybackSource(new AppleMusicProgressPositionObserver(),
            new AppleMusicAudioActivityObserver()));
    private readonly AppleMusicMediaUserTokenStore _appleMusicTokenStore = new();
    private readonly LyricsAppearanceSettingsStore _appearanceStore = new();
    private readonly OverlayPlacementStore _placementStore = new();
    private readonly AutostartRegistration _autostart = new();
    private readonly LyricsLanguageService _lyricsLanguageService = new();
    private readonly JapaneseFuriganaService _furiganaService = new();
    private readonly DispatcherTimer _lyricTimer;
    private readonly DispatcherTimer _lockedHoverTimer;
    private readonly System.Drawing.Icon _appIcon;
    private readonly Forms.NotifyIcon _trayIcon;
    private readonly List<LyricsDisplayEntry> _displayEntries = [];
    private CandidateWindow? _candidateWindow;
    private SettingsWindow? _settingsWindow;
    private TrayMenuWindow? _trayMenuWindow;
    private LyricsAppearanceSettings _appearance = new();
    // What the two lyric rows show over time (see LyricsStaging).
    private IReadOnlyList<LyricsStage> _stages = [];
    private int _displayedStage = int.MinValue;
    private bool _isLocked;
    private bool _clickThroughEnabled;
    private bool _disposed;
    private bool _exitRequested;
    private long _lastDiagnosticsSampleTimestamp;
    private int _visualSyncPhase = -1;
    private TimeSpan? _lastLyricsPosition;
    private HwndSource? _windowSource;
    private GlobalHotkeyGesture? _registeredShowLyricsHotkey;
    private string? _showLyricsHotkeyError;
    private bool _hasJapaneseLyrics;
    private DispatcherTimer? _transientMessageTimer;
    private DispatcherTimer? _saveAppearanceTimer;
    private bool? _shownPlayingState;
    private long _selectionVersion;
    private OverlayPlacement? _placement;
    // Started with Windows: hidden until a song plays or the user shows it.
    private bool _waitsForMusic;

    public MainWindow(bool startInBackground = false)
    {
        _waitsForMusic = startInBackground;
        PlaybackDiagnostics.StartFromEnvironment();
        PlaybackDiagnostics.Write("app.start", new { frontend = "wpf" });
        InitializeComponent();
        LyricsViewport.PlaybackPositionSource = _coordinator.GetLyricsPosition;
        _appearance = _appearanceStore.Load();
        Width = _appearance.OverlayWidth;
        _placement = _placementStore.Load();
        ApplyLyricsAppearance(false);
        if (_waitsForMusic)
        {
            // The window has to be shown once to load; keep that invisible.
            Opacity = 0;
            ShowActivated = false;
        }

        _lyricTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        _lyricTimer.Tick += (_, _) => UpdateCurrentLine();

        _lockedHoverTimer = new DispatcherTimer(DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(50)
        };
        _lockedHoverTimer.Tick += (_, _) => UpdateLockedHover();

        _appIcon = LoadApplicationIcon();
        _trayIcon = new Forms.NotifyIcon
        {
            Text = "Apple Music 桌面歌词",
            Icon = _appIcon,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => Dispatcher.Invoke(ToggleVisibility);
        _trayIcon.MouseUp += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Right)
            {
                Dispatcher.Invoke(OpenTrayMenu);
            }
        };

        Loaded += OnLoaded;
        SourceInitialized += OnSourceInitialized;
        Closing += OnClosing;
        Closed += OnClosed;
        IsVisibleChanged += OnOverlayVisibilityChanged;
        _coordinator.SelectionChanged += OnSelectionChanged;
        if (_coordinator.AppleMusic is { } appleMusic)
        {
            appleMusic.AuthorizationRejected += OnAppleMusicAuthorizationRejected;
        }

        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        _trayIcon.BalloonTipClicked += (_, _) => Dispatcher.BeginInvoke(OpenAppleMusicAuthorization);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        RestorePosition();
        if (_waitsForMusic)
        {
            Hide();
            Opacity = 1;
        }

        if (PlaybackDiagnostics.Enabled)
        {
            VisualSyncMarker.Visibility = Visibility.Visible;
            System.Windows.Media.CompositionTarget.Rendering += OnVisualTestRendering;
            _ = Dispatcher.BeginInvoke(LogVisualBounds, DispatcherPriority.Loaded);
        }

        if (_appearance.FuriganaEnabled)
        {
            // Kuromoji loads its dictionaries on first use, which would otherwise
            // stall the UI thread when the first Japanese song is shown.
            _ = Task.Run(() => _furiganaService.CreateSegments("日本語の歌詞"));
        }

        LyricsViewport.ShowMessage("正在连接 Apple Music…");
        // Start line updates first. Initialisation can fail or be superseded by a
        // track change, and lyrics published afterwards must still advance.
        if (IsVisible)
        {
            _lyricTimer.Start();
        }

        try
        {
            await _coordinator.InitializeAsync();
            if (_coordinator.CurrentSelection is null)
            {
                LyricsViewport.ShowMessage("请先在 Apple Music 中播放一首歌");
            }
        }
        catch (Exception exception)
        {
            LyricsViewport.ShowMessage($"连接失败：{exception.Message}");
        }
    }

    private void OnVisualTestRendering(object? sender, EventArgs e)
    {
        var timestamp = Stopwatch.GetTimestamp();
        var phase = (int)(timestamp / Math.Max(1, Stopwatch.Frequency / 4) & 7);
        if (phase == _visualSyncPhase)
        {
            return;
        }

        _visualSyncPhase = phase;
        VisualSyncMarker.Background = phase switch
        {
            0 => System.Windows.Media.Brushes.Red,
            1 => System.Windows.Media.Brushes.Lime,
            2 => System.Windows.Media.Brushes.Blue,
            3 => System.Windows.Media.Brushes.Cyan,
            4 => System.Windows.Media.Brushes.Magenta,
            5 => System.Windows.Media.Brushes.Yellow,
            6 => System.Windows.Media.Brushes.White,
            _ => System.Windows.Media.Brushes.Orange
        };
        PlaybackDiagnostics.Write("ui.visual-sync", new { phase });
    }

    private void LogVisualBounds()
    {
        if (!PlaybackDiagnostics.Enabled || !IsVisible)
        {
            return;
        }

        var viewportTopLeft = LyricsViewport.PointToScreen(new System.Windows.Point(0, 0));
        var viewportBottomRight = LyricsViewport.PointToScreen(
            new System.Windows.Point(LyricsViewport.ActualWidth, LyricsViewport.ActualHeight));
        var markerTopLeft = VisualSyncMarker.PointToScreen(new System.Windows.Point(0, 0));
        var markerBottomRight = VisualSyncMarker.PointToScreen(
            new System.Windows.Point(VisualSyncMarker.ActualWidth, VisualSyncMarker.ActualHeight));
        PlaybackDiagnostics.Write("ui.visual-bounds", new
        {
            viewport = new
            {
                left = viewportTopLeft.X,
                top = viewportTopLeft.Y,
                right = viewportBottomRight.X,
                bottom = viewportBottomRight.Y
            },
            marker = new
            {
                left = markerTopLeft.X,
                top = markerTopLeft.Y,
                right = markerBottomRight.X,
                bottom = markerBottomRight.Y
            }
        });
    }

    private void OnSelectionChanged(object? sender, LyricsSelection selection)
    {
        // Queue instead of blocking the publishing thread on UI work. When
        // several selections queue up (rapid track changes), apply the newest.
        var version = Interlocked.Increment(ref _selectionVersion);
        Dispatcher.BeginInvoke(() =>
        {
            if (!_disposed && version == Volatile.Read(ref _selectionVersion))
            {
                ApplySelection(selection);
            }
        });
    }

    private void ApplySelection(LyricsSelection selection)
    {
        if (_waitsForMusic && _coordinator.Playback.CurrentTrack is not null)
        {
            ShowOverlay(activate: false);
        }

        // A newer selection replaces any pending transient notice.
        _transientMessageTimer?.Stop();
        _transientMessageTimer = null;
        _displayedStage = int.MinValue;
        _lastLyricsPosition = null;
        _displayEntries.Clear();
        _hasJapaneseLyrics = false;
        Title = $"{selection.Track.Title} — {selection.Track.Artist}" +
            (selection.Selected is null
                ? string.Empty
                : $" · {selection.Selected.ProviderDisplayName}");
        // Also without any candidate: the window can search with other details.
        ChooseButton.IsEnabled = selection.Candidates.Count > 0
            || _coordinator.Playback.CurrentTrack is not null;
        if (!string.IsNullOrWhiteSpace(selection.StatusMessage))
        {
            LyricsViewport.ShowMessage(selection.StatusMessage);
        }
        else
        {
            BuildDisplayEntries(selection);
            if (_displayEntries.Count == 0)
            {
                LyricsViewport.ShowMessage("这个歌词版本没有可显示的内容，可在“切换歌词”中换一个");
            }
            else
            {
                ShowDisplayEntries();
                UpdateCurrentLine();
            }
        }

        UpdateFuriganaButtonState();
        UpdateOffsetIndicators();
        // New lines are created with the current appearance; only the height can
        // change (furigana adds space), so avoid re-styling every line here.
        UpdateOverlayHeight(true);
        _candidateWindow?.Refresh(selection);
        PlaybackDiagnostics.Write("lyrics.selection", new
        {
            selection.Track.Title,
            selection.Track.Artist,
            durationMilliseconds = selection.Track.Duration.TotalMilliseconds,
            provider = selection.Selected?.Provider,
            providerId = selection.Selected?.ProviderId,
            lineCount = selection.Lines.Count,
            selection.StatusMessage
        });
    }

    private void UpdateCurrentLine()
    {
        var isPlaying = _coordinator.Playback.IsPlaying;
        if (isPlaying != _shownPlayingState)
        {
            _shownPlayingState = isPlaying;
            PlayPauseButton.Content = isPlaying ? "\uE769" : "\uE768";
        }

        var selection = _coordinator.CurrentSelection;
        if (selection is null || selection.Lines.Count == 0 || _displayEntries.Count == 0)
        {
            return;
        }

        // Start on the lyric timestamp. An independent presentation lead would
        // make an otherwise correct playback clock switch the visible line early.
        var lyricsPosition = _coordinator.GetLyricsPosition();
        var previousLyricsPosition = _lastLyricsPosition;
        _lastLyricsPosition = lyricsPosition;
        var position = lyricsPosition;
        var stageIndex = LyricsStaging.Find(_stages, position);
        var stage = _stages[stageIndex];
        var now = Stopwatch.GetTimestamp();
        if (PlaybackDiagnostics.Enabled
            && (_lastDiagnosticsSampleTimestamp == 0
                || Stopwatch.GetElapsedTime(_lastDiagnosticsSampleTimestamp, now)
                    >= TimeSpan.FromMilliseconds(100)))
        {
            _lastDiagnosticsSampleTimestamp = now;
            PlaybackDiagnostics.Write("ui.clock-sample", new
            {
                isPlaying = _coordinator.Playback.IsPlaying,
                lyricsPositionMilliseconds = lyricsPosition.TotalMilliseconds,
                animationPositionMilliseconds = position.TotalMilliseconds,
                resolvedIndex = stage.Top,
                resolvedStage = stageIndex,
                displayedStage = _displayedStage,
                resolvedLineStartMilliseconds = _displayEntries[stage.Top].Start.TotalMilliseconds
            });
        }

        if (stageIndex == _displayedStage)
        {
            LyricsViewport.UpdatePlayback(lyricsPosition, isPlaying);
            return;
        }

        var positionDelta = previousLyricsPosition is null
            ? TimeSpan.Zero
            : lyricsPosition - previousLyricsPosition.Value;
        var isTimelineDiscontinuity = previousLyricsPosition is not null
            && positionDelta.Duration() >= TimeSpan.FromSeconds(1.5);
        var shouldAnimate = _displayedStage != int.MinValue
            && !isTimelineDiscontinuity
            && Math.Abs(stageIndex - _displayedStage) == 1;
        PlaybackDiagnostics.Write("ui.line-change", new
        {
            previousStage = _displayedStage,
            stage = stageIndex,
            index = stage.Top,
            lowerIndex = stage.Bottom,
            lowerIsSung = stage.BottomIsSung,
            lyricsPositionMilliseconds = lyricsPosition.TotalMilliseconds,
            animationPositionMilliseconds = position.TotalMilliseconds,
            lineStartMilliseconds = _displayEntries[stage.Top].Start.TotalMilliseconds,
            positionDeltaMilliseconds = positionDelta.TotalMilliseconds,
            isTimelineDiscontinuity,
            animate = shouldAnimate
        });
        LyricsViewport.ShowStage(stage, shouldAnimate);
        _displayedStage = stageIndex;
        LyricsViewport.UpdatePlayback(lyricsPosition, isPlaying);
    }

    private void ShowDisplayEntries() =>
        LyricsViewport.SetLines(_displayEntries.Select(entry =>
            new LyricsDisplayLine(
                entry.Text,
                entry.Language,
                entry.FuriganaSegments,
                entry.Words)
            {
                Interlude = entry is { IsInterlude: true, End: { } end }
                    ? (entry.Start, end)
                    : null
            }));

    private void BuildDisplayEntries(LyricsSelection selection)
    {
        if (selection.Lines.Count == 0)
        {
            return;
        }

        var languageProfile = _lyricsLanguageService.Analyze(selection.Lines);
        _hasJapaneseLyrics = languageProfile.OverallLanguage == LyricsLanguage.Japanese
            || languageProfile.LineLanguages.Contains(LyricsLanguage.Japanese);
        var interludeLanguage = LyricsLanguageService.ResolveDisplayLanguage(
            languageProfile.OverallLanguage,
            _appearance.ChineseConversionMode);
        var firstStart = selection.Lines[0].Start;
        if (firstStart > TimeSpan.Zero)
        {
            _displayEntries.Add(new LyricsDisplayEntry(
                TimeSpan.Zero,
                firstStart >= InterludeMotion.MinimumDuration ? string.Empty : "♪",
                interludeLanguage,
                End: firstStart,
                IsInterlude: firstStart >= InterludeMotion.MinimumDuration));
        }

        var sungUntil = TimeSpan.Zero;
        for (var index = 0; index < selection.Lines.Count; index++)
        {
            var line = selection.Lines[index];
            var detectedLanguage = languageProfile.LineLanguages[index];
            var displayLanguage = LyricsLanguageService.ResolveDisplayLanguage(
                detectedLanguage,
                _appearance.ChineseConversionMode);
            var displayText = _lyricsLanguageService.ConvertForDisplay(
                line.Text,
                detectedLanguage,
                _appearance.ChineseConversionMode);
            IReadOnlyList<FuriganaSegment>? furiganaSegments = null;
            if (_appearance.FuriganaEnabled
                && displayLanguage == LyricsLanguage.Japanese)
            {
                var generated = _furiganaService.CreateSegments(
                    displayText,
                    displayText.Length == line.Text.Length ? line.Readings : null);
                if (generated.Any(segment => segment.HasReading))
                {
                    furiganaSegments = generated;
                }
            }

            // Word ranges index the source text. Display conversion that changes
            // the length (some phrase conversions) falls back to whole-line
            // highlighting for that line.
            var words = _appearance.WordByWordEnabled
                && line.Words is { Count: > 0 }
                && displayText.Length == line.Text.Length
                    ? LyricWordSplitter.Split(line.Text, line.Words)
                    : null;
            _displayEntries.Add(new LyricsDisplayEntry(
                line.Start,
                displayText,
                displayLanguage,
                furiganaSegments,
                words,
                line.End,
                line.Singer));

            var nextStart = index + 1 < selection.Lines.Count
                ? selection.Lines[index + 1].Start
                : selection.Track.Duration;
            // Another voice can still be singing an earlier line.
            var lineEnd = line.End ?? nextStart;
            sungUntil = lineEnd > sungUntil ? lineEnd : sungUntil;
            if (nextStart - sungUntil >= InterludeMotion.MinimumDuration)
            {
                _displayEntries.Add(new LyricsDisplayEntry(
                    sungUntil,
                    string.Empty,
                    interludeLanguage,
                    End: nextStart,
                    IsInterlude: true));
            }
        }

        _stages = LyricsStaging.Build(_displayEntries
            .Select(entry => new StagedLine(entry.Start, entry.End, entry.Singer))
            .ToArray());
        if (PlaybackDiagnostics.Enabled)
        {
            PlaybackDiagnostics.Write("lyrics.language", new
            {
                overallLanguage = languageProfile.OverallLanguage.ToString(),
                conversionMode = _appearance.ChineseConversionMode.ToString(),
                lineLanguages = languageProfile.LineLanguages
                    .GroupBy(language => language)
                    .ToDictionary(group => group.Key.ToString(), group => group.Count())
            });
        }
    }

    private void ChooseButton_OnClick(object sender, RoutedEventArgs e) => OpenCandidateWindow();

    private void FuriganaButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (!_hasJapaneseLyrics)
        {
            return;
        }

        _appearance = (_appearance with
        {
            FuriganaEnabled = !_appearance.FuriganaEnabled
        }).Normalize();
        RebuildDisplayedLyrics();
        ApplyLyricsAppearance(true);
        UpdateFuriganaButtonState();
        _settingsWindow?.UpdateFuriganaEnabled(_appearance.FuriganaEnabled);
        _appearanceStore.Save(_appearance);
    }

    private void UpdateFuriganaButtonState()
    {
        FuriganaButton.IsEnabled = _hasJapaneseLyrics;
        FuriganaButton.ToolTip = !_hasJapaneseLyrics
            ? "仅在日语歌词中可用"
            : _appearance.FuriganaEnabled
                ? "隐藏振假名"
                : "显示振假名";
        FuriganaButton.SetResourceReference(
            System.Windows.Controls.Control.ForegroundProperty,
            _hasJapaneseLyrics && _appearance.FuriganaEnabled
                ? "AppleAccentBrush"
                : "AppleOverlayToolbarTextBrush");
    }

    private async void PreviousButton_OnClick(object sender, RoutedEventArgs e) =>
        await RunPlaybackCommandAsync(_coordinator.Playback.SkipPreviousAsync);

    private async void PlayPauseButton_OnClick(object sender, RoutedEventArgs e) =>
        await RunPlaybackCommandAsync(_coordinator.Playback.TogglePlayPauseAsync);

    private async void NextButton_OnClick(object sender, RoutedEventArgs e) =>
        await RunPlaybackCommandAsync(_coordinator.Playback.SkipNextAsync);

    private async void DelayButton_OnClick(object sender, RoutedEventArgs e) =>
        await AdjustPlaybackOffsetAsync(TimeSpan.FromMilliseconds(-100));

    private async void AdvanceButton_OnClick(object sender, RoutedEventArgs e) =>
        await AdjustPlaybackOffsetAsync(TimeSpan.FromMilliseconds(100));

    private Task AdjustPlaybackOffsetAsync(TimeSpan delta) =>
        RunOffsetCommandAsync(() => _coordinator.AdjustPlaybackOffsetAsync(delta));

    private async Task RunOffsetCommandAsync(Func<Task> command)
    {
        try
        {
            await command();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            ShowTransientMessage($"调整歌词偏移失败：{exception.Message}");
        }
        catch (OperationCanceledException)
        {
        }

        UpdateOffsetIndicators();
    }

    /// <summary>Shows the offset of the lyric version on screen (toolbar and settings).</summary>
    private void UpdateOffsetIndicators()
    {
        var offset = _coordinator.CurrentSelection?.PlaybackOffset ?? TimeSpan.Zero;
        OffsetIndicator.Text = $"偏移 {offset.TotalSeconds:+0.0;-0.0;0.0}s";
        OffsetIndicator.Visibility = offset == TimeSpan.Zero
            ? Visibility.Collapsed
            : Visibility.Visible;
        _settingsWindow?.UpdatePlaybackOffset(offset);
    }

    private void SettingsButton_OnClick(object sender, RoutedEventArgs e)
        => OpenSettingsWindow();

    private void OpenTrayMenu()
    {
        _trayMenuWindow?.Close();
        var cursor = Forms.Cursor.Position;
        var workArea = Forms.Screen.FromPoint(cursor).WorkingArea;
        _trayMenuWindow = new TrayMenuWindow(
            cursor.X,
            cursor.Y,
            workArea.Left,
            workArea.Top,
            workArea.Right,
            workArea.Bottom);
        _trayMenuWindow.OpenLyricsRequested += ShowLyricsFromTray;
        _trayMenuWindow.SettingsRequested += OpenSettingsWindow;
        _trayMenuWindow.ExitRequested += ExitApplication;
        _trayMenuWindow.Closed += (_, _) => _trayMenuWindow = null;
        _trayMenuWindow.Show();
        _trayMenuWindow.Activate();
    }

    private void ShowLyricsFromTray() => ShowOverlay(activate: true);

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var handle = new WindowInteropHelper(this).Handle;
        _windowSource = HwndSource.FromHwnd(handle);
        _windowSource?.AddHook(WindowMessageHook);
        _showLyricsHotkeyError = TryRegisterShowLyricsHotkey(
            _appearance.ShowLyricsHotkey,
            out var error)
            ? null
            : error;
    }

    private IntPtr WindowMessageHook(
        IntPtr hwnd,
        int message,
        IntPtr wParam,
        IntPtr lParam,
        ref bool handled)
    {
        if (message != WmHotkey || wParam.ToInt32() != ShowLyricsHotkeyId)
        {
            return IntPtr.Zero;
        }

        handled = true;
        if (!IsVisible)
        {
            ShowLyricsFromTray();
        }

        return IntPtr.Zero;
    }

    private bool TryRegisterShowLyricsHotkey(string value, out string? error)
    {
        error = null;
        if (!GlobalHotkeyGesture.TryParse(value, out var gesture))
        {
            error = "快捷键格式无效，请重新设置。";
            return false;
        }

        if (_windowSource is null)
        {
            return true;
        }

        if (_registeredShowLyricsHotkey == gesture)
        {
            return true;
        }

        var previous = _registeredShowLyricsHotkey;
        UnregisterShowLyricsHotkey();
        if (RegisterHotKey(
                _windowSource.Handle,
                ShowLyricsHotkeyId,
                gesture.NativeModifiers,
                gesture.VirtualKey))
        {
            _registeredShowLyricsHotkey = gesture;
            PlaybackDiagnostics.Write("hotkey.registered", new
            {
                gesture = gesture.CanonicalText
            });
            return true;
        }

        var errorCode = Marshal.GetLastWin32Error();
        error = errorCode == 1409
            ? "该快捷键已被其他程序占用，请换一个。"
            : $"快捷键注册失败（系统错误 {errorCode}）。";
        PlaybackDiagnostics.Write("hotkey.registration-failed", new
        {
            gesture = gesture.CanonicalText,
            errorCode
        });

        if (previous is not null
            && RegisterHotKey(
                _windowSource.Handle,
                ShowLyricsHotkeyId,
                previous.Value.NativeModifiers,
                previous.Value.VirtualKey))
        {
            _registeredShowLyricsHotkey = previous;
        }

        return false;
    }

    private void SuspendShowLyricsHotkey() => UnregisterShowLyricsHotkey();

    private void RestoreShowLyricsHotkey()
    {
        if (_registeredShowLyricsHotkey is not null)
        {
            return;
        }

        _showLyricsHotkeyError = TryRegisterShowLyricsHotkey(
            _appearance.ShowLyricsHotkey,
            out var error)
            ? null
            : error;
    }

    private void UnregisterShowLyricsHotkey()
    {
        if (_windowSource is null || _registeredShowLyricsHotkey is null)
        {
            return;
        }

        UnregisterHotKey(_windowSource.Handle, ShowLyricsHotkeyId);
        _registeredShowLyricsHotkey = null;
    }

    private void OpenSettingsWindow()
    {
        if (_settingsWindow is not null)
        {
            _settingsWindow.Activate();
            return;
        }

        var window = new SettingsWindow(_appearance) { Owner = this };
        _settingsWindow = window;
        window.SettingsChanged += settings =>
        {
            var conversionChanged = _appearance.ChineseConversionMode
                != settings.ChineseConversionMode;
            var furiganaChanged = _appearance.FuriganaEnabled
                != settings.FuriganaEnabled;
            var themeChanged = _appearance.ThemeMode != settings.ThemeMode;
            var wordByWordChanged = _appearance.WordByWordEnabled != settings.WordByWordEnabled;
            // The width is changed on the overlay itself, not in this window.
            _appearance = settings.Normalize() with { OverlayWidth = _appearance.OverlayWidth };
            if (themeChanged)
            {
                AppThemeManager.SetMode(_appearance.ThemeMode);
            }

            if (conversionChanged || furiganaChanged || wordByWordChanged)
            {
                RebuildDisplayedLyrics();
            }

            ApplyLyricsAppearance(true);
            UpdateFuriganaButtonState();
            ScheduleAppearanceSave();
        };
        window.OffsetAdjustmentRequested += async delta =>
            await AdjustPlaybackOffsetAsync(delta);
        window.OffsetResetRequested += async () =>
            await RunOffsetCommandAsync(_coordinator.ResetPlaybackOffsetAsync);
        window.SourcesRequested += OpenCandidateWindow;
        window.RestoreAutomaticRequested += async () => await ResetToAutomaticAsync();
        window.RefreshProvidersRequested += async () => await RefreshFromProvidersAsync();
        window.ToggleLyricsRequested += ToggleVisibility;
        window.AuthorizationRequested += OpenAppleMusicAuthorization;
        window.HotkeyCaptureStarted += SuspendShowLyricsHotkey;
        window.HotkeyCaptureCancelled += RestoreShowLyricsHotkey;
        window.ShowLyricsHotkeyChangeRequested += value =>
        {
            if (TryRegisterShowLyricsHotkey(value, out var error))
            {
                _appearance = (_appearance with
                {
                    ShowLyricsHotkey = value
                }).Normalize();
                _appearanceStore.Save(_appearance);
                _showLyricsHotkeyError = null;
                window.UpdateShowLyricsHotkey(_appearance.ShowLyricsHotkey);
                return;
            }

            var registrationError = error;
            RestoreShowLyricsHotkey();
            window.UpdateShowLyricsHotkey(
                _appearance.ShowLyricsHotkey,
                registrationError);
        };
        window.ResetPositionRequested += ResetPosition;
        window.AutostartChangeRequested += SetAutostart;
        window.UpdateAutostart(_autostart.IsEnabled);
        UpdateAuthorizationStatus();
        window.UpdatePlaybackOffset(
            _coordinator.CurrentSelection?.PlaybackOffset ?? TimeSpan.Zero);
        window.UpdateShowLyricsHotkey(
            _appearance.ShowLyricsHotkey,
            _showLyricsHotkeyError);
        window.Closed += (_, _) => _settingsWindow = null;
        window.Show();
    }

    private void RebuildDisplayedLyrics()
    {
        var selection = _coordinator.CurrentSelection;
        if (selection is null
            || selection.Lines.Count == 0
            || !string.IsNullOrWhiteSpace(selection.StatusMessage))
        {
            return;
        }

        _displayedStage = int.MinValue;
        _displayEntries.Clear();
        BuildDisplayEntries(selection);
        ShowDisplayEntries();
        UpdateCurrentLine();
    }

    private async Task RunPlaybackCommandAsync(Func<Task<bool>> command)
    {
        try
        {
            await command();
        }
        catch (Exception exception)
        {
            ShowTransientMessage($"播放控制失败：{exception.Message}");
        }
    }

    /// <summary>
    /// Shows a short notice in place of the lyrics, then restores the current
    /// selection. The viewport's message replaces its line list, so without the
    /// restore a notice would cover the lyrics until the next track.
    /// </summary>
    private void ShowTransientMessage(string message)
    {
        LyricsViewport.ShowMessage(message);
        _transientMessageTimer?.Stop();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!ReferenceEquals(_transientMessageTimer, timer))
            {
                return;
            }

            _transientMessageTimer = null;
            if (!_disposed && _coordinator.CurrentSelection is { } selection)
            {
                ApplySelection(selection);
            }
        };
        _transientMessageTimer = timer;
        timer.Start();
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
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            ShowTransientMessage($"恢复失败：{exception.Message}");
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
            ShowTransientMessage($"重新查询失败：{exception.Message}");
        }
    }

    private async void OpenAppleMusicAuthorization()
    {
        var dialog = new AppleMusicAuthorizationWindow(_appleMusicTokenStore.HasToken);
        if (IsVisible)
        {
            dialog.Owner = this;
        }

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            if (dialog.ClearRequested)
            {
                _appleMusicTokenStore.Clear();
            }
            else if (!string.IsNullOrWhiteSpace(dialog.Token))
            {
                LyricsViewport.ShowMessage("正在验证 Apple Music 登录令牌…");
                using var validator = new AppleMusicCatalogLyricsProvider(
                    tokenStore: _appleMusicTokenStore);
                if (!await validator.ValidateAuthorizationAsync(dialog.Token))
                {
                    ShowTransientMessage(
                        "Apple Music 登录令牌验证失败，请重新复制 media-user-token");
                    return;
                }

                _appleMusicTokenStore.Save(dialog.Token);
            }

            UpdateAuthorizationStatus();
            await RefreshFromProvidersAsync();
        }
        catch (Exception exception)
        {
            ShowTransientMessage($"保存 Apple Music 授权失败：{exception.Message}");
        }
    }

    /// <summary>Shows the overlay when another launch of the app asks for it.</summary>
    public void BringToFront()
    {
        if (_disposed)
        {
            return;
        }

        ShowOverlay(activate: true);
    }

    private void ShowOverlay(bool activate)
    {
        _waitsForMusic = false;
        if (!IsVisible)
        {
            Show();
            RestorePosition();
        }

        if (activate)
        {
            Activate();
        }
    }

    // Raised on the thread of the request that was refused.
    private void OnAppleMusicAuthorizationRejected(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(() =>
        {
            if (_disposed)
            {
                return;
            }

            UpdateAuthorizationStatus();
            _trayIcon.ShowBalloonTip(
                10000,
                "Apple Music 歌词登录已过期",
                "歌词暂时改用其他来源，逐字效果和振假名会受影响。点击这里重新授权。",
                Forms.ToolTipIcon.Warning);
        });

    private void UpdateAuthorizationStatus()
    {
        var isRejected = _coordinator.AppleMusic?.IsAuthorizationRejected == true;
        _settingsWindow?.UpdateAppleMusicAuthorization(
            isRejected
                ? "登录已过期，歌词暂时改用其他来源。请重新授权。"
                : _appleMusicTokenStore.HasToken
                    ? "已授权，优先使用 Apple Music 歌词。"
                    : "未授权。授权后可使用 Apple Music 歌词、逐字效果和准确的振假名。",
            isRejected);
    }

    private void SetAutostart(bool enabled)
    {
        try
        {
            _autostart.SetEnabled(enabled);
        }
        catch (Exception exception) when (exception is System.IO.IOException
            or UnauthorizedAccessException
            or System.Security.SecurityException)
        {
            ShowTransientMessage($"设置开机自启动失败：{exception.Message}");
        }

        _settingsWindow?.UpdateAutostart(_autostart.IsEnabled);
    }

    private void ToggleVisibility()
    {
        if (IsVisible)
        {
            Hide();
        }
        else
        {
            ShowOverlay(activate: true);
        }
    }

    /// <summary>Puts the overlay where the user left it, if that is still on a
    /// screen.</summary>
    private void RestorePosition()
    {
        // The process is system DPI aware, so one factor converts every screen.
        var scale = System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX;
        var workArea = SystemParameters.WorkArea;
        (Left, Top) = OverlayPlacement.Resolve(
            _placement,
            ActualWidth,
            ActualHeight,
            Forms.Screen.AllScreens.Select(screen => new ScreenArea(
                screen.Bounds.Left / scale,
                screen.Bounds.Top / scale,
                screen.Bounds.Right / scale,
                screen.Bounds.Bottom / scale)),
            new ScreenArea(workArea.Left, workArea.Top, workArea.Right, workArea.Bottom));
    }

    private void SavePosition()
    {
        var placement = new OverlayPlacement(Left, Top + ActualHeight);
        if (placement != _placement)
        {
            _placement = placement;
            _placementStore.Save(placement);
        }
    }

    private void ResetPosition()
    {
        _placement = null;
        _placementStore.Save(null);
        if (IsVisible)
        {
            RestorePosition();
        }
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(() =>
        {
            if (!_disposed && IsVisible)
            {
                RestorePosition();
            }
        }, DispatcherPriority.Background);

    private void ApplyLyricsAppearance(bool preserveBottomEdge)
    {
        LyricsViewport.ApplyAppearance(_appearance);
        UpdateOverlayHeight(preserveBottomEdge);
    }

    private void UpdateOverlayHeight(bool preserveBottomEdge)
    {
        var bottom = Top + ActualHeight;
        var height = ToolbarHeight + LyricsViewport.PreferredViewportHeight;
        if (Math.Abs(Height - height) < 0.5)
        {
            return;
        }

        Height = height;
        if (preserveBottomEdge && IsLoaded)
        {
            Top = bottom - Height;
        }
    }

    /// <summary>
    /// Saves settings shortly after the last change, so dragging a slider does
    /// not write the file dozens of times per second.
    /// </summary>
    private void ScheduleAppearanceSave()
    {
        _saveAppearanceTimer ??= CreateSaveAppearanceTimer();
        _saveAppearanceTimer.Stop();
        _saveAppearanceTimer.Start();
    }

    private DispatcherTimer CreateSaveAppearanceTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            _appearanceStore.Save(_appearance);
        };
        return timer;
    }

    private void Window_OnMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isLocked)
        {
            HoverBackground.Opacity = 1;
            ToolbarPanel.Opacity = 1;
            ToolbarPanel.IsHitTestVisible = true;
            LeftResizeThumb.Visibility = Visibility.Visible;
            RightResizeThumb.Visibility = Visibility.Visible;
        }
    }

    private void Window_OnMouseLeave(object sender, System.Windows.Input.MouseEventArgs e) => HideToolbar();

    private void HideToolbar()
    {
        HoverBackground.Opacity = 0;
        ToolbarPanel.Opacity = 0;
        ToolbarPanel.IsHitTestVisible = false;
        LeftResizeThumb.Visibility = Visibility.Collapsed;
        RightResizeThumb.Visibility = Visibility.Collapsed;
    }

    private void OverlayRoot_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed
            && e.OriginalSource is not System.Windows.Controls.Button)
        {
            // Returns when the button is released.
            var (left, top) = (Left, Top);
            DragMove();
            if (Left != left || Top != top)
            {
                SavePosition();
            }
        }
    }

    private void LockButton_OnClick(object sender, RoutedEventArgs e)
    {
        _isLocked = true;
        HideToolbar();
        UnlockButton.Visibility = Visibility.Collapsed;
        SetClickThrough(true);
        _lockedHoverTimer.Start();
    }

    /// <summary>
    /// The overlay stays alive all day; while it is hidden there is nothing to
    /// update, so its timers stop instead of waking the process 50+ times a second.
    /// </summary>
    private void OnOverlayVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_disposed || !IsLoaded)
        {
            return;
        }

        if (IsVisible)
        {
            _lyricTimer.Start();
            UpdateCurrentLine();
            if (_isLocked)
            {
                _lockedHoverTimer.Start();
            }
        }
        else
        {
            _lyricTimer.Stop();
            _lockedHoverTimer.Stop();
        }
    }

    private void UnlockButton_OnClick(object sender, RoutedEventArgs e)
    {
        _isLocked = false;
        _lockedHoverTimer.Stop();
        UnlockButton.Visibility = Visibility.Collapsed;
        SetClickThrough(false);
    }

    private void UpdateLockedHover()
    {
        if (!_isLocked || !IsVisible)
        {
            UnlockButton.Visibility = Visibility.Collapsed;
            return;
        }

        var cursor = Forms.Cursor.Position;
        var point = PointFromScreen(new System.Windows.Point(cursor.X, cursor.Y));
        var insideWindow = point.X >= 0 && point.X < ActualWidth
            && point.Y >= 0 && point.Y < ActualHeight;
        UnlockButton.Visibility = insideWindow ? Visibility.Visible : Visibility.Collapsed;
        if (!insideWindow)
        {
            SetClickThrough(true);
            return;
        }

        UnlockButton.UpdateLayout();
        var origin = UnlockButton.TransformToAncestor(OverlayRoot)
            .Transform(new System.Windows.Point(0, 0));
        var insideUnlock = point.X >= origin.X
            && point.X < origin.X + UnlockButton.ActualWidth
            && point.Y >= origin.Y
            && point.Y < origin.Y + UnlockButton.ActualHeight;
        SetClickThrough(!insideUnlock);
    }

    private void LeftResizeThumb_OnDragDelta(
        object sender,
        System.Windows.Controls.Primitives.DragDeltaEventArgs e)
    {
        var oldWidth = Width;
        var newWidth = Math.Clamp(oldWidth - e.HorizontalChange, MinWidth, MaxWidth);
        Left += oldWidth - newWidth;
        Width = newWidth;
    }

    private void RightResizeThumb_OnDragDelta(
        object sender,
        System.Windows.Controls.Primitives.DragDeltaEventArgs e) =>
        Width = Math.Clamp(Width + e.HorizontalChange, MinWidth, MaxWidth);

    private void ResizeThumb_OnDragCompleted(
        object sender,
        System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        _appearance = (_appearance with { OverlayWidth = Width }).Normalize();
        _appearanceStore.Save(_appearance);
        SavePosition();
    }

    private void HideButton_OnClick(object sender, RoutedEventArgs e) => Hide();

    private void SetClickThrough(bool enabled)
    {
        if (enabled == _clickThroughEnabled)
        {
            return;
        }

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
        _clickThroughEnabled = enabled;
    }

    private static System.Drawing.Icon LoadApplicationIcon()
    {
        var resource = System.Windows.Application.GetResourceStream(
            new Uri("pack://application:,,,/Assets/AppIcon.ico", UriKind.Absolute));
        if (resource is null)
        {
            return (System.Drawing.Icon)System.Drawing.SystemIcons.Application.Clone();
        }

        using var stream = resource.Stream;
        using var icon = new System.Drawing.Icon(stream);
        return (System.Drawing.Icon)icon.Clone();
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
        System.Windows.Media.CompositionTarget.Rendering -= OnVisualTestRendering;
        _appearance = (_appearance with { OverlayWidth = Width }).Normalize();
        _appearanceStore.Save(_appearance);
        _trayMenuWindow?.Close();
        UnregisterShowLyricsHotkey();
        _windowSource?.RemoveHook(WindowMessageHook);
        _windowSource = null;
        _lyricTimer.Stop();
        _lockedHoverTimer.Stop();
        _saveAppearanceTimer?.Stop();
        _transientMessageTimer?.Stop();
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _coordinator.SelectionChanged -= OnSelectionChanged;
        _coordinator.Dispose();
        PlaybackDiagnostics.Write("app.stop");
        PlaybackDiagnostics.Stop();
        _trayIcon.Visible = false;
        _trayIcon.Dispose();
        _appIcon.Dispose();
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr newLong);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(
        IntPtr hWnd,
        int id,
        uint modifiers,
        uint virtualKey);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private sealed record LyricsDisplayEntry(
        TimeSpan Start,
        string Text,
        LyricsLanguage Language,
        IReadOnlyList<FuriganaSegment>? FuriganaSegments = null,
        IReadOnlyList<LyricWord>? Words = null,
        TimeSpan? End = null,
        string? Singer = null,
        bool IsInterlude = false);
}
