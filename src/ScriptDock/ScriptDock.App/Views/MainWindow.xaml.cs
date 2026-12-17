using System.Windows;
using ScriptDock.App.Helpers;
using ScriptDock.App.ViewModels;

namespace ScriptDock.App.Views;

public partial class MainWindow : Window
{
    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        WindowEffects.Register(this);
    }
}
