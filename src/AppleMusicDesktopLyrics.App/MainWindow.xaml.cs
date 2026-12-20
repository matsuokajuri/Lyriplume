using System.Diagnostics;
using System.Runtime.InteropServices;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using AppleMusicDesktopLyrics.Core.Localization;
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
    // Between the text or the buttons and the sides of the background.
    private const double TextSideMargin = 28;
    private const double ToolbarSideMargin = 18;

    private readonly OverlayServices _services;
    private readonly LyricsCoordinator _coordinator;
    private readonly AppleMusicMediaUserTokenStore _appleMusicTokenStore;
    private readonly LyricsAppearanceSettingsStore _appearanceStore;
    private readonly OverlayPlacementStore _placementStore;
    private readonly AutostartRegistration _autostart;
    private readonly LyricsDisplayBuilder _displayBuilder = new();
    private readonly DispatcherTimer _lyricTimer;
    private readonly DispatcherTimer _lockedHoverTimer;
    private readonly Forms.NotifyIcon _trayIcon;
    private bool _isTrayIconOnLight;
    private CandidateWindow? _candidateWindow;
    private SettingsWindow? _settingsWindow;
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
    private bool _isDragged;
    // Started with Windows: hidden until a song plays or the user shows it.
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
        _placementStore = services.PlacementStore;
        _autostart = services.Autostart;
        _waitsForMusic = startInBackground;
        PlaybackDiagnostics.StartFromEnvironment();
        PlaybackDiagnostics.Write("app.start", new { frontend = "wpf" });
        InitializeComponent();
        LyricsViewport.PlaybackPositionSource = _coordinator.GetLyricsPosition;
        _appearance = _appearanceStore.Load();
        _placement = _placementStore.Load(_appearanceStore.LoadFormerOverlayWidth);
        LyricsViewport.ShownWidthChanged += (_, _) => UpdateBackgroundWidth();
        Toolbar.SizeChanged += (_, _) => UpdateBackgroundWidth();
        LyricsViewport.ApplyAppearance(_appearance);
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
        if (_waitsForMusic && _coordinator.Playback.CurrentTrack is not null)
        {
            ShowOverlay(activate: false);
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
            var languageChanged = _appearance.UiLanguage != settings.UiLanguage;
            _appearance = settings.Normalize();
            if (themeChanged)
            {
                AppThemeManager.SetMode(_appearance.ThemeMode);
            }

            if (languageChanged)
            {
                InterfaceLanguage.Apply(_appearance.UiLanguage);
            }

            if (conversionChanged || furiganaChanged || wordByWordChanged)
            {
                RebuildDisplayedLyrics();
            }

            LyricsViewport.ApplyAppearance(_appearance);
            PlaceOverlay();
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
        window.UpdateLyricsVisible(IsVisible);
        UpdateSettingsSong();
        window.UpdateShowLyricsHotkey(
            _appearance.ShowLyricsHotkey,
            _showLyricsHotkeyError);
        window.Closed += (_, _) => _settingsWindow = null;
        _services.PrepareWindow(window);
        window.Show();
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
    /// enough from the sides of the screen for the widest one.
    /// </summary>
    private void PlaceOverlay(bool glide = false)
    {
        if (!IsLoaded || _isDragged)
        {
            return;
        }

        var screens = _services.GetScreens(this);
        var height = ToolbarHeight + LyricsViewport.PreferredViewportHeight;
        var spot = OverlayPlacement.Resolve(
            _placement,
            BackgroundWidth(LyricsViewport.WidestLine),
            height,
            screens.Screens,
            screens.PrimaryWorkArea);
        var from = Left;
        BeginAnimation(LeftProperty, null);
        Height = height;
        Width = spot.AvailableWidth;
        Left = spot.Center - spot.AvailableWidth / 2;
        Top = spot.Bottom - height;
        if (glide && SystemParameters.ClientAreaAnimation && Math.Abs(Left - from) > 1)
        {
            BeginAnimation(LeftProperty, new System.Windows.Media.Animation.DoubleAnimation(
                from, Left, TimeSpan.FromMilliseconds(300), System.Windows.Media.Animation.FillBehavior.Stop)
            {
                EasingFunction = new System.Windows.Media.Animation.CubicEase()
            });
        }
    }

    private void UpdateBackgroundWidth() => HoverBackground.Width = BackgroundWidth(LyricsViewport.ShownWidth);

    private double BackgroundWidth(double textWidth) => Math.Max(
        textWidth + 2 * TextSideMargin,
        Toolbar.ActualWidth + 2 * ToolbarSideMargin);

    private void ResetPosition()
    {
        _placement = null;
        _placementStore.Save(null);
        PlaceOverlay();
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
            Fade(HoverBackground, 1);
            Fade(Toolbar, 1);
            Toolbar.IsHitTestVisible = true;
        }
    }

    private void OverlayRoot_OnMouseLeave(object sender, System.Windows.Input.MouseEventArgs e) => HideToolbar();

    private void HideToolbar()
    {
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
            && e.OriginalSource is not System.Windows.Controls.Button)
        {
            var (left, top) = (Left, Top);
            // A window that is still gliding is dragged from where it is.
            BeginAnimation(LeftProperty, null);
            Left = left;
            _isDragged = true;
            try
            {
                // Returns when the button is released.
                DragMove();
            }
            finally
            {
                _isDragged = false;
            }

            if (Left != left || Top != top)
            {
                DropOverlay();
            }
            else
            {
                PlaceOverlay();
            }
        }
    }

    /// <summary>Remembers where the overlay is now.</summary>
    internal void DropOverlay()
    {
        _placement = OverlayPlacement.Drop(
            Left + ActualWidth / 2, Top + ActualHeight, ActualHeight, _services.GetScreens(this).Screens);
        _placementStore.Save(_placement);
        PlaceOverlay(glide: true);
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

        var cursor = Forms.Cursor.Position;
        var point = PointFromScreen(new System.Windows.Point(cursor.X, cursor.Y));
        var isInside = Math.Abs(point.X - ActualWidth / 2) < HoverBackground.ActualWidth / 2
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
        _coordinator.Dispose();
        PlaybackDiagnostics.Write("app.stop");
        PlaybackDiagnostics.Stop();
        _trayIcon.Visible = false;
        var trayIcon = _trayIcon.Icon;
        _trayIcon.Dispose();
        trayIcon?.Dispose();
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
}
