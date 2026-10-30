using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Clicky.Infrastructure;
using Clicky.Models;
using Clicky.Services;
using MouseButton = Clicky.Models.MouseButton;

namespace Clicky.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    private readonly RunStateService _runState;
    private readonly LogService _log;
    private readonly IVirtualDesktopMetrics _desktop;
    private readonly PlaybackEngine _engine;
    private readonly InputCapture _capture;
    private readonly ProfileStore _profiles;
    private readonly IElevationMonitor _elevation;
    private readonly Profile _editor = new();

    private string _statusMessage = "Ready.";
    private string _phaseText = "Idle";
    private Brush? _phaseBrush;

    private bool _picking;
    private bool _recording;
    private bool _movementOn;
    private bool _showPositions;
    private bool _renumberPending;
    private bool _abortWatchArmed;
    private bool _segmentOpen;
    private long _segmentStartMs;
    private long _recordSession;
    private long _lastEndMs = -1;
    private bool _recordingMovement;
    private bool _trimPauses;
    private int _trimPauseMaxMs = 500;
    private readonly List<PointSample> _segment = new();
    private CapturedClick? _pendingGesture;
    private MoveRow? _closedLeadingMove;

    public MainViewModel(
        RunStateService runState,
        LogService log,
        IVirtualDesktopMetrics desktop,
        PlaybackEngine engine,
        InputCapture capture,
        ProfileStore profiles,
        IElevationMonitor elevation)
    {
        _runState = runState;
        _log = log;
        _desktop = desktop;
        _engine = engine;
        _capture = capture;
        _profiles = profiles;
        _elevation = elevation;

        CreateShortcutEntries();
        Rows = new ObservableCollection<ActionRowViewModel>();
        ProfileList = new ObservableCollection<ProfileSummary>();
        Rows.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasRows));
            OnPropertyChanged(nameof(RowCountText));
            OnRowSelectionChanged();
            ScheduleRenumber();
            // Deferred: a synchronous InvalidateRequerySuggested here runs command
            // queries re-entrantly inside the CollectionChanged dispatch, which can
            // desync the ItemsControl container generator (see log 2026-08-22).
            Application.Current?.Dispatcher.BeginInvoke(
                () => CommandManager.InvalidateRequerySuggested());
        };

        InitSelectionCommands();
        PickPositionCommand = new RelayCommand(TogglePickPosition, () => IsCaptureAvailable && (_picking || !_engine.IsRunning));
        RecordToggleCommand = new RelayCommand(ToggleRecording, () => IsCaptureAvailable && (_recording || !_engine.IsRunning));
        StartRunCommand = new RelayCommand(TryStartRun, () => !_recording && !_picking);
        StopRunCommand = new RelayCommand(RequestGracefulStop);
        KillRunCommand = new RelayCommand(KillRun);
        SaveProfileAsCommand = new RelayCommand(SaveSequenceAs);
        LoadSelectedProfileCommand = new RelayCommand(LoadSelectedProfile, () => SelectedProfile is not null);
        ReloadProfilesCommand = new RelayCommand(RefreshProfileList);
        RestartAsAdminCommand = new RelayCommand(RestartAsAdministrator);
        AddKeysCommand = new RelayCommand(AddKeys, () => !_recording && !_picking);
        PlaySelectedProfileCommand = new RelayCommand(
            () => { if (SelectedProfile is { } p) PlayProfile(p.Name); },
            () => SelectedProfile is not null && !_recording && !_picking);
        ClearShortcutCommand = new RelayCommand(() => AssignShortcut(null), () => SelectedProfile?.Shortcut is not null);

        _runState.PhaseChanged += phase => Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            UpdatePhaseDisplay(phase);
            if (phase == RunPhase.Idle)
                DisarmAbortWatch();
            CommandManager.InvalidateRequerySuggested();
        });
        UpdatePhaseDisplay(_runState.Current);

        _capture.ClickObserved += click => Application.Current?.Dispatcher.BeginInvoke(() => OnCapturedClick(click));
        _capture.MoveSampled += delta => Application.Current?.Dispatcher.BeginInvoke(() => OnMovesSampled(delta));
        _capture.GestureDownObserved += down => Application.Current?.Dispatcher.BeginInvoke(() => OnGestureDown(down));
        _capture.GestureUpObserved += up => Application.Current?.Dispatcher.BeginInvoke(() => OnGestureUp(up));

        _elevation.ElevationStateChanged += () =>
            Application.Current?.Dispatcher.BeginInvoke(UpdateElevationBanner);

        _profiles.WarningsSeen += warnings => Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            StatusMessage = "Skipped malformed profile file(s): " + string.Join(", ", warnings)
                + ". See log for details.";
        });
    }

    public Func<string, string?>? ProfileNamePrompt { get; set; }

    public static RunMode[] RunModes { get; } = [RunMode.Cycles, RunMode.Duration, RunMode.Infinite];

    public static InputInjectionMethod[] InputMethods { get; } =
        [InputInjectionMethod.SendInput, InputInjectionMethod.NativeSyscall];

    // Row numbers ("#" column) match the numbers drawn by the positions overlay. Coalesced
    // into one deferred pass so bulk loads stay linear and item notifications never fire
    // inside the CollectionChanged dispatch.
    private void ScheduleRenumber()
    {
        if (_renumberPending)
            return;
        _renumberPending = true;
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            _renumberPending = false;
            for (int i = 0; i < Rows.Count; i++)
                Rows[i].Number = i + 1;
            RebuildGroups();
        });
    }

    public bool HasRows => Rows.Count > 0;

    public string RowCountText => $"{Rows.Count} row(s)";

    public ObservableCollection<ActionRowViewModel> Rows { get; }

    public ObservableCollection<ProfileSummary> ProfileList { get; }

    public Rect DesktopBounds => _desktop.PhysicalBounds;

    // ---------------------------------------------------------------- commands

    public ICommand PickPositionCommand { get; }
    public ICommand RecordToggleCommand { get; }
    public ICommand StartRunCommand { get; }
    public ICommand StopRunCommand { get; }
    public ICommand KillRunCommand { get; }
    public ICommand SaveProfileAsCommand { get; }
    public ICommand LoadSelectedProfileCommand { get; }
    public ICommand ReloadProfilesCommand { get; }
    public ICommand RestartAsAdminCommand { get; }

    /// <summary>False once the app already runs elevated, so the restart button is hidden.</summary>
    public bool CanRestartAsAdmin => !_elevation.SelfElevated;
    public ICommand AddKeysCommand { get; }
    public ICommand PlaySelectedProfileCommand { get; }
    public ICommand ClearShortcutCommand { get; }

    /// <summary>Opens the "Add keys" dialog (set by the view layer); null when cancelled.</summary>
    public Func<KeySequenceSpec?>? KeyCapturePrompt { get; set; }

    /// <summary>Raised whenever the set of profile shortcuts may have changed.</summary>
    public event Action? ProfileBindingsChanged;

    // ------------------------------------------------------------ row editing

    public void ReportRowProblem(string message)
        => Application.Current?.Dispatcher.BeginInvoke(() => StatusMessage = message);

    public void AddClickRowAtEnd(int x, int y, MouseButton button = MouseButton.Left,
        RowOrigin origin = RowOrigin.Manual)
    {
        var row = new ClickRow
        {
            X = x,
            Y = y,
            DelayMs = 0,
            Button = button,
            Origin = origin,
        };
        Rows.Add(new ActionRowViewModel(row, this));
        StatusMessage = $"Added click row at ({x}, {y}).";
    }

    public void AddRowAtEnd(ActionRow row)
    {
        Rows.Add(new ActionRowViewModel(row, this));
    }

    public bool CanMoveRowUp(ActionRowViewModel row) => Rows.IndexOf(row) > 0;

    public bool CanMoveRowDown(ActionRowViewModel row)
        => row is not null && Rows.IndexOf(row) < Rows.Count - 1;

    public void MoveRowUp(ActionRowViewModel row)
    {
        int index = Rows.IndexOf(row);
        if (index <= 0)
            return;
        Rows.Move(index, index - 1);
    }

    public void MoveRowDown(ActionRowViewModel row)
    {
        int index = Rows.IndexOf(row);
        if (index < 0 || index >= Rows.Count - 1)
            return;
        Rows.Move(index, index + 1);
    }

    public void DeleteRow(ActionRowViewModel row)
    {
        Rows.Remove(row);
    }

    // ----------------------------------------------------------- pick session

    public void TogglePickPosition()
    {
        CancelPendingStart();
        if (!EnsureCaptureAvailable())
            return;
        if (_picking)
        {
            EndPickSession(cancelledByUser: true);
            return;
        }
        if (_engine.IsRunning)
        {
            StatusMessage = "Pick is unavailable while a run is active (stop or kill it first).";
            return;
        }
        DisarmAbortWatch();
        CancelRecording();
        if (!TryStartCapture(CaptureKind.PickPosition))
            return;
        _picking = true;
        RefreshCaptureUi();
        StatusMessage = $"Pick mode: click anywhere on screen to add a position ({Shortcuts[nameof(HotkeyId.PickPosition)].Text} or button cancels).";
    }

    private void EndPickSession(bool cancelledByUser)
    {
        _picking = false;
        SafeStopCapture();
        RefreshCaptureUi();
        if (cancelledByUser)
            StatusMessage = "Pick cancelled — no row added.";
    }

    // -------------------------------------------------------- record sessions

    public void ToggleRecording()
    {
        CancelPendingStart();
        if (!EnsureCaptureAvailable())
            return;
        if (_recording)
        {
            StopRecording();
            return;
        }
        if (_engine.IsRunning)
        {
            // Recording during playback would capture the user's reaction to the run and
            // fight over the shared mouse hook (abort watch), so it is refused outright.
            StatusMessage = "Recording is unavailable while a run is active (stop or kill it first).";
            _log.Warn("Record toggle ignored: a run is active.");
            return;
        }
        DisarmAbortWatch();
        if (_picking)
            EndPickSession(cancelledByUser: true);
        var kind = MovementOn ? CaptureKind.RecordMovement : CaptureKind.RecordClicksOnly;
        if (!TryStartCapture(kind))
            return;
        _recording = true;
        _recordingMovement = MovementOn;
        _recordSession++;
        _lastEndMs = -1;
        ResetOpenSegment();
        ResetCaptureGestureState();
        RefreshCaptureUi();
        _log.Info($"Recording started — MovementOn={MovementOn}, kind={kind}.");
        StatusMessage = MovementOn
            ? $"Recording movement and clicks ({RecordKey} or button stops)."
            : $"Recording clicks only ({RecordKey} or button stops).";
    }

    private string RecordKey => Shortcuts[nameof(HotkeyId.RecordToggle)].Text;

    public void ToggleMovement() => MovementOn = !MovementOn;

    public void ToggleShowPositions() => ShowPositions = !ShowPositions;

    private void RestartRecordingSession()
    {
        long session = _recordSession;
        // Stopping flushes buffered samples to the dispatcher queue; the switch itself is
        // queued behind them so the open segment/gesture is closed with its full tail
        // before the capture kind changes (otherwise old points would bleed into the next
        // segment, or be dropped).
        try { _capture.Stop(); } catch { }
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (!_recording || session != _recordSession)
                return;
            FlushOpenState();
            var kind = MovementOn ? CaptureKind.RecordMovement : CaptureKind.RecordClicksOnly;
            if (!TryStartCapture(kind))
            {
                _recording = false;
                ResetOpenSegment();
                ResetCaptureGestureState();
                RefreshCaptureUi();
                return;
            }
            _recordingMovement = MovementOn;
            ResetCaptureGestureState();
            RefreshCaptureUi();
        });
    }

    private void StopRecording()
    {
        _recordSession++;
        SafeStopCapture();
        LogCaptureDiagnostics();
        Application.Current?.Dispatcher.BeginInvoke(() => FinalizeRecordingStop(_recordSession));
        StatusMessage = "Recording stopped.";
    }

    private void LogCaptureDiagnostics()
        => _log.Info($"Capture move counters — hookMessages={_capture.MoveHookMessages}, "
            + $"injected={_capture.MoveHookInjected}, enqueued={_capture.MoveSamplesEnqueued}, "
            + $"movementOn={MovementOn}.");

    private void CancelRecording()
    {
        if (!_recording)
            return;
        _recordSession++;
        SafeStopCapture();
        LogCaptureDiagnostics();
        Application.Current?.Dispatcher.BeginInvoke(() => FinalizeRecordingStop(_recordSession));
    }

    // Runs after the hook is removed and any buffered move samples were handed off,
    // so the open segment is closed with the complete tail recorded before the stop.
    private void FinalizeRecordingStop(long session)
    {
        if (session != _recordSession || !_recording)
            return;
        FlushOpenState();
        _recording = false;
        ResetOpenSegment();
        RefreshCaptureUi();
    }

    // Resolves whatever is still open (a held gesture and/or an unfinished movement
    // segment) into rows, so neither the press nor the recorded path is dropped.
    private void FlushOpenState()
    {
        if (_pendingGesture is { } pending)
        {
            _pendingGesture = null;
            var lead = _closedLeadingMove;
            _closedLeadingMove = null;
            long endMs = _segmentOpen && _segment.Count > 0
                ? _segmentStartMs + _segment[^1].TOffsetMs
                : pending.TimestampMs;
            var lastPoint = _segment.Count > 0 ? _segment[^1] : new PointSample(pending.X, pending.Y, 0);
            if (!TryAddDragRow(pending, lastPoint.X, lastPoint.Y, endMs))
                AddStaticClickRow(pending, lead, endMs);
        }
        CloseOpenSegmentIntoRow(endClick: null);
    }

    public void OnCapturedClick(CapturedClick click)
    {
        if (_picking && click.Swallowed)
        {
            _picking = false;
            SafeStopCapture();
            RefreshCaptureUi();
            AddClickRowAtEnd(click.X, click.Y, click.Button, RowOrigin.Manual);
            return;
        }
        if (_recording && !click.Swallowed)
            AppendRecordedClick(click);
    }

    private void AppendRecordedClick(CapturedClick click)
    {
        var closedMove = CloseOpenSegmentIntoRow(click.Button);
        var row = new ClickRow
        {
            X = click.X,
            Y = click.Y,
            DelayMs = TakeDelay(click.TimestampMs, click.TimestampMs),
            Button = click.Button,
            Origin = RowOrigin.Recorded,
        };
        Rows.Add(new ActionRowViewModel(row, this));
        StatusMessage = closedMove is not null
            ? $"Recorded move + click ({click.X}, {click.Y})."
            : $"Recorded click ({click.X}, {click.Y}).";
    }

    public void OnGestureDown(CapturedClick down)
    {
        if (!_recording)
            return;
        // Close any open pre-gesture movement into a plain move. If the gesture
        // turns out to be a static click we tag it as an end-click later, which
        // preserves the existing move-then-click representation exactly.
        _closedLeadingMove = CloseOpenSegmentIntoRow(endClick: null);
        _pendingGesture = down;
    }

    public void OnGestureUp(CapturedGesture gesture)
    {
        if (!_recording || _pendingGesture is not { } down)
        {
            _pendingGesture = null;
            _closedLeadingMove = null;
            return;
        }
        _pendingGesture = null;

        long upMs = gesture.UpTimestampMs > 0 ? gesture.UpTimestampMs : down.TimestampMs;
        var lead = _closedLeadingMove;
        _closedLeadingMove = null;

        // Real drag: a MoveRow that holds the button from the press point through to the
        // release point. No standalone click row.
        if (gesture.HadMove && TryAddDragRow(down, gesture.UpX, gesture.UpY, upMs))
            return;

        // Static click: tag the leading move as ending with a click and emit the
        // click row at the press point, matching the existing move-then-click output.
        AddStaticClickRow(down, lead, upMs);
    }

    private void AddStaticClickRow(CapturedClick down, MoveRow? leadingMove, long endMs)
    {
        if (leadingMove is not null)
            leadingMove.EndClickButton = down.Button;
        ResetOpenSegment();
        Rows.Add(new ActionRowViewModel(new ClickRow
        {
            X = down.X,
            Y = down.Y,
            DelayMs = TakeDelay(down.TimestampMs, endMs),
            Button = down.Button,
            Origin = RowOrigin.Recorded,
        }, this));
        StatusMessage = $"Recorded click ({down.X}, {down.Y}).";
    }

    // Milliseconds of idle time between the end of the previous recorded action and the
    // start of this one (0 for the first). Keeps replays at the recorded pace.
    private int TakeDelay(long startMs, long endMs)
    {
        int delay = _lastEndMs < 0
            ? 0
            : (int)Math.Clamp(startMs - _lastEndMs, 0, ActionRow.MaxDelayMs);
        _lastEndMs = Math.Max(endMs, startMs);
        return ApplyPauseTrim(delay);
    }

    /// <summary>Caps a recorded pause at <paramref name="maxPauseMs"/> when trimming is on.</summary>
    internal static int ApplyPauseTrim(int delayMs, bool trim, int maxPauseMs)
        => trim ? Math.Min(delayMs, Math.Max(0, maxPauseMs)) : delayMs;

    private int ApplyPauseTrim(int delayMs) => ApplyPauseTrim(delayMs, _trimPauses, _trimPauseMaxMs);

    // ------------------------------------------------------- appearance

    public bool AlwaysOnTop
    {
        get => AppSettings.AlwaysOnTop;
        set
        {
            AppSettings.AlwaysOnTop = value;
            OnPropertyChanged();
        }
    }

    // ------------------------------------------- built-in keyboard shortcuts

    private static readonly (HotkeyId Id, string Label)[] ShortcutLabels =
    {
        (HotkeyId.PickPosition, "Pick position"),
        (HotkeyId.RecordToggle, "Record"),
        (HotkeyId.MovementToggle, "Movement"),
        (HotkeyId.ShowPositions, "Positions"),
        (HotkeyId.StartRun, "Start"),
        (HotkeyId.StopRun, "Stop"),
        (HotkeyId.Kill, "Kill"),
    };

    /// <summary>Shortcut entries keyed by <see cref="HotkeyId"/> name, for the toolbar labels.</summary>
    public IReadOnlyDictionary<string, ShortcutEntry> Shortcuts { get; private set; } = null!;

    /// <summary>The same entries in display order, for the Shortcuts tab.</summary>
    public IReadOnlyList<ShortcutEntry> ShortcutList { get; private set; } = null!;

    /// <summary>Raised after a built-in shortcut changed so the app can re-register the hotkeys.</summary>
    public event Action? AppShortcutsChanged;

    private void CreateShortcutEntries()
    {
        ShortcutList = ShortcutLabels.Select(s => new ShortcutEntry(s.Id, s.Label, e => AssignAppShortcut(e.Id, null))).ToList();
        Shortcuts = ShortcutList.ToDictionary(e => e.Id.ToString());
    }

    /// <summary>Assigns a built-in shortcut; <c>null</c> restores its default.</summary>
    public void AssignAppShortcut(HotkeyId id, string? text)
    {
        var entry = Shortcuts[id.ToString()];
        string normalized = HotkeyMap.DefaultText(id);
        if (text is not null)
        {
            if (!ShortcutParser.TryParse(text, out _, out _, out normalized, out string error))
            {
                StatusMessage = error;
                return;
            }
            var clash = ShortcutList.FirstOrDefault(e => e.Id != id
                && string.Equals(e.Text, normalized, StringComparison.OrdinalIgnoreCase));
            if (clash is not null)
            {
                StatusMessage = $"'{normalized}' is already used by {clash.Label}.";
                return;
            }
            var profileClash = ProfileList.FirstOrDefault(p => string.Equals(p.Shortcut, normalized, StringComparison.OrdinalIgnoreCase));
            if (profileClash is not null)
            {
                StatusMessage = $"'{normalized}' is already used by profile '{profileClash.Name}'.";
                return;
            }
        }
        else
        {
            var clash = ShortcutList.FirstOrDefault(e => e.Id != id
                && string.Equals(e.Text, normalized, StringComparison.OrdinalIgnoreCase));
            if (clash is not null)
            {
                StatusMessage = $"The default '{normalized}' is currently used by {clash.Label}; change that one first.";
                return;
            }
        }

        AppSettings.SetShortcut(id, text is null ? null : normalized);
        entry.Text = normalized;
        StatusMessage = $"{entry.Label} shortcut set to {normalized}.";
        AppShortcutsChanged?.Invoke();
    }

    public bool DarkMode
    {
        get => ThemeService.IsDark;
        set
        {
            ThemeService.SetDark(value);
            OnPropertyChanged();
        }
    }

    // ------------------------------------------------------- recording options

    /// <summary>When on, pauses longer than the cap are shortened to the cap while recording.</summary>
    public bool TrimPauses
    {
        get => _trimPauses;
        set
        {
            if (SetProperty(ref _trimPauses, value))
                StatusMessage = value
                    ? $"Trim pauses ON — recorded pauses are capped at {_trimPauseMaxMs} ms."
                    : "Trim pauses OFF — recordings keep their real timing.";
        }
    }

    public string TrimPauseMaxText
    {
        get => _trimPauseMaxMs.ToString();
        set
        {
            if (int.TryParse(value, out int parsed) && parsed >= 0 && parsed <= ActionRow.MaxDelayMs)
                _trimPauseMaxMs = parsed;
            else
                StatusMessage = $"Max pause must be a whole number between 0 and {ActionRow.MaxDelayMs} ms.";
            OnPropertyChanged();
        }
    }

    public void OnMovesSampled(MoveSegmentDelta delta)
    {
        if (!_recording || !_recordingMovement)
        {
            _log.Info($"Move samples dropped — recording={_recording}, movementOn={_recordingMovement}, batch={delta.Points.Count}.");
            return;
        }
        foreach (var sample in delta.Points)
        {
            if (!_segmentOpen)
            {
                _segmentOpen = true;
                _segment.Clear();
                _segmentStartMs = sample.TimestampMs;
            }
            _segment.Add(new PointSample(
                sample.X, sample.Y, (int)Math.Max(0, sample.TimestampMs - _segmentStartMs)));
        }
    }

    private MoveRow? CloseOpenSegmentIntoRow(MouseButton? endClick)
    {
        if (!_segmentOpen || _segment.Count < 2)
        {
            ResetOpenSegment();
            return null;
        }
        var last = _segment[^1];
        var move = new MoveRow
        {
            Points = _segment.ToList(),
            X = last.X,
            Y = last.Y,
            DelayMs = TakeDelay(_segmentStartMs, _segmentStartMs + last.TOffsetMs),
            SpeedMode = _editor.Movement.SpeedMode,
            FixedSpeedPxPerSec = _editor.Movement.FixedSpeedPxPerSec,
            RealTimeScale = _editor.Movement.RealTimeScale,
            EndClickButton = endClick,
            Origin = RowOrigin.Recorded,
        };
        _log.Info($"Movement row added — {_segment.Count} points, endClick={endClick?.ToString() ?? "none"}.");
        Rows.Add(new ActionRowViewModel(move, this));
        ResetOpenSegment();
        return move;
    }

    // Builds the held-button path press -> sampled movement -> release so the replayed
    // drag grabs exactly where the user pressed and lets go exactly where they released
    // (the throttled movement samples alone would start/end a few pixels off).
    private bool TryAddDragRow(CapturedClick down, int upX, int upY, long upMs)
    {
        var points = new List<PointSample> { new(down.X, down.Y, 0) };
        if (_segmentOpen)
        {
            foreach (var sample in _segment)
            {
                int offset = (int)Math.Max(points[^1].TOffsetMs, _segmentStartMs + sample.TOffsetMs - down.TimestampMs);
                if (sample.X != points[^1].X || sample.Y != points[^1].Y)
                    points.Add(new PointSample(sample.X, sample.Y, offset));
            }
        }
        int endOffset = (int)Math.Max(points[^1].TOffsetMs, upMs - down.TimestampMs);
        if (upX != points[^1].X || upY != points[^1].Y)
            points.Add(new PointSample(upX, upY, endOffset));
        ResetOpenSegment();
        if (points.Count < 2)
            return false;

        var last = points[^1];
        var move = new MoveRow
        {
            Points = points,
            X = last.X,
            Y = last.Y,
            DelayMs = TakeDelay(down.TimestampMs, down.TimestampMs + last.TOffsetMs),
            SpeedMode = _editor.Movement.SpeedMode,
            FixedSpeedPxPerSec = _editor.Movement.FixedSpeedPxPerSec,
            RealTimeScale = _editor.Movement.RealTimeScale,
            StartClickButton = down.Button,
            Origin = RowOrigin.Recorded,
        };
        _log.Info($"Drag row added — {points.Count} points, startClick={down.Button}.");
        Rows.Add(new ActionRowViewModel(move, this));
        return true;
    }

    private void ResetOpenSegment()
    {
        _segmentOpen = false;
        _segment.Clear();
    }

    private void ResetCaptureGestureState()
    {
        _pendingGesture = null;
        _closedLeadingMove = null;
    }

    // ------------------------------------------------------------------- runs

    public void TryStartRun()
    {
        if (IsStartPending)
        {
            StatusMessage = "Start already pending — wait for the countdown or cancel it with Stop.";
            return;
        }
        if (_engine.IsRunning)
        {
            StatusMessage = "Start ignored — a run is already active (stop or kill first).";
            return;
        }
        if (_recording || _picking)
        {
            StatusMessage = "Cannot start: finish recording/picking first.";
            return;
        }
        if (Rows.Count == 0)
        {
            StatusMessage = "Cannot start: the sequence is empty. Pick or record some rows first.";
            _log.Warn("Run start refused: empty sequence.");
            return;
        }
        var settingsProblems = _editor.RunSettings.Validate();
        if (settingsProblems.Count > 0)
        {
            StatusMessage = "Cannot start: " + settingsProblems[0];
            _log.Warn("Run start refused: " + settingsProblems[0]);
            return;
        }
        var humanizationProblems = _editor.Humanization.ValidateEnabled();
        if (humanizationProblems.Count > 0)
        {
            StatusMessage = "Cannot start: " + humanizationProblems[0];
            _log.Warn("Run start refused: " + humanizationProblems[0]);
            return;
        }

        // The desktop layout may have changed since the rows were created/loaded
        // (monitor unplugged, resolution change), so re-check every row before moving the mouse.
        var bounds = _desktop.PhysicalBounds;
        for (int i = 0; i < Rows.Count; i++)
        {
            var rowProblems = Rows[i].Row.Validate(bounds);
            if (rowProblems.Count > 0)
            {
                StatusMessage = $"Cannot start: row {i + 1} — {rowProblems[0]}";
                _log.Warn($"Run start refused: row {i + 1} — {rowProblems[0]}");
                return;
            }
        }

        var plan = new SequencePlan(
            Rows.Select(r => ActionRow.DeepCopy(r.Row)).ToList(),
            Snapshot(_editor.RunSettings),
            Snapshot(_editor.Humanization));

        LaunchPlan(plan, DescribeMode(_editor.RunSettings));
    }

    private CancellationTokenSource? _startCountdown;

    /// <summary>True while the start delay is counting down (nothing is running yet).</summary>
    public bool IsStartPending => _startCountdown is not null;

    /// <summary>Cancels a pending delayed start; false if none was pending.</summary>
    public bool CancelPendingStart()
    {
        var countdown = _startCountdown;
        if (countdown is null)
            return false;
        try { countdown.Cancel(); } catch (ObjectDisposedException) { }
        return true;
    }

    private async void LaunchPlan(SequencePlan plan, string description)
    {
        // A run that can fire hundreds of inputs per second must always be stoppable.
        if (_failedHotkeys.Contains(HotkeyId.Kill) && _failedHotkeys.Contains(HotkeyId.StopRun)
            && !plan.RunSettings.AbortOnManualMove)
        {
            string message = "Run not started: neither the Stop nor the Kill shortcut could be registered "
                + "(another program or an older Clicky window is probably using them), so you would have "
                + "no way to stop it. Reassign them in the Shortcuts tab, or enable "
                + "\"Abort run on manual mouse move\" and try again.";
            ErrorReporter.Warn(_log, message);
            MessageBox.Show(message, "Clicky", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!plan.Rows.Any(r => r.Enabled))
        {
            StatusMessage = "Cannot start: every row is disabled.";
            return;
        }

        int delay = plan.RunSettings.StartDelaySeconds;
        if (delay > 0)
        {
            var countdown = new CancellationTokenSource();
            _startCountdown = countdown;
            string cancelKey = Shortcuts[nameof(HotkeyId.StopRun)].Text;
            try
            {
                for (int remaining = delay; remaining > 0; remaining--)
                {
                    StatusMessage = $"Starting in {remaining} s — switch to your target window ({cancelKey} cancels).";
                    await Task.Delay(1000, countdown.Token);
                }
            }
            catch (OperationCanceledException)
            {
                StatusMessage = "Start cancelled.";
                return;
            }
            finally
            {
                _startCountdown = null;
                countdown.Dispose();
            }

            if (_recording || _picking || _engine.IsRunning)
            {
                StatusMessage = "Start cancelled — recording, picking or another run began during the delay.";
                return;
            }
        }

        if (!_engine.TryStart(plan))
            return;

        StatusMessage = $"Run started ({description}).";
        ArmAbortWatchIfConfigured(plan.RunSettings.AbortOnManualMove);
    }

    public void RequestGracefulStop()
    {
        if (CancelPendingStart())
            return;
        if (!_engine.IsRunning)
        {
            StatusMessage = "No run is active.";
            return;
        }
        _engine.RequestGracefulStop();
    }

    public void KillRun()
    {
        if (CancelPendingStart())
            return;
        if (_runState.Current == RunPhase.Idle)
            return;
        _engine.Kill();
    }

    public void NotifyGracefulStopRequested()
    {
        if (CancelPendingStart())
            return;
        StatusMessage = "Stopping — finishing the current action, then halting.";
    }

    private static RunSettings Snapshot(RunSettings s)
        => new()
        {
            Mode = s.Mode,
            CycleCount = s.CycleCount,
            DurationSeconds = s.DurationSeconds,
            AbortOnManualMove = s.AbortOnManualMove,
            StartDelaySeconds = s.StartDelaySeconds,
            InputMethod = s.InputMethod,
        };

    private static HumanizationSettings Snapshot(HumanizationSettings h)
        => new()
        {
            DelayJitterEnabled = h.DelayJitterEnabled,
            JitterPercent = h.JitterPercent,
            PositionOffsetEnabled = h.PositionOffsetEnabled,
            OffsetRadiusPx = h.OffsetRadiusPx,
        };

    private static string DescribeMode(RunSettings settings)
        => settings.Mode switch
        {
            RunMode.Cycles => $"cycles × {settings.CycleCount}",
            RunMode.Duration => $"duration {settings.DurationSeconds}s",
            _ => "infinite",
        };

    // ---------------------------------------------------------- keyboard rows

    public void AddKeys()
    {
        if (_recording || _picking)
        {
            StatusMessage = "Finish recording/picking before adding keys.";
            return;
        }
        var spec = KeyCapturePrompt?.Invoke();
        if (spec is null || spec.Keys.Count == 0)
            return;
        Rows.Add(new ActionRowViewModel(new KeyRow
        {
            Keys = spec.Keys.ToList(),
            Mode = spec.Mode,
            HoldMs = spec.HoldMs,
            GapMs = spec.GapMs,
            DelayMs = 0,
            Origin = RowOrigin.Manual,
        }, this));
        StatusMessage = $"Added keys row ({KeyNames.Summarize(spec.Keys, spec.Mode)}).";
    }

    // ------------------------------------------------- direct profile playback

    /// <summary>
    /// Plays a saved profile directly, without loading it into the editor. When invoked from
    /// its shortcut while something is already running, the shortcut stops the run instead.
    /// </summary>
    public void PlayProfile(string name, bool fromShortcut = false)
    {
        if (IsStartPending)
        {
            if (fromShortcut)
                CancelPendingStart();
            else
                StatusMessage = "Start already pending — wait for the countdown or cancel it with Stop.";
            return;
        }
        if (_engine.IsRunning)
        {
            if (fromShortcut)
            {
                _engine.RequestGracefulStop();
                NotifyGracefulStopRequested();
            }
            else
            {
                StatusMessage = "Start ignored — a run is already active (stop or kill first).";
            }
            return;
        }
        if (_recording || _picking)
        {
            StatusMessage = "Cannot play a profile while recording or picking.";
            return;
        }

        var result = _profiles.Read(name);
        if (!result.Success || result.Profile is null)
        {
            StatusMessage = $"Cannot play '{name}': {result.Error}";
            _log.Warn($"Profile play refused for '{name}': {result.Error}");
            return;
        }
        var profile = result.Profile;
        if (profile.Rows.Count == 0)
        {
            StatusMessage = $"Cannot play '{name}': the profile has no rows.";
            return;
        }

        var plan = new SequencePlan(
            profile.Rows.Select(r => ActionRow.DeepCopy(r)).ToList(),
            Snapshot(profile.RunSettings),
            Snapshot(profile.Humanization));
        LaunchPlan(plan, $"profile '{name}', {DescribeMode(profile.RunSettings)}");
    }

    private IReadOnlyList<ProfileBinding> _profileBindings = Array.Empty<ProfileBinding>();

    /// <summary>Builds the global-hotkey bindings for every profile that has a valid, non-conflicting shortcut.</summary>
    public IReadOnlyList<ProfileBinding> BuildProfileBindings()
    {
        var bindings = new List<ProfileBinding>();
        var seen = new HashSet<(HotkeyModifiers, uint)>();
        foreach (var profile in ProfileList)
        {
            if (profile.Shortcut is null
                || !ShortcutParser.TryParse(profile.Shortcut, out var mods, out uint vk, out string display, out _))
                continue;
            if (AppSettings.BuildBindings().Any(d => d.VirtualKey == vk && d.Mods == mods) || !seen.Add((mods, vk)))
            {
                _log.Warn($"Shortcut '{display}' of profile '{profile.Name}' conflicts with another shortcut and is inactive.");
                continue;
            }
            bindings.Add(new ProfileBinding(HotkeyService.ProfileIdBase + bindings.Count, profile.Name, display, vk, mods));
        }
        _profileBindings = bindings;
        return bindings;
    }

    public void ReportProfileShortcutResults(IReadOnlyDictionary<int, HotkeyResult> results)
    {
        foreach (var (_, result) in results)
        {
            if (!result.Success && result.Error is not null)
                ErrorReporter.Warn(_log, $"Profile shortcut inactive — {result.Error}");
        }
    }

    private bool _shortcutLaunchPending;

    public async void OnProfileShortcutPressed(int bindingId)
    {
        var binding = _profileBindings.FirstOrDefault(b => b.Id == bindingId);
        if (binding is null || _shortcutLaunchPending)
            return;

        // The final key of the shortcut is swallowed by the hotkey, so release of Alt/Win
        // would look like a lone tap and open a menu in the target window.
        ModifierGuard.SuppressLoneModifierTap();

        // Stopping must be immediate; starting waits for the shortcut's modifiers to be
        // released so they don't get combined with the keys/clicks the run injects.
        if (!_engine.IsRunning)
        {
            _shortcutLaunchPending = true;
            try
            {
                await Task.Run(() => ModifierGuard.WaitForRelease(TimeSpan.FromSeconds(3)));
            }
            finally
            {
                _shortcutLaunchPending = false;
            }
        }
        PlayProfile(binding.ProfileName, fromShortcut: true);
    }

    public string SelectedProfileShortcutText => SelectedProfile?.Shortcut ?? string.Empty;

    /// <summary>Assigns (or clears, when null) the shortcut of the selected profile and saves it.</summary>
    public void AssignShortcut(string? text)
    {
        if (SelectedProfile is not { } selected)
        {
            StatusMessage = "Select a profile first, then press the shortcut you want for it.";
            return;
        }

        string? normalized = null;
        if (!string.IsNullOrWhiteSpace(text))
        {
            if (!ShortcutParser.TryParse(text, out var mods, out uint vk, out normalized, out string error))
            {
                StatusMessage = error;
                return;
            }
            if (AppSettings.BuildBindings().Any(d => d.VirtualKey == vk && d.Mods == mods))
            {
                StatusMessage = $"'{normalized}' is reserved for a built-in Clicky shortcut.";
                return;
            }
            var clash = ProfileList.FirstOrDefault(p => !string.Equals(p.Name, selected.Name, StringComparison.OrdinalIgnoreCase)
                && string.Equals(p.Shortcut, normalized, StringComparison.OrdinalIgnoreCase));
            if (clash is not null)
            {
                StatusMessage = $"'{normalized}' is already used by profile '{clash.Name}'.";
                return;
            }
        }

        var read = _profiles.Read(selected.Name);
        if (!read.Success || read.Profile is null)
        {
            ErrorReporter.Report(_log, $"Could not update '{selected.Name}': {read.Error}", showDialog: true);
            return;
        }
        read.Profile.Shortcut = normalized;
        if (!_profiles.TrySave(read.Profile, out string saveError))
        {
            ErrorReporter.Report(_log, saveError, showDialog: true);
            return;
        }

        string name = selected.Name;
        RefreshProfileList();
        StatusMessage = normalized is null
            ? $"Shortcut cleared for '{name}'."
            : $"'{normalized}' now plays profile '{name}' (press it again to stop).";
    }

    // ------------------------------------------------- abort-on-move watching

    private void ArmAbortWatchIfConfigured(bool enabled)
    {
        if (!enabled || !IsCaptureAvailable || _abortWatchArmed)
            return;
        if (_picking || _recording)
        {
            _log.Warn("Abort-on-move watch not armed: a pick/record session is active.");
            return;
        }
        try
        {
            _capture.Start(CaptureKind.AbortWatch);
            _abortWatchArmed = true;
            _log.Info("Abort-on-move watch armed.");
        }
        catch (Exception ex)
        {
            _log.Error("Abort-on-move watch could not be armed; the run continues without it.", ex);
        }
    }

    private void DisarmAbortWatch()
    {
        if (!_abortWatchArmed)
            return;
        _abortWatchArmed = false;
        SafeStopCapture();
        _log.Info("Abort-on-move watch disarmed.");
    }

    // -------------------------------------------------------------- profiles

    public ProfileSummary? SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            if (SetProperty(ref _selectedProfile, value))
            {
                OnPropertyChanged(nameof(IsProfileSelected));
                OnPropertyChanged(nameof(SelectedProfileShortcutText));
            }
        }
    }

    private ProfileSummary? _selectedProfile;

    public bool IsProfileSelected => SelectedProfile is not null;

    public void RefreshProfileList()
    {
        string? previouslySelected = SelectedProfile?.Name;
        var summaries = _profiles.LoadOrScan();
        ProfileList.Clear();
        foreach (var summary in summaries)
            ProfileList.Add(summary);
        SelectedProfile = previouslySelected is null
            ? null
            : ProfileList.FirstOrDefault(p => string.Equals(p.Name, previouslySelected, StringComparison.OrdinalIgnoreCase));
        ProfileBindingsChanged?.Invoke();
        StatusMessage = $"Profiles refreshed — {ProfileList.Count} valid file(s) in {_profiles.ProfilesDirectory}.";
    }

    public void AutoLoadProfilesAtStartup()
    {
        var summaries = _profiles.LoadOrScan();
        ProfileList.Clear();
        foreach (var summary in summaries)
            ProfileList.Add(summary);
        _log.Info($"Startup profile scan: {ProfileList.Count} valid profile(s).");
        ProfileBindingsChanged?.Invoke();
    }

    public void SaveSequenceAs()
    {
        string? name = ProfileNamePrompt?.Invoke("Save profile as");
        if (string.IsNullOrWhiteSpace(name))
        {
            StatusMessage = "Save cancelled.";
            return;
        }
        name = name.Trim();
        if (!Profile.TryValidateName(name, out string nameError))
        {
            ErrorReporter.Report(_log, nameError, showDialog: true);
            return;
        }

        string targetPath = Path.Combine(_profiles.ProfilesDirectory, name + ".json");
        if (File.Exists(targetPath))
        {
            MessageBoxResult choice = MessageBox.Show(
                $"A profile named '{name}' already exists.\n\nOverwrite it?",
                "Clicky", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (choice != MessageBoxResult.Yes)
            {
                StatusMessage = "Save cancelled — existing profile left untouched.";
                return;
            }
        }

        var profile = BuildEditorProfile(name);
        if (_profiles.TrySave(profile, out string error))
        {
            RefreshProfileList();
            SelectedProfile = ProfileList.FirstOrDefault(p =>
                string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            StatusMessage = $"Saved profile '{name}' ({profile.Rows.Count} rows).";
        }
        else
        {
            ErrorReporter.Report(_log, error, showDialog: true);
            StatusMessage = error;
        }
    }

    public void LoadSelectedProfile()
    {
        if (SelectedProfile is null)
        {
            StatusMessage = "Select a profile in the list to load it.";
            return;
        }
        string name = SelectedProfile.Name;
        var result = _profiles.Read(name);
        if (!result.Success || result.Profile is null)
        {
            ErrorReporter.Report(_log, $"Loading profile '{name}' failed: {result.Error}", showDialog: true);
            return;
        }
        ReplaceEditorWith(result.Profile);
        StatusMessage = $"Loaded profile '{result.Profile.Name}' ({result.Profile.Rows.Count} rows).";
    }

    private void ReplaceEditorWith(Profile profile)
    {
        Rows.Clear();
        foreach (var row in profile.Rows)
            Rows.Add(new ActionRowViewModel(ActionRow.DeepCopy(row), this));
        ApplyRunSettings(profile.RunSettings);
        ApplyHumanization(profile.Humanization);
        ApplyMovementDefaults(profile.Movement);
    }

    private Profile BuildEditorProfile(string name)
        => new()
        {
            Name = name,
            Rows = Rows.Select(r => ActionRow.DeepCopy(r.Row)).ToList(),
            RunSettings = Snapshot(_editor.RunSettings),
            Humanization = Snapshot(_editor.Humanization),
            Movement = new MovementDefaults
            {
                SpeedMode = _editor.Movement.SpeedMode,
                FixedSpeedPxPerSec = _editor.Movement.FixedSpeedPxPerSec,
                RealTimeScale = _editor.Movement.RealTimeScale,
            },
            // Re-saving over an existing profile must not silently drop its shortcut.
            Shortcut = ProfileList.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))?.Shortcut,
            SavedAtUtc = DateTimeOffset.UtcNow,
        };

    // ------------------------------------------------------ run-settings UI

    public RunMode SelectedRunMode
    {
        get => _editor.RunSettings.Mode;
        set
        {
            if (_editor.RunSettings.Mode == value)
                return;
            _editor.RunSettings.Mode = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsCyclesInputVisible));
            OnPropertyChanged(nameof(IsDurationInputVisible));
        }
    }

    public bool IsCyclesInputVisible => SelectedRunMode == RunMode.Cycles;
    public bool IsDurationInputVisible => SelectedRunMode == RunMode.Duration;

    public string CycleCountText
    {
        get => _editor.RunSettings.CycleCount.ToString();
        set
        {
            if (TryParseUint(value, out uint parsed, out string parseError))
            {
                _editor.RunSettings.CycleCount = parsed;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsCyclesInputValid));
            }
            else
            {
                ReportRunSettingProblem(parseError);
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsCyclesInputValid));
            }
        }
    }

    public bool IsCyclesInputValid
        => TryParseUint(CycleCountText, out _, out _);

    public string DurationSecondsText
    {
        get => _editor.RunSettings.DurationSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        set
        {
            if (TryParseDouble(value, out double parsed, out string parseError))
            {
                _editor.RunSettings.DurationSeconds = parsed;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsDurationInputValid));
            }
            else
            {
                ReportRunSettingProblem(parseError);
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsDurationInputValid));
            }
        }
    }

    public bool IsDurationInputValid
        => TryParseDouble(DurationSecondsText, out _, out _);

    public bool AbortOnManualMove
    {
        get => _editor.RunSettings.AbortOnManualMove;
        set
        {
            if (_editor.RunSettings.AbortOnManualMove == value)
                return;
            _editor.RunSettings.AbortOnManualMove = value;
            OnPropertyChanged();
            StatusMessage = value
                ? "Abort-on-manual-move enabled (persists with the profile)."
                : "Abort-on-manual-move disabled.";
        }
    }

    public InputInjectionMethod SelectedInputMethod
    {
        get => _editor.RunSettings.InputMethod;
        set
        {
            if (_editor.RunSettings.InputMethod == value)
                return;
            _editor.RunSettings.InputMethod = value;
            OnPropertyChanged();
            StatusMessage = value == InputInjectionMethod.NativeSyscall
                ? "Input method: native syscall (NtUserInject*). Applied on the next run."
                : "Input method: SendInput. Applied on the next run.";
        }
    }

    // -------------------------------------------------- humanization UI (US7)

    public bool DelayJitterEnabled
    {
        get => _editor.Humanization.DelayJitterEnabled;
        set
        {
            if (_editor.Humanization.DelayJitterEnabled == value)
                return;
            _editor.Humanization.DelayJitterEnabled = value;
            OnPropertyChanged();
        }
    }

    public string JitterPercentText
    {
        get => _editor.Humanization.JitterPercent.ToString();
        set
        {
            if (TryParseInt(value, out int parsed, out string parseError))
            {
                _editor.Humanization.JitterPercent = parsed;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsJitterPercentValid));
            }
            else
            {
                ReportRunSettingProblem(parseError);
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsJitterPercentValid));
            }
        }
    }

    public bool IsJitterPercentValid
        => TryParseInt(JitterPercentText, out _, out _);

    public bool PositionOffsetEnabled
    {
        get => _editor.Humanization.PositionOffsetEnabled;
        set
        {
            if (_editor.Humanization.PositionOffsetEnabled == value)
                return;
            _editor.Humanization.PositionOffsetEnabled = value;
            OnPropertyChanged();
        }
    }

    public string OffsetRadiusText
    {
        get => _editor.Humanization.OffsetRadiusPx.ToString(System.Globalization.CultureInfo.InvariantCulture);
        set
        {
            if (TryParseDouble(value, out double parsed, out string parseError))
            {
                _editor.Humanization.OffsetRadiusPx = parsed;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsOffsetRadiusValid));
            }
            else
            {
                ReportRunSettingProblem(parseError);
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsOffsetRadiusValid));
            }
        }
    }

    public bool IsOffsetRadiusValid
        => TryParseDouble(OffsetRadiusText, out _, out _);

    private void ApplyRunSettings(RunSettings settings)
    {
        _editor.RunSettings.Mode = settings.Mode;
        _editor.RunSettings.CycleCount = settings.CycleCount;
        _editor.RunSettings.DurationSeconds = settings.DurationSeconds;
        _editor.RunSettings.AbortOnManualMove = settings.AbortOnManualMove;
        _editor.RunSettings.StartDelaySeconds = settings.StartDelaySeconds;
        _editor.RunSettings.InputMethod = settings.InputMethod;
        OnPropertyChanged(nameof(StartDelayText));
        OnPropertyChanged(nameof(SelectedRunMode));
        OnPropertyChanged(nameof(CycleCountText));
        OnPropertyChanged(nameof(DurationSecondsText));
        OnPropertyChanged(nameof(AbortOnManualMove));
        OnPropertyChanged(nameof(SelectedInputMethod));
        OnPropertyChanged(nameof(IsCyclesInputVisible));
        OnPropertyChanged(nameof(IsDurationInputVisible));
    }

    private void ApplyHumanization(HumanizationSettings h)
    {
        _editor.Humanization.DelayJitterEnabled = h.DelayJitterEnabled;
        _editor.Humanization.JitterPercent = h.JitterPercent;
        _editor.Humanization.PositionOffsetEnabled = h.PositionOffsetEnabled;
        _editor.Humanization.OffsetRadiusPx = h.OffsetRadiusPx;
        OnPropertyChanged(nameof(DelayJitterEnabled));
        OnPropertyChanged(nameof(JitterPercentText));
        OnPropertyChanged(nameof(PositionOffsetEnabled));
        OnPropertyChanged(nameof(OffsetRadiusText));
    }

    // ------------------------------------------------------------- elevation

    public bool ShowElevationBanner { get; private set; }

    private void UpdateElevationBanner()
    {
        bool show = _elevation.ForegroundElevated && !_elevation.SelfElevated;
        if (ShowElevationBanner != show)
        {
            ShowElevationBanner = show;
            OnPropertyChanged(nameof(ShowElevationBanner));
            _log.Info(show
                ? "Elevation mismatch detected: focused window is elevated, app is not."
                : "Elevation mismatch cleared.");
        }
    }

    public void RestartAsAdministrator()
    {
        MessageBoxResult choice = MessageBox.Show(
            "Restart Clicky as Administrator?\n\nThe current instance will exit.",
            "Clicky", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (choice != MessageBoxResult.Yes)
            return;

        string exePath = Environment.ProcessPath
            ?? Path.Combine(AppContext.BaseDirectory, "Clicky.exe");
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = exePath,
                UseShellExecute = true,
                Verb = "runas",
            });
            _log.Info("Relaunching as administrator.");
            Application.Current.Shutdown();
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            StatusMessage = "Restart as Administrator cancelled.";
        }
        catch (Exception ex)
        {
            ErrorReporter.Report(_log, "Failed to relaunch as Administrator.", ex, showDialog: true);
        }
    }

    // ------------------------------------------------------------- lifecycle

    public void Initialize()
    {
        var bounds = _desktop.PhysicalBounds;
        StatusMessage =
            $"Virtual desktop: X [{(int)bounds.Left}..{(int)bounds.Right - 1}], Y [{(int)bounds.Top}..{(int)bounds.Bottom - 1}].";
        _log.Info("Main view model initialized.");

        ProbeCaptureAvailability();
        UpdateElevationBanner();
        AutoLoadProfilesAtStartup();
    }

    public void HandleHotkey(HotkeyId id)
    {
        switch (id)
        {
            case HotkeyId.PickPosition:
                TogglePickPosition();
                break;
            case HotkeyId.RecordToggle:
                ToggleRecording();
                break;
            case HotkeyId.MovementToggle:
                ToggleMovement();
                break;
            case HotkeyId.ShowPositions:
                ToggleShowPositions();
                break;
            case HotkeyId.StartRun:
                TryStartRun();
                break;
        }
    }

    private readonly HashSet<HotkeyId> _failedHotkeys = new();
    private bool _warnedStopKeys;

    public void ReportHotkeyResults(IReadOnlyDictionary<HotkeyId, HotkeyResult> results)
    {
        _failedHotkeys.Clear();
        foreach (var (id, result) in results)
        {
            if (result.Success || result.Error is null)
                continue;
            _failedHotkeys.Add(id);
            ErrorReporter.Warn(_log, $"Shortcut inactive — {result.Error}");
        }

        // The status bar is easy to miss; a dead Stop/Kill key deserves a real warning (once).
        if (!_warnedStopKeys && (_failedHotkeys.Contains(HotkeyId.Kill) || _failedHotkeys.Contains(HotkeyId.StopRun)))
        {
            _warnedStopKeys = true;
            var details = results
                .Where(r => !r.Value.Success && r.Key is HotkeyId.Kill or HotkeyId.StopRun)
                .Select(r => r.Value.Error);
            MessageBox.Show(
                "The Stop and/or Kill shortcut could not be registered, so it will not work:" + Environment.NewLine
                + Environment.NewLine + string.Join(Environment.NewLine, details) + Environment.NewLine
                + Environment.NewLine + "Another program (or a Clicky window that is still running) is using the key. "
                + "Pick a different key in the Shortcuts tab. Note: Windows reserves F12 for debuggers, "
                + "so it often cannot be used.",
                "Clicky — shortcut unavailable", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    public void Shutdown() { }

    // ------------------------------------------------------- status bindings

    public string StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, value);
    }

    public string PhaseText
    {
        get => _phaseText;
        private set => SetProperty(ref _phaseText, value);
    }

    public Brush PhaseBrush
    {
        get => _phaseBrush ??= Brushes.Gray;
        private set => SetProperty(ref _phaseBrush, value);
    }

    // Backed directly by the session fields; RefreshCaptureUi() raises the change
    // notifications (a SetProperty on the same field would never see a difference).
    public bool IsPicking => _picking;

    public bool IsRecording => _recording;

    public bool MovementOn
    {
        get => _movementOn;
        set
        {
            if (!SetProperty(ref _movementOn, value))
                return;
            _log.Info($"Movement toggle — MovementOn={value}, recording={_recording}.");
            if (_recording)
            {
                // The movement toggle applies to the NEXT segment: restart the hook
                // under the new kind so subsequent points/clicks are classified correctly.
                RestartRecordingSession();
                StatusMessage = value
                    ? "Movement capture ON — applies to the next segment."
                    : "Movement capture OFF — applies to the next segment.";
            }
            else
            {
                StatusMessage = value
                    ? "Movement capture ON — applies to the next recording."
                    : "Movement capture OFF.";
            }
        }
    }

    /// <summary>Draws every row on screen at its real position, numbered in run order.</summary>
    public bool ShowPositions
    {
        get => _showPositions;
        set
        {
            if (!SetProperty(ref _showPositions, value))
                return;
            StatusMessage = value
                ? $"Positions overlay ON — rows are numbered in run order ({Shortcuts[nameof(HotkeyId.ShowPositions)].Text} hides)."
                : "Positions overlay OFF.";
        }
    }

    public bool IsCaptureAvailable { get; private set; } = true;

    public void SetStatus(string message)
    {
        // UI sink for ErrorReporter only — ErrorReporter logs before invoking us,
        // so logging here would duplicate every entry (see log 2026-08-22).
        Application.Current?.Dispatcher.BeginInvoke(() => StatusMessage = message);
    }

    private void UpdatePhaseDisplay(RunPhase phase)
    {
        (PhaseText, PhaseBrush) = phase switch
        {
            RunPhase.Running => ("Running", Brushes.Green),
            RunPhase.Stopping => ("Stopping", Brushes.Orange),
            _ => ("Idle", Brushes.Gray),
        };
    }

    // ---------------------------------------------------------- capture gate

    private bool EnsureCaptureAvailable()
    {
        if (IsCaptureAvailable)
            return true;
        StatusMessage = "Mouse capture is unavailable this session — pick and record are disabled.";
        return false;
    }

    private bool TryStartCapture(CaptureKind kind)
    {
        try
        {
            _capture.Start(kind);
            return true;
        }
        catch (Exception ex)
        {
            IsCaptureAvailable = false;
            OnPropertyChanged(nameof(IsCaptureAvailable));
            ErrorReporter.Report(_log,
                "Mouse input could not be captured, so pick and record are disabled for this "
                + $"session. Cause: {ex.Message}", ex, showDialog: true);
            CommandManager.InvalidateRequerySuggested();
            return false;
        }
    }

    private void ProbeCaptureAvailability()
    {
        try
        {
            _capture.Start(CaptureKind.None);
            _capture.Stop();
            IsCaptureAvailable = true;
        }
        catch (Exception ex)
        {
            IsCaptureAvailable = false;
            OnPropertyChanged(nameof(IsCaptureAvailable));
            ErrorReporter.Report(_log,
                "Global mouse capture could not be initialized, so pick and record are disabled "
                + $"for this session. Cause: {ex.Message}", ex, showDialog: true);
        }
    }

    private void SafeStopCapture()
    {
        try { _capture.Stop(); } catch { }
    }

    private void RefreshCaptureUi()
    {
        OnPropertyChanged(nameof(IsPicking));
        OnPropertyChanged(nameof(IsRecording));
    }

    // --------------------------------------------------------------- parsing

    private void ReportRunSettingProblem(string problem) => StatusMessage = problem;

    private static bool TryParseUint(string? text, out uint value, out string error)
    {
        value = 0;
        error = string.Empty;
        if (!uint.TryParse(text, out value))
        {
            error = $"'{text}' is not a valid whole number.";
            value = 1;
            return false;
        }
        if (value < 1 || value > RunSettings.MaxCycleCount)
        {
            error = $"Cycle count must be between 1 and {RunSettings.MaxCycleCount}.";
            return false;
        }
        return true;
    }

    private static bool TryParseDouble(string? text, out double value, out string error)
    {
        value = 0;
        error = string.Empty;
        if (!double.TryParse(text, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out value))
        {
            error = $"'{text}' is not a valid number.";
            value = 60;
            return false;
        }
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            error = $"'{text}' is not a finite number.";
            value = 60;
            return false;
        }
        return true;
    }

    private static bool TryParseInt(string? text, out int value, out string error)
    {
        value = 0;
        error = string.Empty;
        if (!int.TryParse(text, out value))
        {
            error = $"'{text}' is not a valid integer.";
            value = 20;
            return false;
        }
        return true;
    }
}
