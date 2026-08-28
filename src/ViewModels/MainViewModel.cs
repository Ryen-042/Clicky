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

public class MainViewModel : ViewModelBase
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
    private bool _abortWatchArmed;
    private bool _segmentOpen;
    private long _segmentStartMs;
    private long _recordSession;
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

        Rows = new ObservableCollection<ActionRowViewModel>();
        ProfileList = new ObservableCollection<ProfileSummary>();
        Rows.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasRows));
            OnPropertyChanged(nameof(RowCountText));
            // Deferred: a synchronous InvalidateRequerySuggested here runs command
            // queries re-entrantly inside the CollectionChanged dispatch, which can
            // desync the ItemsControl container generator (see log 2026-08-22).
            Application.Current?.Dispatcher.BeginInvoke(
                () => CommandManager.InvalidateRequerySuggested());
        };

        PickPositionCommand = new RelayCommand(TogglePickPosition, () => IsCaptureAvailable);
        RecordToggleCommand = new RelayCommand(ToggleRecording, () => IsCaptureAvailable);
        StartRunCommand = new RelayCommand(TryStartRun);
        StopRunCommand = new RelayCommand(RequestGracefulStop);
        KillRunCommand = new RelayCommand(KillRun);
        SaveProfileAsCommand = new RelayCommand(SaveSequenceAs);
        LoadSelectedProfileCommand = new RelayCommand(LoadSelectedProfile, () => SelectedProfile is not null);
        ReloadProfilesCommand = new RelayCommand(RefreshProfileList);
        RestartAsAdminCommand = new RelayCommand(RestartAsAdministrator);

        _runState.PhaseChanged += phase => Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            UpdatePhaseDisplay(phase);
            if (phase == RunPhase.Idle)
                DisarmAbortWatch();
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
        if (!EnsureCaptureAvailable())
            return;
        if (_picking)
        {
            EndPickSession(cancelledByUser: true);
            return;
        }
        CancelRecording();
        if (!TryStartCapture(CaptureKind.PickPosition))
            return;
        _picking = true;
        RefreshCaptureUi();
        StatusMessage = "Pick mode: click anywhere on screen to add a position (F6 or button cancels).";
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
        if (!EnsureCaptureAvailable())
            return;
        if (_recording)
        {
            StopRecording();
            return;
        }
        EndPickSession(cancelledByUser: true);
        var kind = MovementOn ? CaptureKind.RecordMovement : CaptureKind.RecordClicksOnly;
        if (!TryStartCapture(kind))
            return;
        _recording = true;
        _recordSession++;
        ResetOpenSegment();
        ResetCaptureGestureState();
        RefreshCaptureUi();
        _log.Info($"Recording started — MovementOn={MovementOn}, kind={kind}.");
        StatusMessage = MovementOn
            ? "Recording movement and clicks (F7 or button stops)."
            : "Recording clicks only (F7 or button stops).";
    }

    public void ToggleMovement() => MovementOn = !MovementOn;

    private void RestartRecordingSession()
    {
        try { _capture.Stop(); } catch { }
        var kind = MovementOn ? CaptureKind.RecordMovement : CaptureKind.RecordClicksOnly;
        if (!TryStartCapture(kind))
        {
            _recording = false;
            ResetOpenSegment();
            ResetCaptureGestureState();
            RefreshCaptureUi();
            return;
        }
        ResetCaptureGestureState();
        RefreshCaptureUi();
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
        // Resolve any gesture still being held when recording stopped as a static
        // click so the leading move (if any) and the press are not dropped.
        if (_pendingGesture is { } pending)
        {
            if (_closedLeadingMove is { } lead)
                lead.EndClickButton = pending.Button;
            _closedLeadingMove = null;
            _pendingGesture = null;
            ResetOpenSegment();
            Rows.Add(new ActionRowViewModel(new ClickRow
            {
                X = pending.X,
                Y = pending.Y,
                DelayMs = 0,
                Button = pending.Button,
                Origin = RowOrigin.Recorded,
            }, this));
        }
        CloseOpenSegmentIntoRow(endClick: null);
        _recording = false;
        ResetOpenSegment();
        RefreshCaptureUi();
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
            DelayMs = 0,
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

        if (gesture.HadMove)
        {
            // Real drag: close the open held-movement path as a MoveRow that holds
            // the button from its start through to its end. No standalone click row.
            CloseOpenSegmentIntoDrag(gesture.Button);
            _closedLeadingMove = null;
            return;
        }

        // Static click: tag the leading move as ending with a click and emit the
        // click row at the press point, matching the existing move-then-click output.
        if (_closedLeadingMove is { } lead)
            lead.EndClickButton = gesture.Button;
        _closedLeadingMove = null;
        ResetOpenSegment();
        Rows.Add(new ActionRowViewModel(new ClickRow
        {
            X = down.X,
            Y = down.Y,
            DelayMs = 0,
            Button = gesture.Button,
            Origin = RowOrigin.Recorded,
        }, this));
        StatusMessage = $"Recorded click ({down.X}, {down.Y}).";
    }

    public void OnMovesSampled(MoveSegmentDelta delta)
    {
        if (!_recording || !MovementOn)
        {
            _log.Info($"Move samples dropped — recording={_recording}, movementOn={MovementOn}, batch={delta.Points.Count}.");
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
            DelayMs = 0,
            SpeedMode = SpeedMode.Fixed,
            FixedSpeedPxPerSec = 500,
            EndClickButton = endClick,
            Origin = RowOrigin.Recorded,
        };
        _log.Info($"Movement row added — {_segment.Count} points, endClick={endClick?.ToString() ?? "none"}.");
        Rows.Add(new ActionRowViewModel(move, this));
        ResetOpenSegment();
        return move;
    }

    private void CloseOpenSegmentIntoDrag(MouseButton button)
    {
        if (!_segmentOpen || _segment.Count < 2)
        {
            ResetOpenSegment();
            return;
        }
        var last = _segment[^1];
        var move = new MoveRow
        {
            Points = _segment.ToList(),
            X = last.X,
            Y = last.Y,
            DelayMs = 0,
            SpeedMode = SpeedMode.Fixed,
            FixedSpeedPxPerSec = 500,
            StartClickButton = button,
            Origin = RowOrigin.Recorded,
        };
        _log.Info($"Drag row added — {_segment.Count} points, startClick={button}.");
        Rows.Add(new ActionRowViewModel(move, this));
        ResetOpenSegment();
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
        if (_engine.IsRunning)
        {
            StatusMessage = "Start ignored — a run is already active (stop or kill first).";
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
        var humanizationProblems = _editor.Humanization.Validate();
        if (humanizationProblems.Count > 0)
        {
            StatusMessage = "Cannot start: " + humanizationProblems[0];
            _log.Warn("Run start refused: " + humanizationProblems[0]);
            return;
        }

        var plan = new SequencePlan(
            Rows.Select(r => ActionRow.DeepCopy(r.Row)).ToList(),
            Snapshot(_editor.RunSettings),
            Snapshot(_editor.Humanization));

        if (!_engine.TryStart(plan))
            return;

        StatusMessage = $"Run started ({DescribeMode(_editor.RunSettings.Mode)}).";
        ArmAbortWatchIfConfigured(_editor.RunSettings.AbortOnManualMove);
    }    public void RequestGracefulStop()
    {
        if (!_engine.IsRunning)
        {
            StatusMessage = "No run is active.";
            return;
        }
        _engine.RequestGracefulStop();
    }

    public void KillRun()
    {
        if (_runState.Current == RunPhase.Idle)
            return;
        _engine.Kill();
    }

    public void NotifyGracefulStopRequested()
        => StatusMessage = "Stopping — finishing the current action, then halting.";

    private static RunSettings Snapshot(RunSettings s)
        => new()
        {
            Mode = s.Mode,
            CycleCount = s.CycleCount,
            DurationSeconds = s.DurationSeconds,
            AbortOnManualMove = s.AbortOnManualMove,
        };

    private static HumanizationSettings Snapshot(HumanizationSettings h)
        => new()
        {
            DelayJitterEnabled = h.DelayJitterEnabled,
            JitterPercent = h.JitterPercent,
            PositionOffsetEnabled = h.PositionOffsetEnabled,
            OffsetRadiusPx = h.OffsetRadiusPx,
        };

    private string DescribeMode(RunMode mode)
        => mode switch
        {
            RunMode.Cycles => $"cycles × {_editor.RunSettings.CycleCount}",
            RunMode.Duration => $"duration {_editor.RunSettings.DurationSeconds}s",
            _ => "infinite",
        };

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
                OnPropertyChanged(nameof(IsProfileSelected));
        }
    }

    private ProfileSummary? _selectedProfile;

    public bool IsProfileSelected => SelectedProfile is not null;

    public void RefreshProfileList()
    {
        var summaries = _profiles.LoadOrScan();
        ProfileList.Clear();
        foreach (var summary in summaries)
            ProfileList.Add(summary);
        if (SelectedProfile is not null
            && ProfileList.FirstOrDefault(p => string.Equals(p.Name, SelectedProfile.Name,
                    StringComparison.OrdinalIgnoreCase)) is not { } kept)
        {
            SelectedProfile = null;
        }
        StatusMessage = $"Profiles refreshed — {ProfileList.Count} valid file(s) in {_profiles.ProfilesDirectory}.";
    }

    public void AutoLoadProfilesAtStartup()
    {
        var summaries = _profiles.LoadOrScan();
        ProfileList.Clear();
        foreach (var summary in summaries)
            ProfileList.Add(summary);
        _log.Info($"Startup profile scan: {ProfileList.Count} valid profile(s).");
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
    }

    private Profile BuildEditorProfile(string name)
        => new()
        {
            Name = name,
            Rows = Rows.Select(r => ActionRow.DeepCopy(r.Row)).ToList(),
            RunSettings = Snapshot(_editor.RunSettings),
            Humanization = Snapshot(_editor.Humanization),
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
        OnPropertyChanged(nameof(SelectedRunMode));
        OnPropertyChanged(nameof(CycleCountText));
        OnPropertyChanged(nameof(DurationSecondsText));
        OnPropertyChanged(nameof(AbortOnManualMove));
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
            case HotkeyId.StartRun:
                TryStartRun();
                break;
        }
    }

    public void ReportHotkeyResults(IReadOnlyDictionary<HotkeyId, HotkeyResult> results)
    {
        foreach (var (id, result) in results)
        {
            if (!result.Success && result.Error is not null)
                ErrorReporter.Warn(_log, $"Shortcut inactive — {result.Error}");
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

    public bool IsPicking
    {
        get => _picking;
        private set => SetProperty(ref _picking, value);
    }

    public bool IsRecording
    {
        get => _recording;
        private set => SetProperty(ref _recording, value);
    }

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
        IsPicking = _picking;
        IsRecording = _recording;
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
