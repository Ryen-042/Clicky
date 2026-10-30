using System.Windows;
using System.Windows.Input;
using Clicky.Infrastructure;
using Clicky.Models;
using Clicky.Services;
using MouseButton = Clicky.Models.MouseButton;

namespace Clicky.ViewModels;

public sealed class ActionRowViewModel : ViewModelBase
{
    private readonly ActionRow _row;
    private readonly MainViewModel _main;

    private string _textX;
    private string _textY;
    private string _textDelay;
    private double _fixedSpeedPxPerSec;
    private SpeedMode _speedMode;

    public ActionRowViewModel(ActionRow row, MainViewModel main)
    {
        _row = row;
        _main = main;
        _textX = row.X.ToString();
        _textY = row.Y.ToString();
        _textDelay = row.DelayMs.ToString();
        _fixedSpeedPxPerSec = row is MoveRow m ? m.FixedSpeedPxPerSec : 500;
        _speedMode = row is MoveRow mv ? mv.SpeedMode : SpeedMode.Fixed;

        MoveUpCommand = new RelayCommand(() => _main.MoveRowUp(this), () => _main.CanMoveRowUp(this));
        MoveDownCommand = new RelayCommand(() => _main.MoveRowDown(this), () => _main.CanMoveRowDown(this));
        DeleteCommand = new RelayCommand(() => _main.DeleteRow(this));
    }

    public ActionRow Row => _row;

    /// <summary>1-based position in the sequence (shown in the "#" column and on the overlay).</summary>
    public int Number
    {
        get => _number;
        set
        {
            if (SetProperty(ref _number, value))
                OnPropertyChanged(nameof(NumberText));
        }
    }

    private int _number;

    /// <summary>The step number as editable text; entering another number moves the row there.</summary>
    public string NumberText
    {
        get => _number.ToString();
        set
        {
            _main.SetRowNumber(this, value);
            OnPropertyChanged();   // snaps the box back to the real number if the input was rejected
        }
    }
    public Guid Id => _row.Id;
    public ActionType Type => _row.Type;
    public RowOrigin Origin => _row.Origin;
    public bool IsRecorded => _row.Origin == RowOrigin.Recorded;
    public bool IsClick => _row is ClickRow;
    public bool IsMove => _row is MoveRow;
    public bool IsKey => _row is KeyRow;
    public bool HasPosition => _row is not KeyRow;

    public string KeySummary => _row is KeyRow k
        ? KeyNames.Summarize(k.Keys, k.Mode)
        : string.Empty;

    public bool IsGapActive => _row is KeyRow { Mode: KeyMode.Sequence };
    public bool IsHoldActive => _row is KeyRow { Mode: KeyMode.Sequence or KeyMode.Chord };

