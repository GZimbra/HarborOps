using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using HarborOps.App.Services;
using HarborOps.Core.Abstractions;
using HarborOps.Core.Models;
using HarborOps.Infrastructure;
using HarborOps.Infrastructure.Scheduling;

namespace HarborOps.App.ViewModels;

public enum NavigationSection
{
    Overview,
    Scripts,
    Settings,
}

public enum ScriptFilterMode
{
    All,
    Active,
    Errors,
    Windows,
}

/// <summary>
/// Tela principal: cards de resumo, grade de scripts e ações.
/// Eventos do runner/agendador chegam em threads do pool e são remetidos ao Dispatcher.
/// </summary>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly IScriptTaskRepository _repository;
    private readonly IScriptRunner _runner;
    private readonly ISchedulerService _scheduler;
    private readonly IWindowsTaskSchedulerService _windowsScheduler;
    private readonly IDialogService _dialogs;
    private readonly AppSettings _settings;
    private readonly EmailNotificationService _emailService;
    private readonly ILogger<MainViewModel> _logger;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _clock;

    public MainViewModel(
        IScriptTaskRepository repository,
        IScriptRunner runner,
        ISchedulerService scheduler,
        IWindowsTaskSchedulerService windowsScheduler,
        IDialogService dialogs,
        AppSettings settings,
        EmailNotificationService emailService,
        ILogger<MainViewModel> logger)
    {
        _repository = repository;
        _runner = runner;
        _scheduler = scheduler;
        _windowsScheduler = windowsScheduler;
        _dialogs = dialogs;
        _settings = settings;
        _emailService = emailService;
        _logger = logger;
        _dispatcher = Application.Current.Dispatcher;

        ScriptsView = CollectionViewSource.GetDefaultView(Scripts);
        ScriptsView.Filter = FilterScript;

        _runner.ExecutionStarted += (_, e) => OnUi(() => SetRunning(e.ScriptTaskId, true));
        _runner.ExecutionFinished += (_, e) => OnUi(() => _ = OnExecutionFinishedAsync(e));
        _scheduler.NextRunChanged += (_, id) => OnUi(() => _ = ReloadItemAsync(id));

        // Recalcula textos relativos ("Hoje 14:00" -> "Ontem 14:00") e sincroniza resultados
        // de execuções disparadas pelo Agendador de Tarefas do Windows em outro processo.
        _clock = new DispatcherTimer(TimeSpan.FromSeconds(30), DispatcherPriority.Background,
            (_, _) => _ = RefreshFromClockAsync(), _dispatcher);
    }

    /// <summary>Notificação para a bandeja: (título, mensagem, éErro, scriptTaskIdOpcional).</summary>
    public event Action<string, string, bool, int?>? Notify;

    public ObservableCollection<ScriptItemViewModel> Scripts { get; } = [];
    public ICollectionView ScriptsView { get; }
    public ObservableCollection<ScriptItemViewModel> UpcomingRuns { get; } = [];
    public ObservableCollection<ScriptItemViewModel> RecentRuns { get; } = [];

    // ---- Navegação ----
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOverviewSection), nameof(IsScriptsSection), nameof(IsSettingsSection))]
    private NavigationSection _currentSection = NavigationSection.Overview;

    public bool IsOverviewSection
    {
        get => CurrentSection == NavigationSection.Overview;
        set { if (value) CurrentSection = NavigationSection.Overview; }
    }

    public bool IsScriptsSection
    {
        get => CurrentSection == NavigationSection.Scripts;
        set { if (value) CurrentSection = NavigationSection.Scripts; }
    }

    public bool IsSettingsSection
    {
        get => CurrentSection == NavigationSection.Settings;
        set { if (value) CurrentSection = NavigationSection.Settings; }
    }

    // ---- Filtro da grade de scripts ----
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFilterAll), nameof(IsFilterActive), nameof(IsFilterErrors), nameof(IsFilterWindows))]
    private ScriptFilterMode _filterMode = ScriptFilterMode.All;

    partial void OnFilterModeChanged(ScriptFilterMode value)
    {
        ShowOnlyErrors = value == ScriptFilterMode.Errors;
        ScriptsView.Refresh();
    }

    public bool IsFilterAll
    {
        get => FilterMode == ScriptFilterMode.All;
        set { if (value) FilterMode = ScriptFilterMode.All; }
    }

    public bool IsFilterActive
    {
        get => FilterMode == ScriptFilterMode.Active;
        set { if (value) FilterMode = ScriptFilterMode.Active; }
    }

    public bool IsFilterErrors
    {
        get => FilterMode == ScriptFilterMode.Errors;
        set { if (value) FilterMode = ScriptFilterMode.Errors; }
    }

    public bool IsFilterWindows
    {
        get => FilterMode == ScriptFilterMode.Windows;
        set { if (value) FilterMode = ScriptFilterMode.Windows; }
    }

    [ObservableProperty] private ScriptItemViewModel? _selected;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusMessage = "Pronto";

    [ObservableProperty] private bool _hasErrorAlert;
    [ObservableProperty] private string _errorAlertTitle = string.Empty;
    [ObservableProperty] private string _errorAlertDetail = string.Empty;
    private int? _lastFailedScriptId;

    [ObservableProperty] private bool _showOnlyErrors;
    partial void OnSearchTextChanged(string value) => ScriptsView.Refresh();

    [ObservableProperty]
    private string _searchText = string.Empty;

    // ---- Cards & Indicadores do Dashboard ----
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    public string CurrentDateTimeText => DateTime.Now.ToString("dddd, dd/MM · HH:mm", PtBr);
    public int TotalCount => Scripts.Count;
    public int ActiveCount => Scripts.Count(s => s.IsEnabled && s.HasSchedule);
    public int RunningCount => Scripts.Count(s => s.IsRunning);
    public int ErrorCount => Scripts.Count(s => s.Status == DisplayStatus.Erro);
    public int PausedCount => Scripts.Count(s => !s.IsEnabled && s.HasSchedule);
    public int WindowsSyncedCount => Scripts.Count(s => s.IsWindowsTaskSynced);
    public bool HasErrors => ErrorCount > 0;
    public bool HasUpcomingRuns => UpcomingRuns.Count > 0;
    public bool HasRecentRuns => RecentRuns.Count > 0;

    public double SuccessRatePercent
    {
        get
        {
            var finished = Scripts.Count(s => s.Model.LastStatus is ExecutionStatus.Success or ExecutionStatus.Error or ExecutionStatus.Timeout);
            if (finished == 0) return 0;
            var ok = Scripts.Count(s => s.Model.LastStatus == ExecutionStatus.Success);
            return Math.Round(ok * 100.0 / finished, 0);
        }
    }

    public string SuccessRateText
    {
        get
        {
            var finished = Scripts.Count(s => s.Model.LastStatus is ExecutionStatus.Success or ExecutionStatus.Error or ExecutionStatus.Timeout);
            return finished == 0 ? "—" : $"{SuccessRatePercent:0}%";
        }
    }

    public string SuccessRateDetail
    {
        get
        {
            var ok = Scripts.Count(s => s.Model.LastStatus == ExecutionStatus.Success);
            var finished = Scripts.Count(s => s.Model.LastStatus is ExecutionStatus.Success or ExecutionStatus.Error or ExecutionStatus.Timeout);
            return finished == 0 ? "Nenhuma execução finalizada" : $"{ok} de {finished} com sucesso";
        }
    }

    public string AverageDurationText
    {
        get
        {
            var durations = Scripts.Where(s => s.Model.LastDurationMs is > 0).Select(s => s.Model.LastDurationMs!.Value).ToList();
            return durations.Count == 0 ? "—" : ScriptItemViewModel.FormatDuration((long)durations.Average());
        }
    }

    public string LongestDurationDetail
    {
        get
        {
            var max = Scripts.Where(s => s.Model.LastDurationMs is > 0)
                .OrderByDescending(s => s.Model.LastDurationMs)
                .FirstOrDefault();
            return max is null
                ? "Sem medições de duração ainda"
                : $"Mais longo: {max.Name} ({ScriptItemViewModel.FormatDuration(max.Model.LastDurationMs)})";
        }
    }

    public string NextScheduledName => UpcomingRuns.FirstOrDefault()?.Name ?? "Nenhum agendamento";

    public string NextScheduledDetail => UpcomingRuns.FirstOrDefault() is { } next
        ? $"{next.NextRunText} · {next.NextRunCountdownText}"
        : "Cadastre ou sincronize tarefas agendadas";

    public string LastExecutedName => RecentRuns.FirstOrDefault()?.Name ?? "Nenhuma execução";

    public string LastExecutedDetail => RecentRuns.FirstOrDefault() is { } last
        ? $"{last.LastRunTimeOnlyText} · {last.StatusText}"
        : "Aguardando primeira execução";

    // ---- Caminhos (tela de Configurações) ----
    public string DatabasePath => AppPaths.DatabasePath;
    public string SettingsPath => AppPaths.SettingsPath;
    public string ErrorLogPath => AppPaths.ErrorLogPath;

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

    public bool NotifyOnError
    {
        get => _settings.NotifyOnError;
        set
        {
            if (_settings.NotifyOnError == value) return;
            _settings.NotifyOnError = value;
            _settings.Save();
            OnPropertyChanged();
        }
    }

    // ---- Configurações de alerta por e-mail ----

    public IReadOnlyList<Option<EmailDeliveryMethod>> EmailDeliveryMethods { get; } =
    [
        new(EmailDeliveryMethod.Outlook, "Outlook Desktop (usa sua conta conectada, sem senha)"),
        new(EmailDeliveryMethod.Smtp, "Servidor SMTP (Office 365, Gmail ou relay corporativo)"),
    ];

    public bool EmailNotifyOnError
    {
        get => _settings.EmailNotifyOnError;
        set
        {
            if (_settings.EmailNotifyOnError == value) return;
            _settings.EmailNotifyOnError = value;
            _settings.Save();
            OnPropertyChanged();
        }
    }

    public EmailDeliveryMethod EmailDeliveryMethod
    {
        get => _settings.EmailDeliveryMethod;
        set
        {
            if (_settings.EmailDeliveryMethod == value) return;
            _settings.EmailDeliveryMethod = value;
            _settings.Save();
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsSmtpDelivery));
            OnPropertyChanged(nameof(IsOutlookDelivery));
        }
    }

    public bool IsSmtpDelivery => _settings.EmailDeliveryMethod == EmailDeliveryMethod.Smtp;
    public bool IsOutlookDelivery => _settings.EmailDeliveryMethod == EmailDeliveryMethod.Outlook;

    public string EmailRecipients
    {
        get => _settings.EmailRecipients;
        set
        {
            if (_settings.EmailRecipients == value) return;
            _settings.EmailRecipients = value;
            _settings.Save();
            OnPropertyChanged();
        }
    }

    public string SmtpHost
    {
        get => _settings.SmtpHost;
        set
        {
            if (_settings.SmtpHost == value) return;
            _settings.SmtpHost = value;
            _settings.Save();
            OnPropertyChanged();
        }
    }

    public string SmtpPortText
    {
        get => _settings.SmtpPort.ToString(CultureInfo.InvariantCulture);
        set
        {
            if (int.TryParse(value?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var port)
                && port is > 0 and <= 65535
                && _settings.SmtpPort != port)
            {
                _settings.SmtpPort = port;
                _settings.Save();
                OnPropertyChanged();
            }
        }
    }

    public bool SmtpUseSsl
    {
        get => _settings.SmtpUseSsl;
        set
        {
            if (_settings.SmtpUseSsl == value) return;
            _settings.SmtpUseSsl = value;
            _settings.Save();
            OnPropertyChanged();
        }
    }

    public string SmtpUsername
    {
        get => _settings.SmtpUsername;
        set
        {
            if (_settings.SmtpUsername == value) return;
            _settings.SmtpUsername = value;
            _settings.Save();
            OnPropertyChanged();
        }
    }

    public string EmailFrom
    {
        get => _settings.EmailFrom;
        set
        {
            if (_settings.EmailFrom == value) return;
            _settings.EmailFrom = value;
            _settings.Save();
            OnPropertyChanged();
        }
    }

    public string GetSmtpPassword() => _settings.GetSmtpPassword();

    public void SetSmtpPassword(string password)
    {
        _settings.SetSmtpPassword(password);
        _settings.Save();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanTestEmail))]
    private bool _isSendingTestEmail;
    public bool CanTestEmail => !IsSendingTestEmail;
    [ObservableProperty] private string _emailTestStatus = string.Empty;
    [ObservableProperty] private bool _emailTestFailed;

    [RelayCommand]
    public async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            await SyncExternalWindowsTasksAsync(notifyNewErrors: false);

            var tasks = await _repository.GetAllAsync();
            var running = _runner.RunningTaskIds.ToHashSet();
            Scripts.Clear();
            foreach (var t in tasks)
            {
                var isRunning = running.Contains(t.Id) || t.LastStatus == ExecutionStatus.Running;
                Scripts.Add(new ScriptItemViewModel(t, isRunning));
            }
            RefreshSummary();
            var latestError = Scripts
                .Where(s => s.Status == DisplayStatus.Erro)
                .OrderByDescending(s => s.Model.LastRunAtUtc)
                .FirstOrDefault();
            if (latestError is not null)
            {
                var logs = await _repository.GetExecutionSummariesAsync(latestError.Id, take: 1);
                var fullLog = logs.Count > 0 ? await _repository.GetExecutionAsync(logs[0].Id) : null;
                var detail = fullLog is not null ? WindowsNotificationHelper.ExtractDetail(fullLog) : string.Empty;
                var title = latestError.Model.LastStatus == ExecutionStatus.Timeout
                    ? $"Último erro: '{latestError.Name}' excedeu o tempo limite."
                    : $"Último erro: '{latestError.Name}' falhou (código {latestError.Model.LastExitCode?.ToString() ?? "—"}).";
                ShowErrorAlert(latestError.Id, title, detail);
            }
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
            var item = UpsertScriptItem(fresh, _runner.IsRunning(fresh.Id));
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
            RemoveScriptItems(item.Id);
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

    public void OpenLogById(int scriptTaskId)
    {
        var item = Scripts.FirstOrDefault(s => s.Id == scriptTaskId);
        if (item is not null) ViewLog(item);
    }

    [RelayCommand]
    private void ViewLastFailedLog()
    {
        if (_lastFailedScriptId is { } id) OpenLogById(id);
    }

    [RelayCommand]
    private void DismissErrorAlert() => HasErrorAlert = false;

    [RelayCommand]
    private void ToggleErrorFilter()
    {
        FilterMode = FilterMode == ScriptFilterMode.Errors ? ScriptFilterMode.All : ScriptFilterMode.Errors;
        CurrentSection = NavigationSection.Scripts;
        StatusMessage = FilterMode == ScriptFilterMode.Errors
            ? "Filtrando apenas scripts com erro."
            : "Exibindo todos os scripts.";
    }

    [RelayCommand]
    private void NavigateToScripts() => CurrentSection = NavigationSection.Scripts;

    [RelayCommand]
    private void OpenDataFolder()
    {
        try
        {
            AppPaths.EnsureCreated();
            Process.Start(new ProcessStartInfo("explorer.exe", AppPaths.DataDirectory) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _dialogs.ShowError($"Não foi possível abrir a pasta de dados: {ex.Message}");
        }
    }

    [RelayCommand]
    private void TestNotification()
    {
        Notify?.Invoke(
            "HarborOps — teste de notificação",
            "As notificações de erro estão ativas. Quando um script falhar, você será avisado aqui.",
            false,
            null);
        StatusMessage = "Notificação de teste enviada para a bandeja do Windows.";
    }

    [RelayCommand]
    private async Task TestEmailAsync()
    {
        if (IsSendingTestEmail) return;
        IsSendingTestEmail = true;
        EmailTestFailed = false;
        EmailTestStatus = "Enviando e-mail de teste...";
        StatusMessage = "Enviando e-mail de teste...";
        try
        {
            var result = await _emailService.SendTestEmailAsync(_settings);
            EmailTestFailed = !result.Sent;
            EmailTestStatus = result.Sent
                ? $"Sucesso: {result.Message}"
                : $"Falha: {result.Message}";
            StatusMessage = result.Sent
                ? result.Message
                : $"Falha ao enviar e-mail de teste: {result.Message}";
        }
        finally
        {
            IsSendingTestEmail = false;
        }
    }

    [RelayCommand]
    private void OpenWindowsTaskScheduler()
    {
        try
        {
            Process.Start(new ProcessStartInfo("taskschd.msc") { UseShellExecute = true });
            StatusMessage = @"Agendador de Tarefas do Windows aberto (verifique a pasta \HarborOps).";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Falha ao abrir o Agendador de Tarefas do Windows.");
            _dialogs.ShowError($"Não foi possível abrir o Agendador de Tarefas do Windows: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task ImportWindowsTasksAsync()
    {
        var linkedPaths = Scripts
            .Select(s => s.Model.ExternalWindowsTaskPath)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Cast<string>();

        var vm = new ImportWindowsTasksViewModel(_windowsScheduler, linkedPaths);
        if (!_dialogs.ShowImportWindowsTasks(vm)) return;

        var selected = vm.SelectedTasks;
        if (selected.Count == 0) return;

        await GuardAsync(async () =>
        {
            var imported = 0;
            var importedFailed = new List<(ScriptTask Task, string ErrorDetail)>();

            foreach (var info in selected)
            {
                var model = WindowsTaskXmlParser.ToScriptTask(info);
                var created = await _repository.AddAsync(model);
                imported++;

                var (status, errorDetail) = WindowsTaskXmlParser.InterpretTaskResult(
                    info.LastTaskResult, info.LastRunAtUtc, info.State);

                if (info.LastRunAtUtc is { } lastRun && status is ExecutionStatus.Success or ExecutionStatus.Error or ExecutionStatus.Cancelled)
                {
                    var initialLog = new ExecutionLog
                    {
                        Trigger = ExecutionTrigger.Scheduled,
                        StartedAtUtc = lastRun,
                        FinishedAtUtc = lastRun,
                        DurationMs = 0,
                        Status = status,
                        ExitCode = info.LastTaskResult,
                        CommandLine = string.IsNullOrWhiteSpace(info.Arguments) ? info.Command : $"{info.Command} {info.Arguments}",
                        ErrorMessage = errorDetail,
                        StdOut = status == ExecutionStatus.Success
                            ? $"Última execução sincronizada do Agendador de Tarefas do Windows ({info.Path}) concluída com sucesso (código 0)."
                            : string.Empty,
                        StdErr = errorDetail ?? string.Empty,
                    };
                    await _repository.SyncExternalRunStateAsync(
                        created.Id, info.Enabled, status, lastRun, info.LastTaskResult, info.NextRunAtUtc, initialLog);

                    if (status == ExecutionStatus.Error)
                        importedFailed.Add((created, errorDetail ?? $"Código de saída {info.LastTaskResult}."));
                }
            }

            await LoadAsync();
            StatusMessage = $"{imported} tarefa(s) do Agendador do Windows sincronizada(s).";

            if (importedFailed.Count > 0)
            {
                var first = importedFailed[0];
                var title = importedFailed.Count == 1
                    ? $"'{first.Task.Name}' está com erro no Windows (código {first.Task.LastExitCode?.ToString() ?? "—"})."
                    : $"{importedFailed.Count} tarefas sincronizadas estão com erro no Windows (ex.: '{first.Task.Name}').";
                ShowErrorAlert(first.Task.Id, title, first.ErrorDetail);
                if (NotifyOnError)
                    Notify?.Invoke("HarborOps — erro detectado no Windows", $"{title}\n{first.ErrorDetail}", true, first.Task.Id);
            }
        });
    }

    private async Task SyncExternalWindowsTasksAsync(bool notifyNewErrors)
    {
        if (!_windowsScheduler.IsSupported) return;

        var tasks = await _repository.GetAllAsync();
        foreach (var task in tasks)
        {
            if (string.IsNullOrWhiteSpace(task.ExternalWindowsTaskPath)) continue;

            try
            {
                var info = await _windowsScheduler.GetExistingTaskAsync(task.ExternalWindowsTaskPath);
                if (info is null) continue;

                var (status, errorDetail) = WindowsTaskXmlParser.InterpretTaskResult(
                    info.LastTaskResult, info.LastRunAtUtc, info.State);

                var isNewRun = info.LastRunAtUtc is { } runAt
                    && (task.LastRunAtUtc is null || Math.Abs((runAt - task.LastRunAtUtc.Value).TotalSeconds) >= 2);

                ExecutionLog? newLog = null;
                if (isNewRun && status is ExecutionStatus.Success or ExecutionStatus.Error or ExecutionStatus.Cancelled)
                {
                    newLog = new ExecutionLog
                    {
                        Trigger = ExecutionTrigger.Scheduled,
                        StartedAtUtc = info.LastRunAtUtc!.Value,
                        FinishedAtUtc = info.LastRunAtUtc!.Value,
                        DurationMs = 0,
                        Status = status,
                        ExitCode = info.LastTaskResult,
                        CommandLine = string.IsNullOrWhiteSpace(info.Arguments) ? info.Command : $"{info.Command} {info.Arguments}",
                        ErrorMessage = errorDetail,
                        StdOut = status == ExecutionStatus.Success
                            ? $"Execução detectada via Agendador de Tarefas do Windows ({info.Path}) concluída com sucesso (código 0)."
                            : string.Empty,
                        StdErr = errorDetail ?? string.Empty,
                    };
                }

                var exitCode = info.LastRunAtUtc is not null && status is ExecutionStatus.Success or ExecutionStatus.Error
                    ? info.LastTaskResult
                    : task.LastExitCode;

                await _repository.SyncExternalRunStateAsync(
                    task.Id, info.Enabled, status, info.LastRunAtUtc, exitCode, info.NextRunAtUtc, newLog);

                if (notifyNewErrors && isNewRun && status == ExecutionStatus.Error)
                {
                    var title = $"'{task.Name}' falhou no Agendador do Windows (código {info.LastTaskResult}).";
                    var detail = errorDetail ?? string.Empty;
                    if (newLog is not null)
                        SendFailureEmailInBackground(task, newLog);
                    OnUi(() =>
                    {
                        ShowErrorAlert(task.Id, title, detail);
                        if (NotifyOnError)
                        {
                            var msg = string.IsNullOrWhiteSpace(detail) ? title : $"{title}\n{detail}";
                            Notify?.Invoke("HarborOps — falha no Agendador do Windows", msg, true, task.Id);
                        }
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Falha ao sincronizar tarefa externa '{Path}'.", task.ExternalWindowsTaskPath);
            }
        }
    }

    private async Task RefreshFromClockAsync()
    {
        if (Scripts.Any(s => s.IsWindowsTaskSynced || s.IsExternalWindowsTask))
        {
            try
            {
                await SyncExternalWindowsTasksAsync(notifyNewErrors: true);

                var latest = await _repository.GetAllAsync();
                var byId = latest.ToDictionary(x => x.Id);
                var newlyFailed = new List<ScriptTask>();

                foreach (var s in Scripts)
                {
                    if (byId.TryGetValue(s.Id, out var updated))
                    {
                        var prevRun = s.Model.LastRunAtUtc;
                        s.Update(updated);
                        s.IsRunning = _runner.IsRunning(s.Id) || updated.LastStatus == ExecutionStatus.Running;
                        if (string.IsNullOrWhiteSpace(updated.ExternalWindowsTaskPath)
                            && updated.LastStatus is ExecutionStatus.Error or ExecutionStatus.Timeout
                            && updated.LastRunAtUtc != prevRun)
                        {
                            newlyFailed.Add(updated);
                        }
                    }
                    else
                    {
                        s.Update(s.Model);
                    }
                }
                RefreshSummary();

                foreach (var failed in newlyFailed)
                {
                    var logs = await _repository.GetExecutionSummariesAsync(failed.Id, take: 1);
                    var fullLog = logs.Count > 0 ? await _repository.GetExecutionAsync(logs[0].Id) : null;
                    var detail = fullLog is not null ? WindowsNotificationHelper.ExtractDetail(fullLog) : string.Empty;
                    var title = failed.LastStatus == ExecutionStatus.Timeout
                        ? $"'{failed.Name}' excedeu o tempo limite."
                        : $"'{failed.Name}' falhou (código {failed.LastExitCode?.ToString() ?? "—"}).";

                    ShowErrorAlert(failed.Id, title, detail);
                    if (NotifyOnError)
                    {
                        var msg = string.IsNullOrWhiteSpace(detail) ? title : $"{title}\n{detail}";
                        Notify?.Invoke("HarborOps — falha na execução", msg, true, failed.Id);
                    }
                }
                return;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Falha ao atualizar status sincronizado do banco.");
            }
        }

        foreach (var s in Scripts) s.Update(s.Model);
        OnPropertyChanged(nameof(CurrentDateTimeText));
        OnPropertyChanged(nameof(NextScheduledDetail));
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

        if (e.Log.Status is ExecutionStatus.Error or ExecutionStatus.Timeout)
        {
            var detail = WindowsNotificationHelper.ExtractDetail(e.Log);
            ShowErrorAlert(e.ScriptTaskId, StatusMessage, detail);
            if (NotifyOnError)
            {
                var notificationBody = WindowsNotificationHelper.BuildErrorSummary(name, e.Log);
                Notify?.Invoke("HarborOps — falha na execução", notificationBody, true, e.ScriptTaskId);
            }
            if (item is not null)
                SendFailureEmailInBackground(item.Model, e.Log);
        }
        else if (e.Log.Status == ExecutionStatus.Success && _lastFailedScriptId == e.ScriptTaskId)
        {
            HasErrorAlert = false;
        }
    }

    private void SendFailureEmailInBackground(ScriptTask task, ExecutionLog log)
    {
        if (!_settings.EmailNotifyOnError || !task.NotifyByEmailOnError) return;
        _ = Task.Run(async () =>
        {
            try
            {
                var result = await _emailService.SendFailureAlertAsync(task, log, _settings);
                if (result.Sent)
                    OnUi(() => StatusMessage = $"Alerta por e-mail enviado ({task.Name}).");
                else
                    _logger.LogWarning("E-mail de falha não enviado para '{Name}': {Reason}", task.Name, result.Message);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Erro inesperado ao enviar e-mail de falha para '{Name}'.", task.Name);
            }
        });
    }

    private void ShowErrorAlert(int scriptTaskId, string title, string detail)
    {
        _lastFailedScriptId = scriptTaskId;
        ErrorAlertTitle = title;
        ErrorAlertDetail = string.IsNullOrWhiteSpace(detail)
            ? "Clique em \"Ver log\" para inspecionar a saída completa (stdout/stderr)."
            : detail;
        HasErrorAlert = true;
    }

    private async Task ReloadItemAsync(int id)
    {
        try
        {
            var model = await _repository.GetAsync(id);
            if (model is null)
            {
                RemoveScriptItems(id);
            }
            else
            {
                var isRunning = _runner.IsRunning(id) || model.LastStatus == ExecutionStatus.Running;
                UpsertScriptItem(model, isRunning);
            }
            RefreshSummary();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Falha ao recarregar script {Id}.", id);
        }
    }

    private ScriptItemViewModel UpsertScriptItem(ScriptTask model, bool isRunning)
    {
        var existing = Scripts.FirstOrDefault(s => s.Id == model.Id);
        if (existing is not null)
        {
            existing.Update(model);
            existing.IsRunning = isRunning;
            return existing;
        }

        var item = new ScriptItemViewModel(model, isRunning);
        Scripts.Add(item);
        return item;
    }

    private void RemoveScriptItems(int id)
    {
        for (var i = Scripts.Count - 1; i >= 0; i--)
        {
            if (Scripts[i].Id == id) Scripts.RemoveAt(i);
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
        UpcomingRuns.Clear();
        foreach (var item in Scripts
            .Where(s => s.IsEnabled && s.Model.NextRunAtUtc is not null)
            .OrderBy(s => s.Model.NextRunAtUtc)
            .Take(6))
        {
            UpcomingRuns.Add(item);
        }

        RecentRuns.Clear();
        foreach (var item in Scripts
            .Where(s => s.Model.LastRunAtUtc is not null)
            .OrderByDescending(s => s.Model.LastRunAtUtc)
            .Take(6))
        {
            RecentRuns.Add(item);
        }

        OnPropertyChanged(nameof(CurrentDateTimeText));
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(ActiveCount));
        OnPropertyChanged(nameof(RunningCount));
        OnPropertyChanged(nameof(ErrorCount));
        OnPropertyChanged(nameof(PausedCount));
        OnPropertyChanged(nameof(WindowsSyncedCount));
        OnPropertyChanged(nameof(HasErrors));
        OnPropertyChanged(nameof(HasUpcomingRuns));
        OnPropertyChanged(nameof(HasRecentRuns));
        OnPropertyChanged(nameof(SuccessRatePercent));
        OnPropertyChanged(nameof(SuccessRateText));
        OnPropertyChanged(nameof(SuccessRateDetail));
        OnPropertyChanged(nameof(AverageDurationText));
        OnPropertyChanged(nameof(LongestDurationDetail));
        OnPropertyChanged(nameof(NextScheduledName));
        OnPropertyChanged(nameof(NextScheduledDetail));
        OnPropertyChanged(nameof(LastExecutedName));
        OnPropertyChanged(nameof(LastExecutedDetail));
    }

    private bool FilterScript(object o)
    {
        if (o is not ScriptItemViewModel s) return true;
        var matchesMode = FilterMode switch
        {
            ScriptFilterMode.Active => s.IsEnabled && s.HasSchedule,
            ScriptFilterMode.Errors => s.Status == DisplayStatus.Erro,
            ScriptFilterMode.Windows => s.IsWindowsTaskSynced,
            _ => true,
        };
        if (!matchesMode) return false;
        if (string.IsNullOrWhiteSpace(SearchText)) return true;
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
