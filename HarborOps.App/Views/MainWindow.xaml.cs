using System.Windows;
using HarborOps.App.Helpers;
using HarborOps.App.ViewModels;

namespace HarborOps.App.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private bool _initializingPassword;

    public MainWindow(MainViewModel viewModel)
    {
        _viewModel = viewModel;
        InitializeComponent();
        DataContext = viewModel;
        WindowEffects.Register(this);

        _initializingPassword = true;
        SmtpPasswordBox.Password = viewModel.GetSmtpPassword();
        _initializingPassword = false;
    }

    private void SmtpPasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_initializingPassword) return;
        _viewModel.SetSmtpPassword(SmtpPasswordBox.Password);
    }
}
