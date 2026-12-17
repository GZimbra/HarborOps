using System.Windows;
using HarborOps.App.Helpers;
using HarborOps.App.ViewModels;

namespace HarborOps.App.Views;

public partial class ImportWindowsTasksWindow : Window
{
    public ImportWindowsTasksWindow(ImportWindowsTasksViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        WindowEffects.Register(this);

        viewModel.RequestClose += result =>
        {
            DialogResult = result;
            Close();
        };
        Loaded += async (_, _) => await viewModel.LoadAsync();
    }
}
