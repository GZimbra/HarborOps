using System.Windows;
using ScriptDock.App.Helpers;
using ScriptDock.App.ViewModels;

namespace ScriptDock.App.Views;

public partial class ScriptEditorWindow : Window
{
    public ScriptEditorWindow(ScriptEditorViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        WindowEffects.Register(this);
        // DialogResult só pode ser definido enquanto a janela está aberta como diálogo.
        viewModel.RequestClose += result =>
        {
            if (IsVisible) DialogResult = result;
        };
    }
}
