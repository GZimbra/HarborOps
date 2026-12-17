using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HarborOps.App.Services;
using HarborOps.Core.Execution;
using HarborOps.Core.Models;
using HarborOps.Infrastructure.Scheduling;

namespace HarborOps.App.ViewModels;

public sealed record Option<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>Cadastro/edição de script. Valida antes de fechar; não toca no banco (quem chama persiste).</summary>
public sealed partial class ScriptEditorViewModel : ObservableObject
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");
    private readonly IDialogService _dialogs;
    private readonly ScriptTask _original;

    public ScriptEditorViewModel(IDialogService dialogs, ScriptTask? existing)
    {
        _dialogs = dialogs;
        _original = existing ?? new ScriptTask();
        IsNew = existing is null;

        _name = _original.Name;
        _description = _original.Description ?? string.Empty;
        _filePath = _original.FilePath;
        _arguments = _original.Arguments ?? string.Empty;
        _interpreter = _original.Interpreter;
        _customInterpreterPath = _original.CustomInterpreterPath ?? string.Empty;
        _workingDirectory = _original.WorkingDirectory ?? string.Empty;
        _timeoutMinutes = _original.TimeoutSeconds > 0 ? (_original.TimeoutSeconds / 60.0).ToString("0.##", PtBr) : "0";
        _scheduleType = _original.ScheduleType;
        _isEnabled = _original.IsEnabled;
        _syncWithWindowsTaskScheduler = IsNew ? OperatingSystem.IsWindows() : _original.SyncWithWindowsTaskScheduler;
        _notifyByEmailOnError = IsNew ? true : _original.NotifyByEmailOnError;
        _emailRecipientsOverride = _original.EmailRecipientsOverride ?? string.Empty;

        var runAt = _original.RunAtUtc?.ToLocalTime() ?? DateTime.Now.AddHours(1);
        _runDate = runAt.Date;
        _runTime = runAt.ToString("HH:mm", PtBr);
        _timeOfDay = _original.TimeOfDay is { } tod ? $"{tod.Hours:00}:{tod.Minutes:00}" : "08:00";

        var days = _original.DaysOfWeek == WeekDays.None ? WeekDays.WorkDays : _original.DaysOfWeek;
        _sunday = days.HasFlag(WeekDays.Sunday);
        _monday = days.HasFlag(WeekDays.Monday);
        _tuesday = days.HasFlag(WeekDays.Tuesday);
        _wednesday = days.HasFlag(WeekDays.Wednesday);
        _thursday = days.HasFlag(WeekDays.Thursday);
        _friday = days.HasFlag(WeekDays.Friday);
        _saturday = days.HasFlag(WeekDays.Saturday);

        var interval = _original.IntervalMinutes ?? 60;
        _intervalInHours = interval >= 60 && interval % 60 == 0;
        _intervalValue = (_intervalInHours ? interval / 60 : interval).ToString(PtBr);
        _cronExpression = _original.CronExpression ?? "0 8 * * 1-5";

        UpdatePreview();
    }

    public bool IsNew { get; }
    public string WindowTitle => IsNew ? "Novo script" : $"Editar — {_original.Name}";

    public event Action<bool>? RequestClose;

    public IReadOnlyList<Option<InterpreterType>> Interpreters { get; } =
    [
        new(InterpreterType.Auto, "Automático (pela extensão)"),
        new(InterpreterType.Python, "Python (python)"),
        new(InterpreterType.PowerShell, "Windows PowerShell (powershell.exe)"),
        new(InterpreterType.Pwsh, "PowerShell 7 (pwsh.exe)"),
        new(InterpreterType.Cmd, "Prompt de comando (cmd.exe)"),
        new(InterpreterType.Direct, "Executável direto (.exe)"),
        new(InterpreterType.Custom, "Personalizado"),
    ];

    public IReadOnlyList<Option<ScheduleType>> ScheduleTypes { get; } =
    [
        new(ScheduleType.None, "Somente manual"),
        new(ScheduleType.Once, "Data e hora específicas"),
        new(ScheduleType.Daily, "Diário"),
        new(ScheduleType.Weekly, "Semanal"),
        new(ScheduleType.Interval, "A cada X minutos/horas"),
        new(ScheduleType.Cron, "Expressão cron"),
    ];

    // ---- Campos ----
    [ObservableProperty] private string _name;
    [ObservableProperty] private string _description;
    [ObservableProperty] private string _filePath;
    [ObservableProperty] private string _arguments;
    [ObservableProperty] private string _customInterpreterPath;
    [ObservableProperty] private string _workingDirectory;
    [ObservableProperty] private string _timeoutMinutes;
    [ObservableProperty] private bool _isEnabled;
    [ObservableProperty] private bool _syncWithWindowsTaskScheduler;
    [ObservableProperty] private bool _notifyByEmailOnError;
    [ObservableProperty] private string _emailRecipientsOverride;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InterpreterHint), nameof(IsCustomInterpreter))]
    private InterpreterType _interpreter;

    [ObservableProperty] private ScheduleType _scheduleType;
    [ObservableProperty] private DateTime? _runDate;
    [ObservableProperty] private string _runTime;
    [ObservableProperty] private string _timeOfDay;
    [ObservableProperty] private bool _sunday;
    [ObservableProperty] private bool _monday;
    [ObservableProperty] private bool _tuesday;
    [ObservableProperty] private bool _wednesday;
    [ObservableProperty] private bool _thursday;
    [ObservableProperty] private bool _friday;
    [ObservableProperty] private bool _saturday;
    [ObservableProperty] private string _intervalValue;
    [ObservableProperty] private bool _intervalInHours;
    [ObservableProperty] private string _cronExpression;

    [ObservableProperty] private string? _errorMessage;
    [ObservableProperty] private string _preview = string.Empty;

    public bool IsCustomInterpreter => Interpreter == InterpreterType.Custom;
    public bool CanSyncWithWindowsTaskScheduler => OperatingSystem.IsWindows();

    public string InterpreterHint
    {
        get
        {
            if (string.IsNullOrWhiteSpace(FilePath)) return string.Empty;
            var resolved = CommandBuilder.Resolve(new ScriptTask { FilePath = FilePath, Interpreter = Interpreter });
            return $"Será executado como: {Interpreters.First(i => i.Value == resolved).Label}. " +
                   "Caminho do interpretador opcional sobrescreve o padrão do PATH.";
        }
    }

    // Qualquer mudança relevante atualiza a prévia de próximas execuções.
    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        switch (e.PropertyName)
        {
            case nameof(ScheduleType):
                UpdatePreview();
                break;
            case nameof(RunDate) or nameof(RunTime) or nameof(TimeOfDay)
                or nameof(Sunday) or nameof(Monday) or nameof(Tuesday) or nameof(Wednesday)
                or nameof(Thursday) or nameof(Friday) or nameof(Saturday)
                or nameof(IntervalValue) or nameof(IntervalInHours) or nameof(CronExpression)
                or nameof(SyncWithWindowsTaskScheduler):
                UpdatePreview();
                break;
            case nameof(FilePath):
                OnPropertyChanged(nameof(InterpreterHint));
                break;
        }
    }

    [RelayCommand]
    private void BrowseFile()
    {
        var path = _dialogs.PickFile(FilePath);
        if (path is null) return;
        FilePath = path;
        if (string.IsNullOrWhiteSpace(Name)) Name = Path.GetFileNameWithoutExtension(path);
    }

    [RelayCommand]
    private void BrowseInterpreter()
    {
        var path = _dialogs.PickFile(CustomInterpreterPath);
        if (path is not null) CustomInterpreterPath = path;
    }

    [RelayCommand]
    private void BrowseWorkingDirectory()
    {
        var path = _dialogs.PickFolder(WorkingDirectory);
        if (path is not null) WorkingDirectory = path;
    }

    [RelayCommand]
    private void Save()
    {
        ErrorMessage = Validate();
        if (ErrorMessage is null) RequestClose?.Invoke(true);
    }

    /// <summary>Converte o formulário em modelo. Só chamar após <see cref="Validate"/> retornar nulo.</summary>
    public ScriptTask ToModel()
    {
        var t = new ScriptTask
        {
            Id = _original.Id,
            Name = Name.Trim(),
            Description = NullIfEmpty(Description),
            FilePath = FilePath.Trim(),
            Arguments = NullIfEmpty(Arguments),
            Interpreter = Interpreter,
            CustomInterpreterPath = NullIfEmpty(CustomInterpreterPath),
            WorkingDirectory = NullIfEmpty(WorkingDirectory),
            TimeoutSeconds = ParseTimeoutSeconds() ?? 0,
            ScheduleType = ScheduleType,
            IsEnabled = IsEnabled,
            SyncWithWindowsTaskScheduler = SyncWithWindowsTaskScheduler,
            ExternalWindowsTaskPath = _original.ExternalWindowsTaskPath,
            NotifyByEmailOnError = NotifyByEmailOnError,
            EmailRecipientsOverride = NullIfEmpty(EmailRecipientsOverride),
        };

        switch (ScheduleType)
        {
            case ScheduleType.Once:
                if (RunDate is { } d && TryParseTime(RunTime, out var rt))
                    t.RunAtUtc = DateTime.SpecifyKind(d.Date + rt, DateTimeKind.Local).ToUniversalTime();
                break;
            case ScheduleType.Daily:
            case ScheduleType.Weekly:
                if (TryParseTime(TimeOfDay, out var tod)) t.TimeOfDay = tod;
                if (ScheduleType == ScheduleType.Weekly) t.DaysOfWeek = CollectDays();
                break;
            case ScheduleType.Interval:
                if (int.TryParse(IntervalValue, NumberStyles.Integer, PtBr, out var v))
                    t.IntervalMinutes = IntervalInHours ? v * 60 : v;
                break;
            case ScheduleType.Cron:
                t.CronExpression = CronExpression.Trim();
                break;
        }
        return t;
    }

    private string? Validate()
    {
        if (string.IsNullOrWhiteSpace(Name)) return "Informe o nome.";
        if (string.IsNullOrWhiteSpace(FilePath)) return "Informe o arquivo do script.";
        if (Path.IsPathRooted(FilePath) && !File.Exists(FilePath)) return $"Arquivo não encontrado: {FilePath}";
        if (!string.IsNullOrWhiteSpace(WorkingDirectory) && !Directory.Exists(WorkingDirectory))
            return "Diretório de trabalho não existe.";
        if (Interpreter == InterpreterType.Custom && string.IsNullOrWhiteSpace(CustomInterpreterPath))
            return "Informe o executável do interpretador personalizado.";
        if (ParseTimeoutSeconds() is null) return "Tempo limite inválido (minutos, 0 = sem limite).";
        if (ScheduleType is ScheduleType.Once && !TryParseTime(RunTime, out _)) return "Hora inválida (use HH:mm).";
        if (ScheduleType is ScheduleType.Daily or ScheduleType.Weekly && !TryParseTime(TimeOfDay, out _))
            return "Horário inválido (use HH:mm).";
        if (ScheduleType is ScheduleType.Interval &&
            (!int.TryParse(IntervalValue, NumberStyles.Integer, PtBr, out var iv) || iv <= 0))
            return "Intervalo deve ser um número inteiro maior que zero.";
        if (NotifyByEmailOnError && !string.IsNullOrWhiteSpace(EmailRecipientsOverride))
        {
            var (_, invalidEmails) = HarborOps.Core.Notifications.FailureEmailBuilder.ParseRecipients(EmailRecipientsOverride);
            if (invalidEmails.Count > 0)
                return $"E-mail destinatário inválido: {string.Join(", ", invalidEmails)}.";
        }

        var model = ToModel();
        try
        {
            CommandBuilder.Build(model); // pega argumentos recusados (ex.: metacaracteres em .bat)
        }
        catch (ArgumentException ex)
        {
            return ex.Message;
        }
        var triggerError = TriggerFactory.Validate(model);
        if (triggerError is not null) return triggerError;
        if (model.SyncWithWindowsTaskScheduler)
            return WindowsTaskXmlBuilder.Validate(model);
        return null;
    }

    private void UpdatePreview()
    {
        if (ScheduleType == ScheduleType.None)
        {
            Preview = SyncWithWindowsTaskScheduler
                ? @"Execução sob demanda · salva na pasta \HarborOps do Agendador de Tarefas do Windows."
                : "Execução apenas manual.";
            return;
        }
        var model = ToModel();
        var error = TriggerFactory.Validate(model)
            ?? (model.SyncWithWindowsTaskScheduler ? WindowsTaskXmlBuilder.Validate(model) : null);
        if (error is not null)
        {
            Preview = error;
            return;
        }
        var next = TriggerFactory.PreviewNextRuns(model, 3);
        var suffix = model.SyncWithWindowsTaskScheduler ? "  (via Agendador do Windows)" : string.Empty;
        Preview = next.Count == 0
            ? "Nenhuma execução futura."
            : "Próximas: " + string.Join("  ·  ", next.Select(n => n.ToLocalTime().ToString("ddd dd/MM HH:mm", PtBr))) + suffix;
    }

    private WeekDays CollectDays()
    {
        var d = WeekDays.None;
        if (Sunday) d |= WeekDays.Sunday;
        if (Monday) d |= WeekDays.Monday;
        if (Tuesday) d |= WeekDays.Tuesday;
        if (Wednesday) d |= WeekDays.Wednesday;
        if (Thursday) d |= WeekDays.Thursday;
        if (Friday) d |= WeekDays.Friday;
        if (Saturday) d |= WeekDays.Saturday;
        return d;
    }

    private int? ParseTimeoutSeconds()
    {
        if (string.IsNullOrWhiteSpace(TimeoutMinutes)) return 0;
        var text = TimeoutMinutes.Replace('.', ',');
        return double.TryParse(text, NumberStyles.Float, PtBr, out var m) && m >= 0 && m <= 7 * 24 * 60
            ? (int)Math.Round(m * 60)
            : null;
    }

    private static bool TryParseTime(string? text, out TimeSpan value) =>
        TimeSpan.TryParseExact(text?.Trim(), [@"hh\:mm", @"h\:mm"], CultureInfo.InvariantCulture, out value)
        && value < TimeSpan.FromDays(1);

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
