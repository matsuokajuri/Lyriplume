using System.Diagnostics;
using System.Runtime.InteropServices;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Lyriplume.Core.Localization;
using Lyriplume.Core.Models;
using Lyriplume.Core.Services;
using Forms = System.Windows.Forms;

namespace Lyriplume.App;

public partial class MainWindow : Window
{
    private const int GwlExStyle = -20;
    private const long WsExTransparent = 0x20;
    private const long WsExLayered = 0x80000;
    private const int WmHotkey = 0x0312;
    private const int ShowLyricsHotkeyId = 0x4C59;
    private const double ToolbarHeight = 40;
    private const double ToolbarThickness = 34;
    // Between the text or the buttons and the ends of the background.
    private const double TextSideMargin = 28;
    private const double ToolbarSideMargin = 18;

    private readonly OverlayServices _services;
    private readonly LyricsCoordinator _coordinator;
    private readonly AppleMusicMediaUserTokenStore _appleMusicTokenStore;
    private readonly LyricsAppearanceSettingsStore _appearanceStore;
    private readonly AutostartRegistration _autostart;
    private readonly LyricsPresetStore _presetStore;
    private readonly IAppleMusicWatcher _appleMusicWatcher;
    private readonly LyricsDisplayBuilder _displayBuilder = new();
    private readonly DispatcherTimer _lyricTimer;
    private readonly DispatcherTimer _lockedHoverTimer;
    private readonly Forms.NotifyIcon _trayIcon;
    private bool _isTrayIconOnLight;
    private CandidateWindow? _candidateWindow;
    private SettingsWindow? _settingsWindow;
    private AppleMusicAuthorizationWindow? _authorizationWindow;
    private TrayMenuWindow? _trayMenuWindow;
    private LyricsAppearanceSettings _appearance = new();
    private LyricsDisplay _display = LyricsDisplay.Empty;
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
    private UiMessage? _showLyricsHotkeyError;
    // What is shown in place of lyrics, if anything.
    private UiMessage? _message;
    private DispatcherTimer? _transientMessageTimer;
    private DispatcherTimer? _saveAppearanceTimer;
    private bool? _shownPlayingState;
    private long _selectionVersion;
    private int _profileVersion;
    private OverlayPlacement? _placement;
    // While it is dragged.
    private OverlayDrag? _drag;
    // Where the pointer and the window were at its start, in pixels.
    private System.Drawing.Point _dragStart;
    private NativeRect _draggedFrom;
    private long _lastDragStep;
    // Started with Windows: hidden until a song plays, the user shows it or, when it
    // follows Apple Music, that is opened.
    private bool _waitsForMusic;

    public MainWindow(bool startInBackground = false)
        : this(startInBackground, OverlayServices.CreateDefault())
    {
    }

    internal MainWindow(bool startInBackground, OverlayServices services)
    {
        _services = services;
        _coordinator = services.Coordinator;
        _appleMusicTokenStore = services.TokenStore;
        _appearanceStore = services.AppearanceStore;
        _autostart = services.Autostart;
        _presetStore = services.PresetStore;
        _appleMusicWatcher = services.AppleMusicWatcher;
        _waitsForMusic = startInBackground;
        PlaybackDiagnostics.StartFromEnvironment();
        PlaybackDiagnostics.Write("app.start", new { frontend = "wpf" });
        InitializeComponent();
        LyricsViewport.PlaybackPositionSource = _coordinator.GetLyricsPosition;
        _appearance = _appearanceStore.Load();
        _placement = LoadPlacement();
        LyricsViewport.ShownWidthChanged += (_, _) => UpdateBackgroundLength();
        Toolbar.SizeChanged += (_, _) => UpdateBackgroundLength();
        ArrangeOverlay();
        LyricsViewport.ApplyAppearance(_appearance);
        if (_waitsForMusic)
        {
            // The window has to be shown once to load; keep that invisible.
            Opacity = 0;
            ShowActivated = false;
        }

        _lyricTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = LyricCheckInterval
        };
        _lyricTimer.Tick += (_, _) => UpdateCurrentLine();

        _lockedHoverTimer = new DispatcherTimer(DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(50)
        };
        _lockedHoverTimer.Tick += (_, _) => UpdateLockedHover();

