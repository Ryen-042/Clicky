using System.Windows;
using System.Windows.Media;
using Clicky.Infrastructure;
using Clicky.Models;

namespace Clicky.ViewModels;

/// <summary>
/// Row groups: a group is a named, colored label on rows that sit next to each other. Grouping
/// never reorders rows, and a row belongs to at most one group.
/// </summary>
public partial class MainViewModel
{
    private static readonly Brush[] GroupPalette = new[]
    {
        "#E57373", "#4FC3F7", "#81C784", "#FFB74D", "#BA68C8",
        "#4DB6AC", "#F06292", "#A1887F", "#DCE775", "#7986CB",
    }.Select(hex =>
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return (Brush)brush;
    }).ToArray();

    private readonly Dictionary<string, Brush> _groupBrushes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _groupExpanded = new(StringComparer.OrdinalIgnoreCase);
    private GroupTreeNode? _selectedGroupNode;

    public IReadOnlyList<GroupTreeNode> GroupTree { get; private set; } = Array.Empty<GroupTreeNode>();
    public bool HasGroups => GroupTree.Count > 0;

    public GroupTreeNode? SelectedGroupNode
    {
        get => _selectedGroupNode;
        set => SetProperty(ref _selectedGroupNode, value);
    }

    /// <summary>Raised to scroll the row list to a row (Groups tab, "Go to").</summary>
    public event Action<ActionRowViewModel>? ScrollToRowRequested;

    internal void OnGroupsChanged() => ScheduleRenumber();

    internal Brush BrushForGroup(string? group)
        => group is not null && _groupBrushes.TryGetValue(group, out var brush) ? brush : Brushes.Transparent;

    // ------------------------------------------------------------ adjacency

    /// <summary>True when the ticked rows form one unbroken run in the list.</summary>
    public bool SelectionContiguous
    {
        get
        {
            var indices = Enumerable.Range(0, Rows.Count).Where(i => Rows[i].IsSelected).ToList();
            return indices.Count > 0 && indices[^1] - indices[0] + 1 == indices.Count;
        }
    }

    private bool GroupIsContiguous(string name)
    {
        var indices = Enumerable.Range(0, Rows.Count)
            .Where(i => string.Equals(Rows[i].Group, name, StringComparison.OrdinalIgnoreCase)).ToList();
        return indices.Count == 0 || indices[^1] - indices[0] + 1 == indices.Count;
    }

    // ------------------------------------------------------------- assigning

    /// <summary>
    /// Puts <paramref name="rows"/> into group <paramref name="name"/> (null = no group). Every group
    /// involved must stay one unbroken run, otherwise nothing changes.
    /// </summary>
    private bool TryAssignGroup(IReadOnlyList<ActionRowViewModel> rows, string? name, out string error)
    {
        error = string.Empty;
        var previous = rows.Select(r => r.Group).ToList();
        var affected = previous.Where(g => !string.IsNullOrEmpty(g)).Select(g => g!)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        foreach (var row in rows)
            row.Group = name;

        var toCheck = affected.ToList();
        if (!string.IsNullOrEmpty(name))
            toCheck.Add(name);
        string? broken = toCheck.FirstOrDefault(g => !GroupIsContiguous(g));
        if (broken is null)
            return true;

        for (int i = 0; i < rows.Count; i++)
            rows[i].Group = previous[i];
        error = string.Equals(broken, name, StringComparison.OrdinalIgnoreCase)
            ? $"Group '{broken}' already exists elsewhere in the list; a group must be one unbroken run of rows."
            : $"That would split group '{broken}' into separate parts. Select the rows at the start or end of the group, or the whole group.";
        return false;
    }

    private void GroupSelected()
    {
        var selected = SelectedRows();
        if (selected.Count == 0)
            return;
        if (!SelectionContiguous)
        {
            StatusMessage = "Only rows that are next to each other can be grouped (grouping never reorders rows).";
            return;
        }

        var current = selected.Select(r => r.Group).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        string initial = current.Count == 1 && !string.IsNullOrEmpty(current[0]) ? current[0]! : string.Empty;
        string? name = TextPrompt?.Invoke("Group rows", "Group name:", initial)?.Trim();
        if (string.IsNullOrEmpty(name))
            return;
        if (name.Length > ActionRow.MaxGroupNameLength)
            name = name[..ActionRow.MaxGroupNameLength];

        // A row can only be in one group: moving it out of another group needs a confirmation.
        var leaving = selected.Where(r => r.HasGroup
            && !string.Equals(r.Group, name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (leaving.Count > 0)
        {
            string oldGroups = string.Join("', '", leaving.Select(r => r.Group).Distinct(StringComparer.OrdinalIgnoreCase));
            if (MessageBox.Show(
                    $"{leaving.Count} of the selected rows already belong to '{oldGroups}'. "
                    + $"Move them to '{name}'? They will leave their current group.",
                    "Clicky", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
        }

        if (!TryAssignGroup(selected, name, out string error))
        {
            StatusMessage = error;
            return;
        }
        StatusMessage = $"Grouped {selected.Count} row(s) as '{name}'.";
    }

    private void UngroupSelected()
    {
        var selected = SelectedRows();
        if (!TryAssignGroup(selected, null, out string error))
        {
            StatusMessage = error;
            return;
        }
        StatusMessage = $"Removed {selected.Count} row(s) from their group.";
    }

    /// <summary>Extends the selection to every row that shares a group with a selected row.</summary>
    private void SelectGroup()
    {
        var groups = SelectedRows().Select(r => r.Group).Where(g => !string.IsNullOrEmpty(g))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (groups.Count == 0)
        {
            StatusMessage = "The selected rows are not in a group.";
            return;
        }
        foreach (var row in Rows.Where(r => r.Group is not null && groups.Contains(r.Group)))
            row.IsSelected = true;
        StatusMessage = $"Selected {SelectedCount} row(s) in group '{string.Join("', '", groups)}'.";
    }

    // ------------------------------------------------------------ navigation

    /// <summary>Right-click behaviour: act on the clicked row alone unless it is already ticked.</summary>
    public void SelectOnly(ActionRowViewModel row)
    {
        foreach (var other in Rows)
            other.IsSelected = ReferenceEquals(other, row);
    }

    public void GoToRow(ActionRowViewModel row)
    {
        ScrollToRowRequested?.Invoke(row);
        row.Flash();
    }

    // ------------------------------------------------- colors + Groups tab tree

    /// <summary>Recomputes group colors and the tree; runs after list/group/enabled changes.</summary>
    private void RebuildGroups()
    {
        var order = Rows.Where(r => r.HasGroup).GroupBy(r => r.Group!, StringComparer.OrdinalIgnoreCase).ToList();

        _groupBrushes.Clear();
        for (int i = 0; i < order.Count; i++)
            _groupBrushes[order[i].Key] = GroupPalette[i % GroupPalette.Length];
        foreach (var row in Rows)
            row.RefreshGroupVisuals();

        GroupTree = order.Select(group =>
        {
            string name = group.Key;
            var members = group.ToList();
            bool expanded = !_groupExpanded.TryGetValue(name, out bool saved) || saved;
            return new GroupTreeNode(
                $"{name}  ({members.Count})", _groupBrushes[name], members.All(r => !r.RowEnabled), expanded,
                value => _groupExpanded[name] = value)
            {
                Items = members.Select(CreateEntryNode).ToList(),
                GoToCommand = new RelayCommand(() => GoToRow(members[0])),
                SelectCommand = new RelayCommand(() =>
                {
                    foreach (var row in Rows)
                        row.IsSelected = members.Contains(row);
                }),
                EnableCommand = new RelayCommand(() => SetEnabled(members, true)),
                DisableCommand = new RelayCommand(() => SetEnabled(members, false)),
                RemoveCommand = new RelayCommand(() => UngroupRows(members)),
                DeleteCommand = new RelayCommand(() => DeleteRows(members)),
                RenameCommand = new RelayCommand(() => RenameGroup(name, members)),
            };
        }).ToList();

        OnPropertyChanged(nameof(GroupTree));
        OnPropertyChanged(nameof(HasGroups));
        SelectedGroupNode = null;
    }

    private GroupTreeNode CreateEntryNode(ActionRowViewModel row)
    {
        var single = new List<ActionRowViewModel> { row };
        return new GroupTreeNode($"#{row.Number}  {row.TypeLabel}  {row.Summary}", _groupBrushes[row.Group!], !row.RowEnabled)
        {
            GoToCommand = new RelayCommand(() => GoToRow(row)),
            SelectCommand = new RelayCommand(() => SelectOnly(row)),
            EnableCommand = new RelayCommand(() => SetEnabled(single, true)),
            DisableCommand = new RelayCommand(() => SetEnabled(single, false)),
            RemoveCommand = new RelayCommand(() => UngroupRows(single)),
            DeleteCommand = new RelayCommand(() => DeleteRows(single)),
        };
    }

    private void SetEnabled(IReadOnlyList<ActionRowViewModel> rows, bool enabled)
    {
        foreach (var row in rows)
            row.RowEnabled = enabled;
        StatusMessage = enabled ? $"Enabled {rows.Count} row(s)." : $"Disabled {rows.Count} row(s).";
    }

    private void UngroupRows(IReadOnlyList<ActionRowViewModel> rows)
    {
        if (!TryAssignGroup(rows, null, out string error))
            StatusMessage = error;
        else
            StatusMessage = $"Removed {rows.Count} row(s) from their group.";
    }

    private void DeleteRows(IReadOnlyList<ActionRowViewModel> rows)
    {
        if (rows.Count >= 3
            && MessageBox.Show($"Delete {rows.Count} rows? This cannot be undone.", "Clicky",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        foreach (var row in rows)
            Rows.Remove(row);
        StatusMessage = $"Deleted {rows.Count} row(s).";
    }

    private void RenameGroup(string oldName, IReadOnlyList<ActionRowViewModel> members)
    {
        string? name = TextPrompt?.Invoke("Rename group", "Group name:", oldName)?.Trim();
        if (string.IsNullOrEmpty(name) || string.Equals(name, oldName, StringComparison.Ordinal))
            return;
        if (name.Length > ActionRow.MaxGroupNameLength)
            name = name[..ActionRow.MaxGroupNameLength];
        if (!TryAssignGroup(members, name, out string error))
            StatusMessage = error;
        else
            StatusMessage = $"Renamed group '{oldName}' to '{name}'.";
    }
}
