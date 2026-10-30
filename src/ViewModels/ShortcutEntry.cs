using System.Windows.Input;
using Clicky.Infrastructure;
using Clicky.Services;

namespace Clicky.ViewModels;

/// <summary>One row of the Shortcuts tab: a built-in action and its current key combination.</summary>
public sealed class ShortcutEntry : ViewModelBase
{
    private string _text;

    public ShortcutEntry(HotkeyId id, string label, Action<ShortcutEntry> reset)
    {
        Id = id;
        Label = label;
        _text = AppSettings.Shortcut(id);
        ResetCommand = new RelayCommand(() => reset(this));
    }

    public HotkeyId Id { get; }
    public string Label { get; }
    public ICommand ResetCommand { get; }

    public string Text
    {
        get => _text;
        set => SetProperty(ref _text, value);
    }
}
