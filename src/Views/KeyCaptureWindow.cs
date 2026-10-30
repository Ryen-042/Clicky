using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Clicky.Models;
using Clicky.Services;

namespace Clicky.Views;

/// <summary>
/// Modal dialog that records keystrokes: the user presses the keys in order, picks how long
/// each stays down (hold) and the pause between presses (gap), and chooses between pressing
/// them one after another or all together as a chord.
/// </summary>
public sealed class KeyCaptureWindow : Window
{
    private readonly List<Key> _keys = new();
    private readonly TextBlock _captured = new()
    {
        FontSize = 20,
        FontWeight = FontWeights.SemiBold,
        TextWrapping = TextWrapping.Wrap,
        MinHeight = 56,
    };
    private readonly RadioButton _sequence = new() { Content = "One after another (sequence)", IsChecked = true, Margin = new Thickness(0, 0, 0, 2) };
    private readonly RadioButton _chord = new() { Content = "All together (chord, e.g. Ctrl+C)", Margin = new Thickness(0, 0, 0, 2) };
    private readonly RadioButton _down = new() { Content = "Press and keep held (key down) until a Release row", Margin = new Thickness(0, 0, 0, 2) };
    private readonly RadioButton _up = new() { Content = "Release keys held earlier (key up)" };
    private readonly TextBox _hold = new() { Text = KeyRow.DefaultHoldMs.ToString(), Width = 70, Height = 24, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBox _gap = new() { Text = KeyRow.DefaultGapMs.ToString(), Width = 70, Height = 24, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _add = new() { Content = "Add to sequence", MinWidth = 110, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 0), IsDefault = false };

    private bool _modeChosenByUser;
    private bool _updatingMode;
    private KeySequenceSpec? _result;

    private KeyCaptureWindow()
    {
        Title = "Add keys";
        Width = 460;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var remove = new Button { Content = "Remove last", Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 0), Focusable = false };
        var clear = new Button { Content = "Clear", Padding = new Thickness(10, 4, 10, 4), Focusable = false };
        var cancel = new Button { Content = "Cancel", Padding = new Thickness(10, 4, 10, 4), IsCancel = true, Focusable = false };
        _add.Focusable = false;
        remove.Click += (_, _) => { if (_keys.Count > 0) _keys.RemoveAt(_keys.Count - 1); Refresh(); };
        clear.Click += (_, _) => { _keys.Clear(); Refresh(); };
        cancel.Click += (_, _) => Close();
        _add.Click += (_, _) => Commit();
        _sequence.Checked += (_, _) => OnModeClicked();
        _chord.Checked += (_, _) => OnModeClicked();
        _down.Checked += (_, _) => OnModeClicked();
        _up.Checked += (_, _) => OnModeClicked();

        var timing = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        timing.Children.Add(new TextBlock { Text = "Hold (ms)", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        timing.Children.Add(_hold);
        timing.Children.Add(new TextBlock { Text = "Gap between presses (ms)", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 6, 0) });
        timing.Children.Add(_gap);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(remove);
        buttons.Children.Add(clear);
        buttons.Children.Add(new Border { Width = 24 });
        buttons.Children.Add(_add);
        buttons.Children.Add(cancel);

        var panel = new StackPanel { Margin = new Thickness(16) };
        var intro = new TextBlock
        {
            Text = "Press the keys you want to send, in order. Global shortcuts are paused while this window is open, so any key can be recorded.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8),
        };
        intro.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        panel.Children.Add(intro);
        var captureBox = new Border
        {
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10),
            Child = _captured,
        };
        captureBox.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        panel.Children.Add(captureBox);
        panel.Children.Add(new TextBlock { Text = "How to press them", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 4) });
        panel.Children.Add(_sequence);
        panel.Children.Add(_chord);
        panel.Children.Add(_down);
        panel.Children.Add(_up);
        panel.Children.Add(timing);
        var hint = new TextBlock
        {
            Text = "Hold = how long each key stays down before it is released. Gap = pause after releasing, before the next key (sequence only). Held keys stay down across the rows that follow (e.g. Ctrl held while clicking) and are always released when the run ends or is stopped.",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 11,
            Margin = new Thickness(0, 4, 0, 0),
        };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        panel.Children.Add(hint);
        _error.SetResourceReference(TextBlock.ForegroundProperty, "SystemFillColorCriticalBrush");
        panel.Children.Add(_error);
        panel.Children.Add(buttons);
        Content = panel;

        PreviewKeyDown += OnPreviewKeyDown;
        Refresh();
    }

    /// <summary>Shows the dialog; returns null if the user cancelled.</summary>
    public static KeySequenceSpec? Prompt(Window? owner)
    {
        var window = new KeyCaptureWindow();
        if (owner is { IsVisible: true })
            window.Owner = owner;
        window.ShowDialog();
        return window._result;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Typing into the timing boxes must keep working normally.
        if (e.OriginalSource is TextBox)
            return;

        e.Handled = true;
        if (e.IsRepeat)
            return;

        Key key = e.Key switch
        {
            Key.System => e.SystemKey,
            Key.ImeProcessed => e.ImeProcessedKey,
            Key.DeadCharProcessed => e.DeadCharProcessedKey,
            _ => e.Key,
        };
        if (key == Key.None)
            return;

        _keys.Add(key);
        if (!_modeChosenByUser)
        {
            // "Ctrl, C" style input reads as a chord; anything else as a sequence.
            bool looksLikeChord = _keys.Count >= 2
                && _keys.Take(_keys.Count - 1).All(KeyNames.IsModifier)
                && !KeyNames.IsModifier(_keys[^1]);
            _updatingMode = true;
            (looksLikeChord ? _chord : _sequence).IsChecked = true;
            _updatingMode = false;
        }
        Refresh();
    }

    private void OnModeClicked()
    {
        if (!_updatingMode && IsLoaded)
            _modeChosenByUser = true;
        Refresh();
    }

    private void Refresh()
    {
        var mode = SelectedMode();
        _captured.Text = _keys.Count == 0
            ? "Waiting for keys…"
            : KeyNames.Summarize(_keys, mode).Replace(" → ", "  →  ");
        _gap.IsEnabled = mode == KeyMode.Sequence;
        _hold.IsEnabled = mode is KeyMode.Sequence or KeyMode.Chord;
        _add.IsEnabled = _keys.Count > 0;
        _error.Text = string.Empty;
    }

    private KeyMode SelectedMode()
        => _chord.IsChecked == true ? KeyMode.Chord
            : _down.IsChecked == true ? KeyMode.Down
            : _up.IsChecked == true ? KeyMode.Up
            : KeyMode.Sequence;

    private void Commit()
    {
        if (!int.TryParse(_hold.Text, out int hold) || hold < 0 || hold > KeyRow.MaxHoldMs)
        {
            _error.Text = $"Hold must be a whole number between 0 and {KeyRow.MaxHoldMs} ms.";
            return;
        }
        if (!int.TryParse(_gap.Text, out int gap) || gap < 0 || gap > KeyRow.MaxGapMs)
        {
            _error.Text = $"Gap must be a whole number between 0 and {KeyRow.MaxGapMs} ms.";
            return;
        }
        _result = new KeySequenceSpec(
            _keys.ToList(), SelectedMode(), hold, gap);
        DialogResult = true;
    }
}