    public KeyMode KeyMode
    {
        get => _row is KeyRow k ? k.Mode : KeyMode.Sequence;
        set
        {
            if (_row is KeyRow k && k.Mode != value)
            {
                k.Mode = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(KeySummary));
                OnPropertyChanged(nameof(IsGapActive));
                OnPropertyChanged(nameof(IsHoldActive));
            }
        }
    }

    public string HoldText
    {
        get => _row is KeyRow k ? k.HoldMs.ToString() : string.Empty;
        set => SetKeyTiming(value, isHold: true);
    }

    public string GapText
    {
        get => _row is KeyRow k ? k.GapMs.ToString() : string.Empty;
        set => SetKeyTiming(value, isHold: false);
    }

    private void SetKeyTiming(string text, bool isHold)
    {
        if (_row is not KeyRow k)
            return;
        int max = isHold ? KeyRow.MaxHoldMs : KeyRow.MaxGapMs;
        string label = isHold ? "Hold time" : "Gap";
        if (!int.TryParse(text, out int parsed) || parsed < 0 || parsed > max)
            ReportProblem($"{label} must be a whole number between 0 and {max} ms.");
        else if (isHold)
            k.HoldMs = parsed;
        else
            k.GapMs = parsed;
        OnPropertyChanged(isHold ? nameof(HoldText) : nameof(GapText));
    }

    public static KeyMode[] KeyModeValues { get; } = [KeyMode.Sequence, KeyMode.Chord, KeyMode.Down, KeyMode.Up];

    public string TypeLabel => _row.Type switch
    {
        ActionType.Click => "Click",
        ActionType.Move => "Move",
        ActionType.Key => "Keys",
        _ => "?",
    };

    public ICommand MoveUpCommand { get; }
    public ICommand MoveDownCommand { get; }
    public ICommand DeleteCommand { get; }

    public string TextX
    {
        get => _textX;
        set => SetCoordinate(value, true);
    }

    public string TextY
    {
        get => _textY;
        set => SetCoordinate(value, false);
    }

    public string TextDelay
    {
        get => _textDelay;
        set => SetDelay(value);
    }

    public MouseButton Button
    {
        get => _row is ClickRow c ? c.Button : MouseButton.Left;
        set
        {
            if (_row is ClickRow click && click.Button != value)
            {
                click.Button = value;
                OnPropertyChanged();
            }
        }
    }

    public bool HasEndClick => _row is MoveRow { EndClickButton: not null };

    public bool HasStartClick => _row is MoveRow { StartClickButton: not null };

    public bool IsFixedSpeedActive => _row is MoveRow { SpeedMode: SpeedMode.Fixed };
    public bool IsRealTimeActive => _row is MoveRow { SpeedMode: SpeedMode.RealTime };

    // ----------------------------------------------- selection / enable / group

    private bool _isSelected;

    /// <summary>Ticked in the "#" column; bulk actions apply to the ticked rows.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value))
                _main.OnRowSelectionChanged();
        }
    }

    /// <summary>False = the row stays in the list but is skipped during playback.</summary>
    public bool RowEnabled
    {
        get => _row.Enabled;
        set
        {
            if (_row.Enabled == value)
                return;
            _row.Enabled = value;
            OnPropertyChanged();
            _main.OnGroupsChanged();
        }
    }

    public string? Group
    {
        get => _row.Group;
        set
        {
            _row.Group = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasGroup));
            _main.OnGroupsChanged();
        }
    }

    public bool HasGroup => !string.IsNullOrEmpty(_row.Group);

    /// <summary>Color of the row's group (transparent when it has none).</summary>
    public System.Windows.Media.Brush GroupBrush => _main.BrushForGroup(_row.Group);

    internal void RefreshGroupVisuals() => OnPropertyChanged(nameof(GroupBrush));

    private bool _isHighlighted;

    /// <summary>Briefly true after "Go to" so the row is easy to spot.</summary>
    public bool IsHighlighted
    {
        get => _isHighlighted;
        private set => SetProperty(ref _isHighlighted, value);
    }

    internal async void Flash()
    {
        IsHighlighted = true;
        await Task.Delay(1500);
        IsHighlighted = false;
    }

    /// <summary>Short description for lists (Groups tab).</summary>
    public string Summary => _row switch
    {
        ClickRow c => $"({c.X}, {c.Y}) {c.Button}",
        MoveRow m => $"→ ({m.X}, {m.Y})",
        KeyRow k => KeyNames.Summarize(k.Keys, k.Mode),
        _ => string.Empty,
    };

    /// <summary>RealTime speed multiplier ("×1.5" = 50% faster than recorded).</summary>
    public string ScaleText
    {
        get => _row is MoveRow m ? m.RealTimeScale.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) : string.Empty;
        set
        {
            if (_row is MoveRow m)
            {
                if (double.TryParse(value, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out double parsed)
                    && parsed >= MoveRow.MinRealTimeScale && parsed <= MoveRow.MaxRealTimeScale)
                    m.RealTimeScale = parsed;
                else
                    ReportProblem($"Speed multiplier must be between {MoveRow.MinRealTimeScale} and {MoveRow.MaxRealTimeScale}.");
            }
            OnPropertyChanged();
        }
    }

    public SpeedMode SpeedMode
    {
        get => _speedMode;
        set
        {
            if (_row is MoveRow move && move.SpeedMode != value)
            {
                move.SpeedMode = value;
                _speedMode = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsFixedSpeedActive));
                OnPropertyChanged(nameof(IsRealTimeActive));
            }
            else if (_row is not MoveRow)
            {
                _speedMode = value;
            }
        }
    }

    public double FixedSpeedPxPerSec
    {
        get => _fixedSpeedPxPerSec;
        set
        {
            if (_row is MoveRow move && Math.Abs(move.FixedSpeedPxPerSec - value) > 0.001 && value > 0)
            {
                move.FixedSpeedPxPerSec = value;
                _fixedSpeedPxPerSec = value;
                OnPropertyChanged();
            }
        }
    }

    internal void RefreshFromModel()
    {
        _textX = _row.X.ToString();
        _textY = _row.Y.ToString();
        _textDelay = _row.DelayMs.ToString();
        if (_row is MoveRow m)
        {
            _speedMode = m.SpeedMode;
            _fixedSpeedPxPerSec = m.FixedSpeedPxPerSec;
        }
        OnPropertyChanged(nameof(TextX));
        OnPropertyChanged(nameof(TextY));
        OnPropertyChanged(nameof(TextDelay));
        OnPropertyChanged(nameof(SpeedMode));
        OnPropertyChanged(nameof(FixedSpeedPxPerSec));
        OnPropertyChanged(nameof(ScaleText));
        OnPropertyChanged(nameof(IsFixedSpeedActive));
        OnPropertyChanged(nameof(IsRealTimeActive));
        OnPropertyChanged(nameof(Button));
        OnPropertyChanged(nameof(HasEndClick));
        OnPropertyChanged(nameof(HasStartClick));
    }

    private void SetCoordinate(string text, bool isX)
    {
        if (!int.TryParse(text, out int parsed))
        {
            ReportProblem($"'{text}' is not a valid integer coordinate.");
            RaiseRevert(isX);
            return;
        }

        var bounds = _main.DesktopBounds;
        if (!CoordinateMath.IsInBounds(parsed, isX ? _row.Y : _row.X, bounds, out string guidance))
        {
            ReportProblem(guidance);
            RaiseRevert(isX);
            return;
        }

        if (isX)
        {
            if (_row.X == parsed)
                return;
            ApplyCoordinate(parsed, isX);
            _row.X = parsed;
            _textX = text.Trim();
        }
        else
        {
            if (_row.Y == parsed)
                return;
            ApplyCoordinate(parsed, isX);
            _row.Y = parsed;
            _textY = text.Trim();
        }
        OnPropertyChanged(isX ? nameof(TextX) : nameof(TextY));
    }

    private void ApplyCoordinate(int parsed, bool isX)
    {
        if (_row is not MoveRow move)
            return;
        int other = isX ? _row.Y : _row.X;
        if (isX)
            move.SetEndpoint(parsed, other);
        else
            move.SetEndpoint(other, parsed);
    }

    private void SetDelay(string text)
    {
        if (!int.TryParse(text, out int parsed))
        {
            ReportProblem($"'{text}' is not a valid delay in milliseconds.");
            _textDelay = _row.DelayMs.ToString();
            OnPropertyChanged(nameof(TextDelay));
            return;
        }
        if (parsed < 0 || parsed > ActionRow.MaxDelayMs)
        {
            ReportProblem($"Delay must be between 0 and {ActionRow.MaxDelayMs} ms.");
            _textDelay = _row.DelayMs.ToString();
            OnPropertyChanged(nameof(TextDelay));
            return;
        }
        _row.DelayMs = parsed;
        _textDelay = text.Trim();
        OnPropertyChanged(nameof(TextDelay));
    }

    private void RaiseRevert(bool isX)
    {
        if (isX)
        {
            _textX = _row.X.ToString();
            OnPropertyChanged(nameof(TextX));
        }
        else
        {
            _textY = _row.Y.ToString();
            OnPropertyChanged(nameof(TextY));
        }
    }

    private void ReportProblem(string message) => _main.ReportRowProblem(message);

    public static MouseButton[] ButtonValues { get; } =
        [MouseButton.Left, MouseButton.Right, MouseButton.Middle, MouseButton.X1, MouseButton.X2];

    public static SpeedMode[] SpeedModeValues { get; } = [SpeedMode.Fixed, SpeedMode.RealTime];

    public override string ToString() => $"{TypeLabel} ({_row.X}, {_row.Y})";
}
