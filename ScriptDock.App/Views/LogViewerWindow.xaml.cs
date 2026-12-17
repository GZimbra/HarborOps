using System.Windows;
using System.Windows.Controls;
using ScriptDock.App.Helpers;
using ScriptDock.App.ViewModels;

namespace ScriptDock.App.Views;

public partial class LogViewerWindow : Window
{
    private readonly LogViewerViewModel _viewModel;

    public LogViewerWindow(LogViewerViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        WindowEffects.Register(this);
        Loaded += async (_, _) => await viewModel.LoadAsync();
        Closed += (_, _) => viewModel.Dispose(); // desassina eventos do runner
    }

    /// <summary>Auto-scroll para o fim durante execução ao vivo (comportamento de terminal).</summary>
    private void ConsoleBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_viewModel.IsLive && sender is TextBox box) box.ScrollToEnd();
    }
}
