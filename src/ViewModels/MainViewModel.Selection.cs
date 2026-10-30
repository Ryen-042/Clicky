using System.Globalization;
using System.Windows;
using System.Windows.Input;
using Clicky.Infrastructure;
using Clicky.Models;

namespace Clicky.ViewModels;

/// <summary>
/// Multi-row selection and the actions that work on it (enable/disable, group, duplicate,
/// move, delete, delay), the movement-speed defaults/bulk apply, and the start-delay field.
/// </summary>
public partial class MainViewModel
{
    /// <summary>Asks for one line of text (title, label, initial value); null when cancelled. Wired by the app.</summary>
    public Func<string, string, string, string?>? TextPrompt { get; set; }

    public ICommand EnableSelectedCommand { get; private set; } = null!;
    public ICommand DisableSelectedCommand { get; private set; } = null!;
    public ICommand GroupSelectedCommand { get; private set; } = null!;
    public ICommand UngroupSelectedCommand { get; private set; } = null!;
    public ICommand SelectGroupCommand { get; private set; } = null!;
    public ICommand DuplicateSelectedCommand { get; private set; } = null!;
    public ICommand MoveSelectedUpCommand { get; private set; } = null!;
    public ICommand MoveSelectedDownCommand { get; private set; } = null!;
    public ICommand DeleteSelectedCommand { get; private set; } = null!;
    public ICommand SetDelaySelectedCommand { get; private set; } = null!;
    public ICommand ApplyMoveSpeedCommand { get; private set; } = null!;
    public ICommand MoveSelectedToStepCommand { get; private set; } = null!;

    private void InitSelectionCommands()
    {
        Func<bool> any = () => HasSelection;
        EnableSelectedCommand = new RelayCommand(() => SetSelectedEnabled(true), any);
        DisableSelectedCommand = new RelayCommand(() => SetSelectedEnabled(false), any);
        Func<bool> adjacent = () => HasSelection && SelectionContiguous;
        GroupSelectedCommand = new RelayCommand(GroupSelected, adjacent);
        UngroupSelectedCommand = new RelayCommand(UngroupSelected, any);
        SelectGroupCommand = new RelayCommand(SelectGroup, any);
        DuplicateSelectedCommand = new RelayCommand(DuplicateSelected, any);
        MoveSelectedUpCommand = new RelayCommand(() => MoveSelected(-1), adjacent);
        MoveSelectedDownCommand = new RelayCommand(() => MoveSelected(1), adjacent);
        DeleteSelectedCommand = new RelayCommand(DeleteSelected, any);
        SetDelaySelectedCommand = new RelayCommand(SetDelaySelected, any);
        ApplyMoveSpeedCommand = new RelayCommand(ApplyMoveSpeed);
        MoveSelectedToStepCommand = new RelayCommand(MoveSelectedToStep, adjacent);
    }

    // ------------------------------------------------------------- selection

    public int SelectedCount => Rows.Count(r => r.IsSelected);
    public bool HasSelection => Rows.Any(r => r.IsSelected);

    public string SelectionText => HasSelection ? $"{SelectedCount} selected" : "none selected";

    public string ApplySpeedLabel => HasSelection ? $"Apply to {SelectedCount} selected" : "Apply to all movement rows";

    /// <summary>State of the header checkbox: every row ticked.</summary>
    public bool AllSelected
    {
        get => Rows.Count > 0 && Rows.All(r => r.IsSelected);
        set
        {
            foreach (var row in Rows)
                row.IsSelected = value;
        }
    }

