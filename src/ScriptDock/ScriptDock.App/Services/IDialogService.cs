using ScriptDock.App.ViewModels;

namespace ScriptDock.App.Services;

/// <summary>Abstrai janelas e diálogos para os ViewModels não dependerem de Views.</summary>
public interface IDialogService
{
    bool ShowScriptEditor(ScriptEditorViewModel viewModel);
    void ShowLogViewer(LogViewerViewModel viewModel);
    bool Confirm(string message, string title);
    void ShowError(string message, string title = "ScriptDock");
    string? PickFile(string? initialPath);
    string? PickFolder(string? initialPath);
}
