using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using ScriptDock.App.Services;
using ScriptDock.Core.Abstractions;
using ScriptDock.Core.Models;

namespace ScriptDock.App.ViewModels;

/// <summary>
/// Tela principal: cards de resumo, grade de scripts e ações.
/// Eventos do runner/agendador chegam em threads do pool e são remetidos ao Dispatcher.
/// </summary>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly IScriptTaskRepository _repository;
    private readonly IScriptRunner _runner;
    private readonly ISchedulerService _scheduler;
    private readonly IDialogService _dialogs;
    private readonly AppSettings _settings;
    private readonly ILogger<MainViewModel> _logger;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _clock;

    public MainViewModel(
        IScriptTaskRepository repository,
        IScriptRunner runner,
        ISchedulerService scheduler,
        IDialogService dialogs,
        AppSettings settings,
        ILogger<MainViewModel> logger)
    {
        _repository = repository;
        _runner = runner;
        _scheduler = scheduler;
        _dialogs = dialogs;
        _settings = settings;
        _logger = logger;
        _dispatcher = Application.Current.Dispatcher;

        ScriptsView = CollectionViewSource.GetDefaultView(Scripts);
        ScriptsView.Filter = FilterScript;

        _runner.ExecutionStarted += (_, e) => OnUi(() => SetRunning(e.ScriptTaskId, true));
        _runner.ExecutionFinished += (_, e) => OnUi(() => _ = OnExecutionFinishedAsync(e));
        _scheduler.NextRunChanged += (_, id) => OnUi(() => _ = ReloadItemAsync(id));

        // Recalcula textos relativos ("Hoje 14:00" -> "Ontem 14:00") a cada minuto.
        _clock = new DispatcherTimer(TimeSpan.FromMinutes(1), DispatcherPriority.Background,
            (_, _) => { foreach (var s in Scripts) s.Update(s.Model); }, _dispatcher);
    }

    /// <summary>Notificação para a bandeja: (título, mensagem, éErro).</summary>
    public event Action<string, string, bool>? Notify;

    public ObservableCollection<ScriptItemViewModel> Scripts { get; } = [];
    public ICollectionView ScriptsView { get; }

    [ObservableProperty] private ScriptItemViewModel? _selected;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusMessage = "Pronto";

    [ObservableProperty]
    private string _searchText = string.Empty;
    partial void OnSearchTextChanged(string value) => ScriptsView.Refresh();

    // ---- Cards ----
    public int TotalCount => Scripts.Count;
    public int ActiveCount => Scripts.Count(s => s.IsEnabled && s.HasSchedule);
    public int RunningCount => Scripts.Count(s => s.IsRunning);
    public int ErrorCount => Scripts.Count(s => s.Status == DisplayStatus.Erro);

    public bool MinimizeToTray
    {
        get => _settings.MinimizeToTray;
        set
        {
            if (_settings.MinimizeToTray == value) return;
            _settings.MinimizeToTray = value;
            _settings.Save();
            OnPropertyChanged();
        }
    }

    public bool StartMinimized
    {
        get => _settings.StartMinimized;
        set
        {
            if (_settings.StartMinimized == value) return;
            _settings.StartMinimized = value;
            _settings.Save();
            OnPropertyChanged();
        }
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            var tasks = await _repository.GetAllAsync();
            var running = _runner.RunningTaskIds.ToHashSet();
            Scripts.Clear();
            foreach (var t in tasks) Scripts.Add(new ScriptItemViewModel(t, running.Contains(t.Id)));
            RefreshSummary();
            StatusMessage = $"{Scripts.Count} script(s) carregado(s) · {DateTime.Now:HH:mm:ss}";
            _clock.Start();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Falha ao carregar scripts.");
            _dialogs.ShowError($"Falha ao carregar scripts: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task NewScriptAsync()
    {
        var vm = new ScriptEditorViewModel(_dialogs, null);
        if (!_dialogs.ShowScriptEditor(vm)) return;

        await GuardAsync(async () =>
        {
            var created = await _repository.AddAsync(vm.ToModel());
            await _scheduler.RescheduleAsync(created.Id);
            var fresh = await _repository.GetAsync(created.Id) ?? created;
            var item = new ScriptItemViewModel(fresh, false);
            Scripts.Add(item);
            Selected = item;
            RefreshSummary();
            StatusMessage = $"Script '{fresh.Name}' criado.";
        });
    }

    [RelayCommand]
    private async Task EditAsync(ScriptItemViewModel? item)
    {
        if (item is null) return;
        var current = await _repository.GetAsync(item.Id);
        if (current is null) { await LoadAsync(); return; }

        var vm = new ScriptEditorViewModel(_dialogs, current);
        if (!_dialogs.ShowScriptEditor(vm)) return;

        await GuardAsync(async () =>
        {
            await _repository.UpdateAsync(vm.ToModel());
            await _scheduler.RescheduleAsync(item.Id); // dispara ReloadItem via NextRunChanged
            StatusMessage = $"Script '{vm.Name}' atualizado.";
        });
    }

    [RelayCommand]
    private async Task DeleteAsync(ScriptItemViewModel? item)
    {
        if (item is null) return;
        if (!_dialogs.Confirm($"Excluir '{item.Name}' e todo o histórico de execuções?\nEsta ação não pode ser desfeita.", "Excluir script"))
            return;

        await GuardAsync(async () =>
        {
            _runner.Cancel(item.Id);
            await _scheduler.UnscheduleAsync(item.Id);
            await _repository.DeleteAsync(item.Id);
            Scripts.Remove(item);
            RefreshSummary();
            StatusMessage = $"Script '{item.Name}' excluído.";
        });
    }

    /// <summary>Executa agora; se já estiver rodando, cancela.</summary>
    [RelayCommand]
    private void RunOrCancel(ScriptItemViewModel? item)
    {
        if (item is null) return;

        if (_runner.IsRunning(item.Id))
        {
            if (_dialogs.Confirm($"Cancelar a execução de '{item.Name}'? A árvore de processos será encerrada.", "Cancelar execução"))
                _runner.Cancel(item.Id);
            return;
        }

        StatusMessage = $"Executando '{item.Name}'...";
        // Roda fora da UI; o resultado chega por ExecutionFinished.
        _ = Task.Run(async () =>
        {
            try
            {
                await _runner.RunAsync(item.Id, ExecutionTrigger.Manual);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Falha na execução manual do script {Id}.", item.Id);
                OnUi(() => _dialogs.ShowError($"Falha ao executar '{item.Name}': {ex.Message}"));
            }
        });
    }

    [RelayCommand]
    private async Task TogglePauseAsync(ScriptItemViewModel? item)
    {
        if (item is null) return;
        var enable = !item.IsEnabled;
        await GuardAsync(async () =>
        {
            await _repository.SetEnabledAsync(item.Id, enable);
            await _scheduler.RescheduleAsync(item.Id);
            StatusMessage = enable ? $"'{item.Name}' ativado." : $"'{item.Name}' pausado.";
        });
    }

    [RelayCommand]
    private void ViewLog(ScriptItemViewModel? item)
    {
        if (item is null) return;
        _dialogs.ShowLogViewer(new LogViewerViewModel(_repository, _runner, _dialogs, item.Model));
    }

    // ---- Internos ----

    private async Task OnExecutionFinishedAsync(ExecutionEvent e)
    {
        await ReloadItemAsync(e.ScriptTaskId);
        var item = Scripts.FirstOrDefault(s => s.Id == e.ScriptTaskId);
        var name = item?.Name ?? $"#{e.ScriptTaskId}";
        var duration = ScriptItemViewModel.FormatDuration(e.Log.DurationMs);

        StatusMessage = e.Log.Status switch
        {
            ExecutionStatus.Success => $"'{name}' concluído em {duration}.",
            ExecutionStatus.Timeout => $"'{name}' excedeu o tempo limite.",
            ExecutionStatus.Cancelled => $"'{name}' cancelado.",
            _ => $"'{name}' falhou (código {e.Log.ExitCode?.ToString() ?? "—"}).",
        };

        if (e.Log.Status is ExecutionStatus.Error or ExecutionStatus.Timeout && _settings.NotifyOnError)
            Notify?.Invoke("ScriptDock — falha", StatusMessage, true);
    }

    private async Task ReloadItemAsync(int id)
    {
        try
        {
            var model = await _repository.GetAsync(id);
            var item = Scripts.FirstOrDefault(s => s.Id == id);
            if (model is null)
            {
                if (item is not null) Scripts.Remove(item);
            }
            else if (item is null)
            {
                Scripts.Add(new ScriptItemViewModel(model, _runner.IsRunning(id)));
            }
            else
            {
                item.Update(model);
                item.IsRunning = _runner.IsRunning(id);
            }
            RefreshSummary();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Falha ao recarregar script {Id}.", id);
        }
    }

    private void SetRunning(int id, bool running)
    {
        var item = Scripts.FirstOrDefault(s => s.Id == id);
        if (item is null) return;
        item.IsRunning = running;
        RefreshSummary();
    }

    private void RefreshSummary()
    {
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(ActiveCount));
        OnPropertyChanged(nameof(RunningCount));
        OnPropertyChanged(nameof(ErrorCount));
    }

    private bool FilterScript(object o)
    {
        if (string.IsNullOrWhiteSpace(SearchText) || o is not ScriptItemViewModel s) return true;
        return s.Name.Contains(SearchText, StringComparison.OrdinalIgnoreCase)
               || s.FilePath.Contains(SearchText, StringComparison.OrdinalIgnoreCase)
               || (s.Description?.Contains(SearchText, StringComparison.OrdinalIgnoreCase) ?? false);
    }

    private async Task GuardAsync(Func<Task> action)
    {
        IsBusy = true;
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Operação falhou.");
            _dialogs.ShowError(ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void OnUi(Action action)
    {
        if (_dispatcher.CheckAccess()) action();
        else _dispatcher.InvokeAsync(action);
    }
}