    internal void OnRowSelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectionContiguous));
        OnPropertyChanged(nameof(SelectionText));
        OnPropertyChanged(nameof(ApplySpeedLabel));
        OnPropertyChanged(nameof(AllSelected));
        Application.Current?.Dispatcher.BeginInvoke(() => CommandManager.InvalidateRequerySuggested());
    }

    private List<ActionRowViewModel> SelectedRows() => Rows.Where(r => r.IsSelected).ToList();

    // --------------------------------------------------------------- actions

    private void SetSelectedEnabled(bool enabled)
    {
        var selected = SelectedRows();
        foreach (var row in selected)
            row.RowEnabled = enabled;
        StatusMessage = enabled
            ? $"Enabled {selected.Count} row(s)."
            : $"Disabled {selected.Count} row(s) — they stay in the list but are skipped during playback.";
    }

    private void DuplicateSelected()
    {
        var selected = SelectedRows();
        int at = Rows.IndexOf(selected[^1]) + 1;
        var copies = new List<ActionRowViewModel>();
        foreach (var row in selected)
        {
            var copy = ActionRow.DeepCopy(row.Row, newId: true);
            if (!SelectionContiguous)
                copy.Group = null; // copies placed after a scattered selection must not break a group
            copies.Add(new ActionRowViewModel(copy, this));
        }
        foreach (var copy in copies)
            Rows.Insert(at++, copy);

        foreach (var row in selected)
            row.IsSelected = false;
        foreach (var copy in copies)
            copy.IsSelected = true;
        StatusMessage = $"Duplicated {copies.Count} row(s); the copies are selected.";
    }

    /// <summary>Moves the whole selection one step; rows keep their relative order.</summary>
    private void MoveSelected(int direction)
    {
        if (direction < 0)
        {
            for (int i = 1; i < Rows.Count; i++)
                if (Rows[i].IsSelected && !Rows[i - 1].IsSelected)
                    Rows.Move(i, i - 1);
        }
        else
        {
            for (int i = Rows.Count - 2; i >= 0; i--)
                if (Rows[i].IsSelected && !Rows[i + 1].IsSelected)
                    Rows.Move(i, i + 1);
        }
    }

    /// <summary>Moves one row to the given 1-based step number (clamped to the list).</summary>
    public void SetRowNumber(ActionRowViewModel row, string text)
    {
        if (!int.TryParse(text, out int step))
        {
            StatusMessage = "Step number must be a whole number.";
            return;
        }
        int target = Math.Clamp(step, 1, Rows.Count) - 1;
        int from = Rows.IndexOf(row);
        if (from < 0 || from == target)
            return;
        Rows.Move(from, target);
        StatusMessage = $"Moved the row to step {target + 1}.";
        GoToRow(row);
    }

    private string _bulkStepText = "1";

    /// <summary>Step number that "Move to step" gives to the first ticked row.</summary>
    public string BulkStepText
    {
        get => _bulkStepText;
        set => SetProperty(ref _bulkStepText, value);
    }

    private void MoveSelectedToStep()
    {
        if (!int.TryParse(BulkStepText, out int step))
        {
            StatusMessage = "Step number must be a whole number.";
            return;
        }
        var selected = SelectedRows();
        int first = Rows.IndexOf(selected[0]);
        int target = Math.Clamp(step - 1, 0, Rows.Count - selected.Count);
        if (target == first)
            return;
        if (target < first)
            for (int i = 0; i < selected.Count; i++)
                Rows.Move(first + i, target + i);
        else
            for (int i = selected.Count - 1; i >= 0; i--)
                Rows.Move(first + i, target + i);
        StatusMessage = $"Moved {selected.Count} row(s) to start at step {target + 1}.";
        GoToRow(selected[0]);
    }

    private void DeleteSelected()
    {
        var selected = SelectedRows();
        if (selected.Count >= 3
            && MessageBox.Show($"Delete {selected.Count} rows? This cannot be undone.", "Clicky",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        foreach (var row in selected)
            Rows.Remove(row);
        StatusMessage = $"Deleted {selected.Count} row(s).";
    }

    private string _bulkDelayText = "100";

    /// <summary>Delay (ms) that "Set delay" writes to every selected row.</summary>
    public string BulkDelayText
    {
        get => _bulkDelayText;
        set => SetProperty(ref _bulkDelayText, value);
    }

    private void SetDelaySelected()
    {
        if (!int.TryParse(BulkDelayText, out int delay) || delay < 0 || delay > ActionRow.MaxDelayMs)
        {
            StatusMessage = $"Delay must be a whole number between 0 and {ActionRow.MaxDelayMs} ms.";
            return;
        }
        var selected = SelectedRows();
        foreach (var row in selected)
            row.TextDelay = delay.ToString();
        StatusMessage = $"Set the delay of {selected.Count} row(s) to {delay} ms.";
    }

    // ------------------------------------------- movement speed (defaults + apply)

    public SpeedMode MoveSpeedMode
    {
        get => _editor.Movement.SpeedMode;
        set
        {
            if (_editor.Movement.SpeedMode == value)
                return;
            _editor.Movement.SpeedMode = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsMoveDefaultFixed));
        }
    }

    public bool IsMoveDefaultFixed => _editor.Movement.SpeedMode == SpeedMode.Fixed;

    public string MoveSpeedText
    {
        get => _editor.Movement.FixedSpeedPxPerSec.ToString("0.##", CultureInfo.InvariantCulture);
        set
        {
            if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed)
                && parsed > 0 && parsed <= MovementDefaults.MaxFixedSpeedPxPerSec)
                _editor.Movement.FixedSpeedPxPerSec = parsed;
            else
                StatusMessage = $"Movement speed must be between 0 (exclusive) and {MovementDefaults.MaxFixedSpeedPxPerSec} px/s.";
            OnPropertyChanged();
        }
    }

    public string MoveScaleText
    {
        get => _editor.Movement.RealTimeScale.ToString("0.##", CultureInfo.InvariantCulture);
        set
        {
            if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed)
                && parsed >= MoveRow.MinRealTimeScale && parsed <= MoveRow.MaxRealTimeScale)
                _editor.Movement.RealTimeScale = parsed;
            else
                StatusMessage = $"Speed multiplier must be between {MoveRow.MinRealTimeScale} and {MoveRow.MaxRealTimeScale}.";
            OnPropertyChanged();
        }
    }

    private void ApplyMovementDefaults(MovementDefaults defaults)
    {
        _editor.Movement.SpeedMode = defaults.SpeedMode;
        _editor.Movement.FixedSpeedPxPerSec = defaults.FixedSpeedPxPerSec;
        _editor.Movement.RealTimeScale = defaults.RealTimeScale;
        OnPropertyChanged(nameof(MoveSpeedMode));
        OnPropertyChanged(nameof(IsMoveDefaultFixed));
        OnPropertyChanged(nameof(MoveSpeedText));
        OnPropertyChanged(nameof(MoveScaleText));
    }

    /// <summary>Writes the speed settings to the selected movement rows (all of them if nothing is selected).</summary>
    private void ApplyMoveSpeed()
    {
        var source = HasSelection ? SelectedRows() : Rows.ToList();
        var targets = source.Where(r => r.Row is MoveRow).ToList();
        if (targets.Count == 0)
        {
            StatusMessage = HasSelection
                ? "None of the selected rows is a movement row."
                : "There are no movement rows to change.";
            return;
        }
        foreach (var row in targets)
        {
            var move = (MoveRow)row.Row;
            move.SpeedMode = _editor.Movement.SpeedMode;
            move.FixedSpeedPxPerSec = _editor.Movement.FixedSpeedPxPerSec;
            move.RealTimeScale = _editor.Movement.RealTimeScale;
            row.RefreshFromModel();
        }
        string detail = _editor.Movement.SpeedMode == SpeedMode.Fixed
            ? $"Fixed {MoveSpeedText} px/s"
            : $"RealTime ×{MoveScaleText}";
        StatusMessage = $"Applied {detail} to {targets.Count} movement row(s).";
    }

    // ----------------------------------------------------------- start delay

    public string StartDelayText
    {
        get => _editor.RunSettings.StartDelaySeconds.ToString();
        set
        {
            if (int.TryParse(value, out int parsed) && parsed >= 0 && parsed <= RunSettings.MaxStartDelaySeconds)
                _editor.RunSettings.StartDelaySeconds = parsed;
            else
                ReportRunSettingProblem($"Start delay must be a whole number between 0 and {RunSettings.MaxStartDelaySeconds} seconds.");
            OnPropertyChanged();
        }
    }
}
