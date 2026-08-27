using System.Windows;
using Clicky.ViewModels;

namespace Clicky.Views;

public partial class MainWindow : Window
{
    private MainViewModel ViewModel => (MainViewModel)DataContext;

    public MainWindow()
    {
        InitializeComponent();
    }
}
