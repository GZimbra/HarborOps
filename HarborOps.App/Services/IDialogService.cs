using HarborOps.App.ViewModels;

namespace HarborOps.App.Services;

/// <summary>Abstrai janelas e diálogos para os ViewModels não dependerem de Views.</summary>
public interface IDialogService
{
    bool ShowScriptEditor(ScriptEditorViewModel viewModel);
    bool ShowImportWindowsTasks(ImportWindowsTasksViewModel viewModel);
    void ShowLogViewer(LogViewerViewModel viewModel);
    bool Confirm(string message, string title);
    void ShowError(string message, string title = "HarborOps");
    string? PickFile(string? initialPath);
    string? PickFolder(string? initialPath);
}