        _isTrayIconOnLight = TrayIconImage.IsTaskbarLight;
        _trayIcon = new Forms.NotifyIcon
        {
            Text = UiText.Get("app.name"),
            Icon = TrayIconImage.Load(_isTrayIconOnLight, Forms.SystemInformation.SmallIconSize),
            Visible = services.UsesSystemUi
        };
        _trayIcon.DoubleClick += (_, _) => Dispatcher.Invoke(ToggleVisibility);
        _trayIcon.MouseUp += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Right)
            {
                Dispatcher.Invoke(OpenTrayMenu);
            }
        };

        _appleMusicWatcher.Opened += () => ShowOverlay(activate: false);
        _appleMusicWatcher.Closed += Hide;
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
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        UiText.Current.PropertyChanged += OnLanguageChanged;
        _trayIcon.BalloonTipClicked += (_, _) => Dispatcher.BeginInvoke(OpenAppleMusicAuthorization);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        PlaceOverlay();
        if (_waitsForMusic)
        {
            Hide();
            Opacity = 1;
            LyricsViewport.IsSceneVisible = true;
        }

        if (_appearance.FollowAppleMusic)
        {
            _appleMusicWatcher.Start();
            if (_waitsForMusic && _appleMusicWatcher.IsRunning)
            {
                ShowOverlay(activate: false);
            }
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
            _ = Task.Run(_displayBuilder.WarmUp);
        }

        ShowMessage(new UiMessage("status.connecting"));
        // Start line updates first. Initialisation can fail or be superseded by a
        // track change, and lyrics published afterwards must still advance.
        if (IsVisible)
        {
            _lyricTimer.Start();
        }

        try
        {
            await _services.ConnectAsync();
            if (_coordinator.CurrentSelection is null)
            {
                ShowMessage(new UiMessage("status.playSomething"));
            }
        }
        catch (Exception exception)
        {
            ShowMessage(new UiMessage("status.connectionFailed", exception.Message));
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
        if (_coordinator.Playback.CurrentTrack is not null)
        {
            // It can have been opened without coming to the front.
            _appleMusicWatcher.Check();
            if (_waitsForMusic)
            {
                ShowOverlay(activate: false);
            }
        }

        // A newer selection replaces any pending transient notice.
        _transientMessageTimer?.Stop();
        _transientMessageTimer = null;
        _displayedStage = int.MinValue;
        _lastLyricsPosition = null;
        _display = LyricsDisplay.Empty;
        Title = $"{selection.Track.Title} — {selection.Track.Artist}" +
            (selection.Selected is null
                ? string.Empty
                : $" · {selection.Selected.ProviderDisplayName}");
        // Also without any candidate: the window can search with other details.
        ChooseButton.IsEnabled = selection.Candidates.Count > 0
            || _coordinator.Playback.CurrentTrack is not null;
        if (selection.StatusMessage is { } status)
        {
            ShowMessage(status);
        }
        else
        {
            _display = _displayBuilder.Build(selection.Lines, selection.Track.Duration, _appearance);
            ShowLyrics();
        }

        UpdateFuriganaButtonState();
        UpdateOffsetIndicators();
        _candidateWindow?.Refresh(selection);
        UpdateSettingsSong();
        PlaybackDiagnostics.Write("lyrics.selection", new
        {
            selection.Track.Title,
            selection.Track.Artist,
            durationMilliseconds = selection.Track.Duration.TotalMilliseconds,
            provider = selection.Selected?.Provider,
            providerId = selection.Selected?.ProviderId,
            lineCount = selection.Lines.Count,
            StatusMessage = selection.StatusMessage?.Key
        });
    }

    // Soon enough for a jump to another place of the song. The next line is not waited for
    // longer than it takes to come, and the words move by themselves.
    private static readonly TimeSpan LyricCheckInterval = TimeSpan.FromMilliseconds(50);

    private void CheckLyricsIn(TimeSpan time)
    {
        time = TimeSpan.FromMilliseconds(Math.Ceiling(
            Math.Clamp(time.TotalMilliseconds, 1, LyricCheckInterval.TotalMilliseconds)));
        if (time != _lyricTimer.Interval)
        {
            _lyricTimer.Interval = time;
        }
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
        if (selection is null || selection.Lines.Count == 0 || _display.Entries.Count == 0)
        {
            CheckLyricsIn(LyricCheckInterval);
            return;
        }

        // Start on the lyric timestamp. An independent presentation lead would
        // make an otherwise correct playback clock switch the visible line early.
        var lyricsPosition = _coordinator.GetLyricsPosition();
        var previousLyricsPosition = _lastLyricsPosition;
        _lastLyricsPosition = lyricsPosition;
        var position = lyricsPosition;
        var stageIndex = LyricsStaging.Find(_display.Stages, position);
        var stage = _display.Stages[stageIndex];
        CheckLyricsIn(isPlaying && stageIndex + 1 < _display.Stages.Count
            ? _display.Stages[stageIndex + 1].Start - position
            : LyricCheckInterval);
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
                resolvedLineStartMilliseconds = _display.Entries[stage.Top].Start.TotalMilliseconds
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
            lineStartMilliseconds = _display.Entries[stage.Top].Start.TotalMilliseconds,
            positionDeltaMilliseconds = positionDelta.TotalMilliseconds,
            isTimelineDiscontinuity,
            animate = shouldAnimate
        });
        LyricsViewport.ShowStage(stage, shouldAnimate);
        _displayedStage = stageIndex;
        LyricsViewport.UpdatePlayback(lyricsPosition, isPlaying);
    }

    private void ChooseButton_OnClick(object sender, RoutedEventArgs e) => OpenCandidateWindow();

    private void FuriganaButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (!_display.HasJapanese)
        {
            return;
        }

        _appearance = (_appearance with
        {
            FuriganaEnabled = !_appearance.FuriganaEnabled
        }).Normalize();
        RebuildDisplayedLyrics();
        UpdateFuriganaButtonState();
        _settingsWindow?.UpdateFuriganaEnabled(_appearance.FuriganaEnabled);
        UpdatePresets();
        _appearanceStore.Save(_appearance);
    }

    private void UpdateFuriganaButtonState()
    {
        FuriganaButton.IsEnabled = _display.HasJapanese;
        FuriganaButton.SetMessage(ToolTipProperty, !_display.HasJapanese
            ? "overlay.furigana.unavailable"
            : _appearance.FuriganaEnabled
                ? "overlay.furigana.hide"
                : "overlay.furigana.show");
        FuriganaButton.SetResourceReference(
            System.Windows.Controls.Control.ForegroundProperty,
            _display.HasJapanese && _appearance.FuriganaEnabled
                ? "AppleAccentTextBrush"
                : "AppleOverlayTextBrush");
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

    private async void OffsetIndicator_OnClick(object sender, RoutedEventArgs e) =>
        await RunOffsetCommandAsync(_coordinator.ResetPlaybackOffsetAsync);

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
            ShowTransientMessage(new UiMessage("status.offsetFailed", exception.Message));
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
        OffsetIndicator.SetMessage(ContentProperty, "settings.offset.value", offset.TotalSeconds);
        _settingsWindow?.UpdatePlaybackOffset(offset);
    }

    private void SettingsButton_OnClick(object sender, RoutedEventArgs e)
        => OpenSettingsWindow();

    private void OpenTrayMenu()
    {
        _trayMenuWindow?.Close();
        var cursor = Forms.Cursor.Position;
        var workArea = Forms.Screen.FromPoint(cursor).WorkingArea;
        var track = _coordinator.Playback.CurrentTrack;
        _trayMenuWindow = new TrayMenuWindow(
            new TrayMenuPlace(
                cursor.X, cursor.Y, workArea.Left, workArea.Top, workArea.Right, workArea.Bottom),
            new TrayMenuState(IsVisible, _isLocked, track?.Title, track?.Artist));
        _trayMenuWindow.VisibilityRequested += ToggleVisibility;
        _trayMenuWindow.LockRequested += () => SetLocked(!_isLocked);
        _trayMenuWindow.SourcesRequested += OpenCandidateWindow;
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
        if (_services.UsesScene && LyricsViewport.UseScene(this))
        {
            LyricsViewport.IsSceneVisible = Opacity > 0;
        }

        if (!_services.UsesSystemUi)
        {
            return;
        }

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

    /// <summary>In pixels. UI tests drag without the real pointer.</summary>
    internal Func<System.Drawing.Point> CursorPosition { get; set; } = () => System.Windows.Forms.Cursor.Position;

    private bool TryRegisterShowLyricsHotkey(string value, out UiMessage? error)
    {
        error = null;
        if (!GlobalHotkeyGesture.TryParse(value, out var gesture))
        {
            error = new UiMessage("hotkey.invalid");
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
            ? new UiMessage("hotkey.taken")
            : new UiMessage("hotkey.failed", errorCode);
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
            BringForward(_settingsWindow);
            return;
        }

        // Not owned by the overlay: it would stay above all other programs with it.
        var window = new SettingsWindow(_appearance);
        _settingsWindow = window;
        window.SettingsChanged += ApplySettings;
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
        window.CenterRequested += () => MoveOverlay((height, screens) => OverlayPlacement.CenterHorizontally(
            _placement, height, screens.Screens, screens.PrimaryWorkArea));
        window.AlignmentRequested += alignment => MoveOverlay((height, screens) => OverlayPlacement.Align(
            _placement, alignment, height, screens.Screens, screens.PrimaryWorkArea));
        window.PresetSaveRequested += SavePreset;
        window.PresetApplyRequested += ApplyPreset;
        window.PresetDeleteRequested += DeletePreset;
        UpdatePresets();
        window.AutostartChangeRequested += SetAutostart;
        window.UpdateAutostart(_autostart.IsEnabled);
        UpdateAuthorizationStatus();
        window.UpdateLyricsVisible(IsVisible);
        UpdateSettingsSong();
        window.UpdateShowLyricsHotkey(
            _appearance.ShowLyricsHotkey,
            _showLyricsHotkeyError);
        window.Closed += (_, _) => _settingsWindow = null;
        _services.PrepareWindow(window);
        window.Show();
    }

    private void ApplySettings(LyricsAppearanceSettings settings)
    {
        var previous = _appearance;
        _appearance = settings.Normalize();
        if (previous.ThemeMode != _appearance.ThemeMode)
        {
            AppThemeManager.SetMode(_appearance.ThemeMode);
        }

        if (previous.UiLanguage != _appearance.UiLanguage)
        {
            InterfaceLanguage.Apply(_appearance.UiLanguage);
        }

        if (previous.ChineseConversionMode != _appearance.ChineseConversionMode
            || previous.FuriganaEnabled != _appearance.FuriganaEnabled
            || previous.WordByWordEnabled != _appearance.WordByWordEnabled
            || previous.SingleLine != _appearance.SingleLine)
        {
            RebuildDisplayedLyrics();
        }

        if (previous.Vertical != _appearance.Vertical)
        {
            _placement = LoadPlacement();
        }

        if ((previous.Vertical, previous.IsMirrored) != (_appearance.Vertical, _appearance.IsMirrored))
        {
            ArrangeOverlay();
        }

        LyricsViewport.ApplyAppearance(_appearance);
        PlaceOverlay();
        UpdateFuriganaButtonState();
        UpdatePresets();
        ScheduleAppearanceSave();
        if (previous.FollowAppleMusic != _appearance.FollowAppleMusic)
        {
            FollowAppleMusic(_appearance.FollowAppleMusic);
        }
    }

    private void FollowAppleMusic(bool follow)
    {
        if (!follow)
        {
            _appleMusicWatcher.Stop();
            return;
        }

        _appleMusicWatcher.Start();
        // Only a program that is running can notice Apple Music being opened.
        if (!_autostart.IsEnabled)
        {
            SetAutostart(true);
        }
    }

    private void SavePreset(string name)
    {
        if (!_presetStore.Put(LyricsPreset.Of(name, _appearance, _placement)))
        {
            ShowTransientMessage(new UiMessage("status.presetFailed"));
        }

        UpdatePresets();
    }

    private void ApplyPreset(LyricsPreset preset)
    {
        var settings = _appearance.WithLookOf(preset.Look);
        _placement = preset.Placement;
        PlacementStore(settings.Vertical).Save(_placement);
        _settingsWindow?.UpdateSettings(settings);
        ApplySettings(settings);
    }

    private void DeletePreset(LyricsPreset preset)
    {
        if (!_presetStore.Remove(preset))
        {
            ShowTransientMessage(new UiMessage("status.presetFailed"));
        }

        UpdatePresets();
    }

    /// <summary>Shows the presets in the settings, and which of them is in use: the one
    /// that looks exactly like the lyrics do now.</summary>
    private void UpdatePresets() => _settingsWindow?.UpdatePresets(
        _presetStore.Presets,
        _presetStore.Presets.FirstOrDefault(
            preset => preset == LyricsPreset.Of(preset.Name, _appearance, _placement)));

    private static void BringForward(Window window)
    {
        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }

        window.Activate();
    }

    private void UpdateSettingsSong() => _settingsWindow?.UpdateCurrentSong(
        _coordinator.Playback.CurrentTrack is null ? null : _coordinator.CurrentSelection);

    private void RebuildDisplayedLyrics()
    {
        var selection = _coordinator.CurrentSelection;
        if (selection is null
            || selection.Lines.Count == 0
            || selection.StatusMessage is not null)
        {
            return;
        }

        _displayedStage = int.MinValue;
        _display = _displayBuilder.Build(selection.Lines, selection.Track.Duration, _appearance);
        ShowLyrics();
    }

    private void ShowLyrics()
    {
        if (_display.Entries.Count == 0)
        {
            ShowMessage(new UiMessage("status.emptyLyrics"));
            return;
        }

        _message = null;
        LyricsViewport.SetLines(_display.Entries.Select(entry => entry.ToDisplayLine()));
        PlaceOverlay();
        UpdateCurrentLine();
    }

    private void ShowMessage(UiMessage message)
    {
        _message = message;
        LyricsViewport.ShowMessage(message.ToString(), InterfaceLanguage.OfMessages);
        PlaceOverlay();
    }

    // Everything else on the windows is bound to the language.
    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        _trayIcon.Text = UiText.Get("app.name");
        UpdateSettingsSong();
        if (_message is not null)
        {
            ShowMessage(_message);
        }
    }

    private async Task RunPlaybackCommandAsync(Func<Task<bool>> command)
    {
        try
        {
            await command();
        }
        catch (Exception exception)
        {
            ShowTransientMessage(new UiMessage("status.playbackFailed", exception.Message));
        }
    }

    internal TimeSpan TransientMessageDuration { get; init; } = TimeSpan.FromSeconds(4);

    /// <summary>
    /// Shows a short notice in place of the lyrics, then restores the current
    /// selection. The viewport's message replaces its line list, so without the
    /// restore a notice would cover the lyrics until the next track.
    /// </summary>
    internal void ShowTransientMessage(UiMessage message)
    {
        ShowMessage(message);
        _transientMessageTimer?.Stop();
        var timer = new DispatcherTimer { Interval = TransientMessageDuration };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!ReferenceEquals(_transientMessageTimer, timer))
            {
                return;
            }

            _transientMessageTimer = null;
            if (_disposed)
            {
                return;
            }

            if (_coordinator.CurrentSelection is { } selection)
            {
                ApplySelection(selection);
            }
            else
            {
                ShowMessage(new UiMessage("status.playSomething"));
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
            _candidateWindow = new CandidateWindow(_coordinator, selection);
            _candidateWindow.Closed += (_, _) => _candidateWindow = null;
            _services.PrepareWindow(_candidateWindow);
        }
        else
        {
            _candidateWindow.Refresh(selection);
        }

        _candidateWindow.Show();
        BringForward(_candidateWindow);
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
            ShowTransientMessage(new UiMessage("status.restoreFailed", exception.Message));
        }
    }

    private async Task RefreshFromProvidersAsync()
    {
        if (_coordinator.CurrentSelection is null)
        {
            // Nothing to search for, and nothing that would replace the notice.
            ShowMessage(new UiMessage("status.playSomething"));
            return;
        }

        try
        {
            await _coordinator.RefreshFromProvidersAsync();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            ShowTransientMessage(new UiMessage("status.refreshFailed", exception.Message));
        }
    }

    /// <summary>
    /// Opens the sign-in. It stays in front of the settings, and it does not block
    /// them: a blocked window in front of it would leave nothing that can be clicked.
    /// </summary>
    private void OpenAppleMusicAuthorization()
    {
        if (_authorizationWindow is not null)
        {
            BringForward(_authorizationWindow);
            return;
        }

        var window = new AppleMusicAuthorizationWindow(_appleMusicTokenStore.HasToken);
        if (_settingsWindow is not null)
        {
            window.Owner = _settingsWindow;
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            // Opened by the notification: without the taskbar it could get lost.
            window.ShowInTaskbar = true;
        }

        _authorizationWindow = window;
        window.Closed += async (_, _) =>
        {
            _authorizationWindow = null;
            if (!_disposed && (window.ClearRequested || window.Token is not null))
            {
                await ChangeAuthorizationAsync(window);
            }
        };
        _services.PrepareWindow(window);
        window.Show();
        window.Activate();
    }

    private async Task ChangeAuthorizationAsync(AppleMusicAuthorizationWindow dialog)
    {
        try
        {
            if (dialog.ClearRequested)
            {
                _appleMusicTokenStore.Clear();
            }
            else if (!string.IsNullOrWhiteSpace(dialog.Token))
            {
                ShowMessage(new UiMessage("status.verifyingToken"));
                using var validator = new AppleMusicCatalogLyricsProvider(
                    tokenStore: _appleMusicTokenStore);
                if (!await validator.ValidateAuthorizationAsync(dialog.Token))
                {
                    ShowTransientMessage(new UiMessage("status.tokenRejected"));
                    return;
                }

                _appleMusicTokenStore.Save(dialog.Token);
            }

            UpdateAuthorizationStatus();
            await RefreshFromProvidersAsync();
        }
        catch (Exception exception)
        {
            ShowTransientMessage(new UiMessage("status.tokenSaveFailed", exception.Message));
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
            PlaceOverlay();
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
                UiText.Get("notification.signInExpired.title"),
                UiText.Get("notification.signInExpired.text"),
                Forms.ToolTipIcon.Warning);
        });

    private void UpdateAuthorizationStatus()
    {
        _settingsWindow?.UpdateAppleMusicAccess(_coordinator.AppleMusic?.IsAuthorizationRejected == true
            ? AppleMusicAccess.Expired
            : _appleMusicTokenStore.HasToken
                ? AppleMusicAccess.Active
                : AppleMusicAccess.None);
        _ = UpdateProfileAsync();
    }

    private async Task UpdateProfileAsync()
    {
        if (_settingsWindow is not { } window)
        {
            return;
        }

        var version = ++_profileVersion;
        var profile = _coordinator.AppleMusic is { } appleMusic ? await appleMusic.GetProfileAsync() : null;
        // The sign-in can have changed while Apple was asked.
        if (version == _profileVersion && window == _settingsWindow)
        {
            window.UpdateProfile(profile);
        }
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
            ShowTransientMessage(new UiMessage("status.autostartFailed", exception.Message));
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

    /// <summary>
    /// Puts the overlay where the user left it, if that is still on a screen. The
    /// window is as wide as the screen and stays so: one that changed its size with
    /// every line would flicker. Its center is the same for all lines of a song, far
    /// enough from the sides of the screen for the widest one. For vertical lyrics, all
    /// this is turned: the window is as high as the screen.
    /// </summary>
    private void PlaceOverlay(bool glide = false)
    {
        if (!IsLoaded || _drag is not null)
        {
            return;
        }

        var screens = Screens;
        var height = OverlayHeight;
        var spot = OverlayPlacement.Resolve(
            _placement,
            BackgroundLength(LyricsViewport.WidestLine),
            height,
            screens.Screens,
            screens.PrimaryWorkArea);
        var (left, top) = (Left, Top);
        StopGliding();
        var start = spot.Center - spot.AvailableWidth / 2;
        (Width, Height, Left, Top) = IsVertical
            ? (height, spot.AvailableWidth, spot.Bottom - height, start)
            : (spot.AvailableWidth, height, start, spot.Bottom - height);
        if (glide && SystemParameters.ClientAreaAnimation)
        {
            Glide(LeftProperty, left, Left);
            Glide(TopProperty, top, Top);
        }
    }

    private bool IsVertical => _appearance.Vertical;

    /// <summary>In the direction in which the lines follow each other: the width for
    /// vertical lyrics.</summary>
    private double OverlayHeight => ToolbarHeight + LyricsViewport.PreferredViewportHeight;

    /// <summary>The screens as <see cref="OverlayPlacement"/> needs them.</summary>
    private ScreenLayout Screens => IsVertical ? _services.GetScreens(this).Turned : _services.GetScreens(this);

    private OverlayPlacementStore PlacementStore(bool isVertical) =>
        isVertical ? _services.VerticalPlacementStore : _services.PlacementStore;

    private OverlayPlacement? LoadPlacement() =>
        PlacementStore(IsVertical).Load(_appearanceStore.LoadFormerOverlayWidth);

    private void SavePlacement(OverlayPlacement? placement)
    {
        _placement = placement;
        PlacementStore(IsVertical).Save(placement);
    }

    /// <summary>Puts the buttons above horizontal lyrics. With vertical ones they are at the
    /// side of the current line.</summary>
    private void ArrangeOverlay()
    {
        var isVertical = IsVertical;
        var isMirrored = _appearance.IsMirrored;
        var side = isMirrored ? System.Windows.HorizontalAlignment.Left : System.Windows.HorizontalAlignment.Right;
        ToolbarRow.Height = new GridLength(isVertical ? 0 : ToolbarHeight);
        LeftToolbarColumn.Width = new GridLength(isMirrored ? ToolbarHeight : 0);
        RightToolbarColumn.Width = new GridLength(isVertical && !isMirrored ? ToolbarHeight : 0);
        OverlayPanel.Margin = Turn(18, 5, 18, 8);
        HoverBackground.Margin = Turn(0, 4, 0, 4);
        Place(HoverBackground, System.Windows.HorizontalAlignment.Stretch, VerticalAlignment.Stretch);
        HoverBackground.ClearValue(isVertical ? WidthProperty : HeightProperty);
        System.Windows.Controls.Grid.SetRow(Toolbar, isVertical ? 1 : 0);
        System.Windows.Controls.Grid.SetColumn(Toolbar, isMirrored ? 0 : isVertical ? 2 : 1);
        Toolbar.Margin = Turn(0, 6, 0, 0);
        Toolbar.Padding = Turn(5, 0, 5, 0);
        Place(Toolbar, side, VerticalAlignment.Top);
        (Toolbar.Width, Toolbar.Height) = isVertical ? (ToolbarThickness, double.NaN) : (double.NaN, ToolbarThickness);
        ToolbarPanel.Orientation = isVertical
            ? System.Windows.Controls.Orientation.Vertical
            : System.Windows.Controls.Orientation.Horizontal;
        foreach (var divider in ToolbarPanel.Children.OfType<System.Windows.Controls.Border>())
        {
            (divider.Width, divider.Height) = isVertical ? (16, 1) : (1, 16);
            divider.Margin = Turn(6, 0, 6, 0);
        }

        (OffsetIndicator.Width, OffsetIndicator.MinWidth) = isVertical ? (32, 0) : (double.NaN, 48);
        OffsetIndicator.ContentTemplate = isVertical ? (DataTemplate)FindResource("NarrowText") : null;
        UnlockButton.Margin = Turn(0, 9, 0, 0);
        Place(UnlockButton, side, VerticalAlignment.Top);
        UpdateBackgroundLength();

        // By a quarter to the right, like the lyrics.
        Thickness Turn(double left, double top, double right, double bottom) =>
            isMirrored ? new Thickness(top, left, bottom, right)
            : isVertical ? new Thickness(bottom, left, top, right)
            : new Thickness(left, top, right, bottom);

        // In the middle of the line, and at its upper side.
        void Place(FrameworkElement element, System.Windows.HorizontalAlignment across, VerticalAlignment top) =>
            (element.HorizontalAlignment, element.VerticalAlignment) = isVertical
                ? (across, VerticalAlignment.Center)
                : (System.Windows.HorizontalAlignment.Center, top);
    }

    private void Glide(DependencyProperty property, double from, double to)
    {
        if (Math.Abs(to - from) > 1)
        {
            BeginAnimation(property, new System.Windows.Media.Animation.DoubleAnimation(
                from, to, TimeSpan.FromMilliseconds(300), System.Windows.Media.Animation.FillBehavior.Stop)
            {
                EasingFunction = new System.Windows.Media.Animation.CubicEase()
            });
        }
    }

    private void StopGliding()
    {
        BeginAnimation(LeftProperty, null);
        BeginAnimation(TopProperty, null);
    }

    private void MoveOverlay(Func<double, ScreenLayout, OverlayPlacement> move)
    {
        SavePlacement(move(OverlayHeight, Screens));
        PlaceOverlay(glide: true);
        UpdatePresets();
    }

    private void UpdateBackgroundLength() => HoverBackground.SetValue(
        IsVertical ? HeightProperty : WidthProperty, BackgroundLength(LyricsViewport.ShownWidth));

    private double BackgroundLength(double textLength) => Math.Max(
        textLength + 2 * TextSideMargin,
        (IsVertical ? Toolbar.ActualHeight : Toolbar.ActualWidth) + 2 * ToolbarSideMargin);

    private void ResetPosition()
    {
        SavePlacement(null);
        PlaceOverlay(glide: true);
        UpdatePresets();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(() =>
        {
            if (!_disposed)
            {
                PlaceOverlay();
            }
        }, DispatcherPriority.Background);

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

    private void OverlayRoot_OnMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isLocked)
        {
            LyricsViewport.FollowsWidth = true;
            Fade(HoverBackground, 1);
            Fade(Toolbar, 1);
            Toolbar.IsHitTestVisible = true;
        }
    }

    private void OverlayRoot_OnMouseLeave(object sender, System.Windows.Input.MouseEventArgs e) => HideToolbar();

    private void HideToolbar()
    {
        LyricsViewport.FollowsWidth = false;
        Fade(HoverBackground, 0);
        Fade(Toolbar, 0);
        Toolbar.IsHitTestVisible = false;
    }

    private static void Fade(UIElement element, double opacity) => element.BeginAnimation(
        OpacityProperty,
        new System.Windows.Media.Animation.DoubleAnimation(
            opacity,
            SystemParameters.ClientAreaAnimation ? TimeSpan.FromMilliseconds(opacity > 0 ? 160 : 260) : TimeSpan.Zero));

    private void OverlayRoot_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed
            && e.OriginalSource is not System.Windows.Controls.Button
            && OverlayRoot.CaptureMouse())
        {
            StartDrag();
        }
    }

    private void OverlayRoot_OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e) =>
        OverlayRoot.ReleaseMouseCapture();

    // Also when something else takes the pointer, or the overlay is hidden.
    private void OverlayRoot_OnLostMouseCapture(object sender, System.Windows.Input.MouseEventArgs e) => EndDrag();

    /// <summary>The window follows the pointer from here on. Windows would do that as well,
    /// but only when the pointer moves: it could not glide.</summary>
    internal void StartDrag()
    {
        // A window that is still gliding is dragged from where it is.
        var (left, top) = (Left, Top);
        StopGliding();
        (Left, Top) = (left, top);
        if (_drag is not null || !GetWindowRect(new WindowInteropHelper(this).Handle, out _draggedFrom))
        {
            return;
        }

        _drag = new OverlayDrag(
            IsVertical ? ActualWidth : ActualHeight,
            Screens.Screens,
            _appearance.SnapToMiddle,
            SystemParameters.ClientAreaAnimation);
        _dragStart = CursorPosition();
        _lastDragStep = System.Diagnostics.Stopwatch.GetTimestamp();
        ContinueDrag();
        System.Windows.Media.CompositionTarget.Rendering += OnDragFrame;
    }

    private void OnDragFrame(object? sender, EventArgs e) => ContinueDrag();

    private void ContinueDrag()
    {
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(_lastDragStep, now);
        _lastDragStep = now;
        var pointer = CursorPosition();
        var scale = System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX;
        var width = _draggedFrom.Right - _draggedFrom.Left;
        var height = _draggedFrom.Bottom - _draggedFrom.Top;
        var right = _draggedFrom.Right + pointer.X - _dragStart.X;
        var bottom = _draggedFrom.Bottom + pointer.Y - _dragStart.Y;
        var place = IsVertical
            ? _drag!.Move((bottom - height / 2d) / scale, right / scale, elapsed)
            : _drag!.Move((right - width / 2d) / scale, bottom / scale, elapsed);
        var (left, top) = IsVertical
            ? (place.Bottom * scale - width, place.Center * scale - height / 2d)
            : (place.Center * scale - width / 2d, place.Bottom * scale - height);
        const uint noSizeNoOrderNoActivation = 0x0015;
        SetWindowPos(
            new WindowInteropHelper(this).Handle,
            IntPtr.Zero,
            (int)Math.Round(left),
            (int)Math.Round(top),
            0,
            0,
            noSizeNoOrderNoActivation);
    }

    /// <summary>Remembers where the overlay was dragged to.</summary>
    internal void EndDrag()
    {
        if (_drag is not { } drag)
        {
            return;
        }

        System.Windows.Media.CompositionTarget.Rendering -= OnDragFrame;
        ContinueDrag();
        _drag = null;
        if (CursorPosition() == _dragStart)
        {
            // Only a click.
            PlaceOverlay();
            return;
        }

        SavePlacement(drag.Drop());
        PlaceOverlay(glide: true);
        UpdatePresets();
    }

    private void LockButton_OnClick(object sender, RoutedEventArgs e) => SetLocked(true);

    internal void SetLocked(bool locked)
    {
        _isLocked = locked;
        UnlockButton.Visibility = Visibility.Collapsed;
        SetClickThrough(locked);
        if (locked)
        {
            HideToolbar();
            _lockedHoverTimer.Start();
        }
        else
        {
            _lockedHoverTimer.Stop();
        }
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

        _settingsWindow?.UpdateLyricsVisible(IsVisible);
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

    private void UnlockButton_OnClick(object sender, RoutedEventArgs e) => SetLocked(false);

    private void UpdateLockedHover()
    {
        if (!_isLocked || !IsVisible)
        {
            UnlockButton.Visibility = Visibility.Collapsed;
            return;
        }

        var cursor = CursorPosition();
        var point = PointFromScreen(new System.Windows.Point(cursor.X, cursor.Y));
        var isInside = IsVertical
            ? Math.Abs(point.Y - ActualHeight / 2) < HoverBackground.ActualHeight / 2
                && point.X >= 0 && point.X < ActualWidth
            : Math.Abs(point.X - ActualWidth / 2) < HoverBackground.ActualWidth / 2
                && point.Y >= 0 && point.Y < ActualHeight;
        UnlockButton.Visibility = isInside ? Visibility.Visible : Visibility.Collapsed;
        if (!isInside)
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

    // The color of the taskbar is reported as a general change.
    private void OnUserPreferenceChanged(object sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        if (e.Category == Microsoft.Win32.UserPreferenceCategory.General)
        {
            Dispatcher.BeginInvoke(UpdateTrayIcon);
        }
    }

    private void UpdateTrayIcon()
    {
        var isLight = TrayIconImage.IsTaskbarLight;
        if (_disposed || isLight == _isTrayIconOnLight)
        {
            return;
        }

        _isTrayIconOnLight = isLight;
        var previous = _trayIcon.Icon;
        _trayIcon.Icon = TrayIconImage.Load(isLight, Forms.SystemInformation.SmallIconSize);
        previous?.Dispose();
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

    internal void DisposeResources()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        System.Windows.Media.CompositionTarget.Rendering -= OnVisualTestRendering;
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
        Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        UiText.Current.PropertyChanged -= OnLanguageChanged;
        _coordinator.SelectionChanged -= OnSelectionChanged;
        LyricsViewport.LeaveScene();
        _appleMusicWatcher.Dispose();
        _coordinator.Dispose();
        PlaybackDiagnostics.Write("app.stop");
        PlaybackDiagnostics.Stop();
        _trayIcon.Visible = false;
        var trayIcon = _trayIcon.Icon;
        _trayIcon.Dispose();
        trayIcon?.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativeRect(int Left, int Top, int Right, int Bottom);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr hWnd, IntPtr insertAfter, int left, int top, int width, int height, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect rect);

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
}
