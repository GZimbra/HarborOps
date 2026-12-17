using System.IO;
using System.Windows;
using Microsoft.Win32;
using HarborOps.App.Services;
using HarborOps.App.ViewModels;

namespace HarborOps.App.Views;

public sealed class DialogService : IDialogService
{
    private static Window? Owner =>
        Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w.IsVisible)
        ?? (Application.Current.MainWindow is { IsVisible: true } m ? m : null);

    public bool ShowScriptEditor(ScriptEditorViewModel viewModel)
    {
        var w = new ScriptEditorWindow(viewModel) { Owner = Owner };
        if (w.Owner is null) w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        return w.ShowDialog() == true;
    }

    public bool ShowImportWindowsTasks(ImportWindowsTasksViewModel viewModel)
    {
        var w = new ImportWindowsTasksWindow(viewModel) { Owner = Owner };
        if (w.Owner is null) w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        return w.ShowDialog() == true;
    }

    public void ShowLogViewer(LogViewerViewModel viewModel)
    {
        // Não modal: dá para acompanhar vários scripts ao mesmo tempo.
        var w = new LogViewerWindow(viewModel) { Owner = Owner };
        if (w.Owner is null) w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        w.Show();
    }

    public bool Confirm(string message, string title) =>
        Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    public void ShowError(string message, string title = "HarborOps") =>
        Show(message, title, MessageBoxButton.OK, MessageBoxImage.Error);

    public string? PickFile(string? initialPath)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Selecionar arquivo",
            Filter = "Scripts e executáveis|*.py;*.pyw;*.ps1;*.bat;*.cmd;*.exe;*.com|Todos os arquivos|*.*",
            CheckFileExists = true,
        };
        var dir = SafeDirectory(initialPath);
        if (dir is not null) dlg.InitialDirectory = dir;
        return dlg.ShowDialog(Owner) == true ? dlg.FileName : null;
    }

    public string? PickFolder(string? initialPath)
    {
        // OpenFolderDialog é nativo do WPF a partir do .NET 8.
        var dlg = new OpenFolderDialog { Title = "Selecionar diretório de trabalho" };
        if (!string.IsNullOrWhiteSpace(initialPath) && Directory.Exists(initialPath)) dlg.InitialDirectory = initialPath;
        return dlg.ShowDialog(Owner) == true ? dlg.FolderName : null;
    }

    private static MessageBoxResult Show(string message, string title, MessageBoxButton buttons, MessageBoxImage image) =>
        Owner is { } o ? MessageBox.Show(o, message, title, buttons, image) : MessageBox.Show(message, title, buttons, image);

    private static string? SafeDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            var dir = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
            return dir is not null && Directory.Exists(dir) ? dir : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
