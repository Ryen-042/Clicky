using System.Windows;

namespace Clicky.Views;

public partial class PromptWindow : Window
{
    public PromptWindow(string title, string label, string initialName)
    {
        InitializeComponent();
        Title = title;
        PromptLabel.Text = label;
        NameBox.Text = initialName;
        NameBox.SelectAll();
        Loaded += (_, _) => NameBox.Focus();
    }

    public string ProfileName => NameBox.Text.Trim();

    private void OnOk(object sender, RoutedEventArgs e) => DialogResult = true;

    public static string? Show(string title, string label, string initialName = "")
    {
        var window = new PromptWindow(title, label, initialName);
        bool? ok = window.ShowDialog();
        return ok == true ? window.ProfileName : null;
    }
}
