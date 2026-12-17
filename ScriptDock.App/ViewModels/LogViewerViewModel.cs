using System.Collections.ObjectModel;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScriptDock.App.Services;
using ScriptDock.Core.Abstractions;
using ScriptDock.Core.Models;

namespace ScriptDock.App.ViewModels;

public sealed class ExecutionItemViewModel(ExecutionLog log)
{
    public ExecutionLog Log { get; } = log;
    public long Id => Log.Id;
    public ExecutionStatus Status => Log.Status;

    public string StartedText => Log.StartedAtUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss");

    public string StatusText => Log.Status switch
    {
        ExecutionStatus.Running => "Executando",
        ExecutionStatus.Success => "Sucesso",
        ExecutionStatus.Error => "Erro",
        ExecutionStatus.Timeout => "Timeout",
        ExecutionStatus.Cancelled => "Cancelado",
        _ => "—",
    };

    public string Details =>
        $"{(Log.Trigger == ExecutionTrigger.Manual ? "Manual" : "Agendado")} · " +
        $"{ScriptItemViewModel.FormatDuration(Log.DurationMs)} · exit {Log.ExitCode?.ToString() ?? "—"}";
}

/// <summary>
/// Histórico de execuções de um script e saída completa da execução selecionada.
/// Para a execução em andamento, mostra a saída ao vivo (acumulada e despejada a cada 250 ms
/// para não reconstruir o TextBox a cada linha).
/// </summary>
public sealed partial class LogViewerViewModel : ObservableObject, IDisposable
{
    private const int MaxLiveChars = 2_000_000;

    private readonly IScriptTaskRepository _repository;
    private readonly IScriptRunner _runner;
    private readonly IDialogService _dialogs;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _flushTimer;
    private readonly object _liveGate = new();
    private readonly StringBuilder _pendingOut = new();
    private readonly StringBuilder _pendingErr = new();
    private long _liveExecutionId;
    private int _loadVersion;

    public LogViewerViewModel(IScriptTaskRepository repository, IScriptRunner runner, IDialogService dialogs, ScriptTask task)
    {
        _repository = repository;
        _runner = runner;
        _dialogs = dialogs;
        Script = task;
        _dispatcher = Application.Current.Dispatcher;

        _flushTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => FlushLive(), _dispatcher);

        _runner.ExecutionStarted += OnExecutionStarted;
        _runner.ExecutionFinished += OnExecutionFinished;
        _runner.OutputReceived += OnOutputReceived;
    }

    public ScriptTask Script { get; }
    public string WindowTitle => $"Logs — {Script.Name}";

    public ObservableCollection<ExecutionItemViewModel> Executions { get; } = [];

    [ObservableProperty] private ExecutionItemViewModel? _selected;
    [ObservableProperty] private string _stdOut = string.Empty;
    [ObservableProperty] private string _stdErr = string.Empty;
    [ObservableProperty] private string? _header;
    [ObservableProperty] private string? _errorMessage;
    [ObservableProperty] private string? _commandLine;
    [ObservableProperty] private bool _isLive;
    [ObservableProperty] private int _selectedTab;

    partial void OnSelectedChanged(ExecutionItemViewModel? value) => _ = LoadSelectedAsync(value);

    [RelayCommand]
    public async Task LoadAsync()
    {
        var keep = Selected?.Id;
        var list = await _repository.GetExecutionSummariesAsync(Script.Id);
        Executions.Clear();
        foreach (var l in list) Executions.Add(new ExecutionItemViewModel(l));
        Selected = Executions.FirstOrDefault(e => e.Id == keep) ?? Executions.FirstOrDefault();
    }

    [RelayCommand]
    private void CopyOutput()
    {
        var text = SelectedTab == 1 ? StdErr : StdOut;
        if (!string.IsNullOrEmpty(text)) Clipboard.SetText(text);
    }

    [RelayCommand]
    private void CancelExecution()
    {
        if (_runner.IsRunning(Script.Id) &&
            _dialogs.Confirm("Cancelar a execução em andamento? A árvore de processos será encerrada.", "Cancelar execução"))
            _runner.Cancel(Script.Id);
    }

    private async Task LoadSelectedAsync(ExecutionItemViewModel? item)
    {
        var version = ++_loadVersion; // descarta respostas de seleções anteriores
        lock (_liveGate)
        {
            _pendingOut.Clear();
            _pendingErr.Clear();
            _liveExecutionId = 0;
        }
        _flushTimer.Stop();
        IsLive = false;

        if (item is null)
        {
            StdOut = StdErr = string.Empty;
            Header = ErrorMessage = CommandLine = null;
            return;
        }

        Header = $"{item.StartedText} · {item.StatusText} · {item.Details}";

        // Em andamento: pega o acumulado do runner e passa a receber os chunks.
        if (item.Status == ExecutionStatus.Running && _runner.GetLiveOutput(Script.Id) is { } live && live.ExecutionId == item.Id)
        {
            lock (_liveGate) _liveExecutionId = item.Id;
            StdOut = live.StdOut;
            StdErr = live.StdErr;
            ErrorMessage = null;
            CommandLine = null;
            IsLive = true;
            _flushTimer.Start();
            return;
        }

        var full = await _repository.GetExecutionAsync(item.Id);
        if (version != _loadVersion) return;
        StdOut = full?.StdOut ?? string.Empty;
        StdErr = full?.StdErr ?? string.Empty;
        ErrorMessage = full?.ErrorMessage;
        CommandLine = full?.CommandLine;
        if (full?.OutputTruncated == true)
            ErrorMessage = (ErrorMessage is null ? string.Empty : ErrorMessage + "\n") + "Saída truncada: o meio foi omitido por exceder o limite.";
        // Abre na aba de erros se só houver stderr.
        SelectedTab = StdOut.Length == 0 && StdErr.Length > 0 ? 1 : 0;
    }

    private void OnOutputReceived(object? sender, OutputChunk c)
    {
        if (c.ScriptTaskId != Script.Id) return;
        lock (_liveGate)
        {
            if (c.ExecutionId != _liveExecutionId) return;
            (c.IsError ? _pendingErr : _pendingOut).Append(c.Text);
        }
    }

    private void FlushLive()
    {
        string o, e;
        lock (_liveGate)
        {
            o = _pendingOut.ToString();
            e = _pendingErr.ToString();
            _pendingOut.Clear();
            _pendingErr.Clear();
        }
        if (o.Length > 0) StdOut = Trim(StdOut + o);
        if (e.Length > 0) StdErr = Trim(StdErr + e);
    }

    private static string Trim(string s) => s.Length <= MaxLiveChars ? s : s[^MaxLiveChars..];

    private void OnExecutionStarted(object? sender, ExecutionEvent e)
    {
        if (e.ScriptTaskId != Script.Id) return;
        _dispatcher.InvokeAsync(() =>
        {
            var item = new ExecutionItemViewModel(e.Log);
            Executions.Insert(0, item);
            Selected = item; // segue a execução nova
        });
    }

    private void OnExecutionFinished(object? sender, ExecutionEvent e)
    {
        if (e.ScriptTaskId != Script.Id) return;
        _dispatcher.InvokeAsync(async () =>
        {
            FlushLive();
            await LoadAsync(); // recarrega com status final e saída persistida
        });
    }

    public void Dispose()
    {
        _flushTimer.Stop();
        _runner.ExecutionStarted -= OnExecutionStarted;
        _runner.ExecutionFinished -= OnExecutionFinished;
        _runner.OutputReceived -= OnOutputReceived;
    }
}
