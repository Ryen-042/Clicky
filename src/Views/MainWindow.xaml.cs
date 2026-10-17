using System.Windows;
using System.Windows.Input;
using Clicky.Services;
using Clicky.ViewModels;

namespace Clicky.Views;

public partial class MainWindow : Window
{
    private MainViewModel ViewModel => (MainViewModel)DataContext;

    public MainWindow()
    {
        InitializeComponent();
    }

    private static App CurrentApp => (App)Application.Current;

    // Global shortcuts must not fire while the user is pressing a combination to assign.
    private void ShortcutBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        => CurrentApp.SetHotkeysSuspended(true);

    private void ShortcutBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        => CurrentApp.SetHotkeysSuspended(false);

    private void ShortcutBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.Tab or Key.Escape)
            return; // normal focus navigation

        e.Handled = true;
        if (key is Key.Back or Key.Delete && Keyboard.Modifiers == ModifierKeys.None)
        {
            ViewModel.AssignShortcut(null);
            return;
        }
        if (KeyNames.IsModifier(key) || key == Key.None)
            return; // wait for the real key

        var mods = HotkeyModifiers.None;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) mods |= HotkeyModifiers.Control;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) mods |= HotkeyModifiers.Alt;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) mods |= HotkeyModifiers.Shift;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Windows)) mods |= HotkeyModifiers.Win;
        ViewModel.AssignShortcut(ShortcutParser.Format(mods, key));
    }
}
