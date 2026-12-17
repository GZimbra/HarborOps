using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HarborOps.Core.Abstractions;
using HarborOps.Core.Models;
using HarborOps.Infrastructure.Scheduling;

namespace HarborOps.App.ViewModels;

public sealed partial class WindowsTaskCandidateViewModel : ObservableObject
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    public WindowsTaskCandidateViewModel(WindowsScheduledTaskInfo info, bool alreadyLinked)
    {
        Info = info;
        AlreadyLinked = alreadyLinked;
        _isSelected = false;

        var (status, errorDetail) = WindowsTaskXmlParser.InterpretTaskResult(info.LastTaskResult, info.LastRunAtUtc, info.State);
        Status = status;
        ErrorDetail = errorDetail;
    }

    public WindowsScheduledTaskInfo Info { get; }
    public bool AlreadyLinked { get; }
    public bool CanSelect => !AlreadyLinked;

    [ObservableProperty] private bool _isSelected;

    public string Name => Info.Name;
    public string Folder => Info.Folder;
    public string Path => Info.Path;
    public string Command => string.IsNullOrWhiteSpace(Info.Command) ? "(ação não-executável)" : Info.Command;
    public bool Enabled => Info.Enabled;

    public ExecutionStatus Status { get; }
    public string? ErrorDetail { get; }

    public DisplayStatus DisplayStatus => Status switch
    {
        ExecutionStatus.Running => DisplayStatus.Executando,
        _ when !Enabled => DisplayStatus.Pausado,
        ExecutionStatus.Error or ExecutionStatus.Timeout => DisplayStatus.Erro,
        ExecutionStatus.Success => DisplayStatus.Sucesso,
        _ => DisplayStatus.Aguardando,
    };

    public string ResultText => AlreadyLinked
        ? "Já sincronizada"
        : Status switch
        {
            ExecutionStatus.Error => $"Erro ({Info.LastTaskResult})",
            ExecutionStatus.Success => "Sucesso (0)",
            ExecutionStatus.Running => "Executando",
            ExecutionStatus.Cancelled => "Cancelada",
            _ when !Enabled => "Desativada",
            _ => "Aguardando",
        };

    public string LastRunText => Info.LastRunAtUtc is { } t
        ? t.ToLocalTime().ToString("dd/MM HH:mm", PtBr)
        : "—";

    public string NextRunText => Info.NextRunAtUtc is { } t
        ? t.ToLocalTime().ToString("dd/MM HH:mm", PtBr)
        : "—";
}

public sealed partial class ImportWindowsTasksViewModel : ObservableObject
{
    private readonly IWindowsTaskSchedulerService _windowsScheduler;
    private readonly HashSet<string> _alreadyLinkedPaths;

    public ImportWindowsTasksViewModel(
        IWindowsTaskSchedulerService windowsScheduler,
        IEnumerable<string> alreadyLinkedPaths)
    {
        _windowsScheduler = windowsScheduler;
        _alreadyLinkedPaths = new HashSet<string>(alreadyLinkedPaths, StringComparer.OrdinalIgnoreCase);

        TasksView = CollectionViewSource.GetDefaultView(Tasks);
        TasksView.Filter = FilterTask;
    }

    public event Action<bool>? RequestClose;

    public ObservableCollection<WindowsTaskCandidateViewModel> Tasks { get; } = [];
    public ICollectionView TasksView { get; }

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusMessage = "Carregando tarefas do Agendador do Windows...";
    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private bool _includeMicrosoftTasks;

    partial void OnSearchTextChanged(string value) => TasksView.Refresh();
    partial void OnIncludeMicrosoftTasksChanged(bool value) => _ = LoadAsync();

    public IReadOnlyList<WindowsScheduledTaskInfo> SelectedTasks =>
        Tasks.Where(t => t.IsSelected && t.CanSelect).Select(t => t.Info).ToList();

    [RelayCommand]
    public async Task LoadAsync()
    {
        IsBusy = true;
        StatusMessage = "Consultando o Agendador de Tarefas do Windows...";
        try
        {
            var found = await _windowsScheduler.ListExistingTasksAsync(IncludeMicrosoftTasks);
            Tasks.Clear();
            foreach (var info in found)
            {
                var linked = _alreadyLinkedPaths.Contains(info.Path);
                Tasks.Add(new WindowsTaskCandidateViewModel(info, linked));
            }
            var errorCount = Tasks.Count(t => t.Status == ExecutionStatus.Error);
            StatusMessage = $"{Tasks.Count} tarefa(s) encontrada(s) · {errorCount} com erro";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Erro ao consultar o Windows: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void SelectAllVisible()
    {
        foreach (var item in TasksView.Cast<WindowsTaskCandidateViewModel>())
        {
            if (item.CanSelect) item.IsSelected = true;
        }
    }

    [RelayCommand]
    private void SelectFailed()
    {
        foreach (var item in TasksView.Cast<WindowsTaskCandidateViewModel>())
        {
            if (item.CanSelect) item.IsSelected = item.Status == ExecutionStatus.Error;
        }
    }

    [RelayCommand]
    private void Confirm()
    {
        if (SelectedTasks.Count == 0)
        {
            StatusMessage = "Selecione ao menos uma tarefa para sincronizar.";
            return;
        }
        RequestClose?.Invoke(true);
    }

    private bool FilterTask(object o)
    {
        if (string.IsNullOrWhiteSpace(SearchText) || o is not WindowsTaskCandidateViewModel t) return true;
        return t.Name.Contains(SearchText, StringComparison.OrdinalIgnoreCase)
               || t.Folder.Contains(SearchText, StringComparison.OrdinalIgnoreCase)
               || t.Command.Contains(SearchText, StringComparison.OrdinalIgnoreCase);
    }
}
