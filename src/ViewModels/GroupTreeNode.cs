using System.Windows.Input;
using System.Windows.Media;
using Clicky.Infrastructure;

namespace Clicky.ViewModels;

/// <summary>A node of the Groups tab: a group (with entries as children) or one entry of a group.</summary>
public sealed class GroupTreeNode : ViewModelBase
{
    private readonly Action<bool>? _expandedChanged;
    private bool _isExpanded;

    public GroupTreeNode(string header, Brush brush, bool isDisabled, bool isExpanded = true,
        Action<bool>? expandedChanged = null)
    {
        Header = header;
        Brush = brush;
        IsDisabled = isDisabled;
        _isExpanded = isExpanded;
        _expandedChanged = expandedChanged;
    }

    public string Header { get; }
    public Brush Brush { get; }
    public bool IsDisabled { get; }
    public IReadOnlyList<GroupTreeNode> Items { get; init; } = Array.Empty<GroupTreeNode>();

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (SetProperty(ref _isExpanded, value))
                _expandedChanged?.Invoke(value);
        }
    }

    public ICommand GoToCommand { get; init; } = null!;
    public ICommand SelectCommand { get; init; } = null!;
    public ICommand EnableCommand { get; init; } = null!;
    public ICommand DisableCommand { get; init; } = null!;
    public ICommand RemoveCommand { get; init; } = null!;
    public ICommand DeleteCommand { get; init; } = null!;

    /// <summary>Only set on group nodes.</summary>
    public ICommand? RenameCommand { get; init; }
}
