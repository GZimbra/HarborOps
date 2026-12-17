using System.Windows;
using HarborOps.App.Helpers;
using HarborOps.App.ViewModels;

namespace HarborOps.App.Views;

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
