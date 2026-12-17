using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using ScriptDock.Core.Execution;
using ScriptDock.Core.Models;
using ScriptDock.Core.Scheduling;

namespace ScriptDock.App.ViewModels;

/// <summary>Linha da grade principal. Recebe snapshots do banco via <see cref="Update"/>.</summary>
public sealed partial class ScriptItemViewModel : ObservableObject
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    public ScriptItemViewModel(ScriptTask model, bool isRunning)
    {
        Model = model;
        _isRunning = isRunning;
        Refresh();
    }

    public ScriptTask Model { get; private set; }
    public int Id => Model.Id;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Status), nameof(StatusText))]
    private bool _isRunning;

    public string Name => Model.Name;
    public string? Description => Model.Description;
    public string FilePath => Model.FilePath;
    public bool IsEnabled => Model.IsEnabled;
    public bool HasSchedule => Model.ScheduleType != ScheduleType.None;

    public string InterpreterText => CommandBuilder.Resolve(Model) switch
    {
        InterpreterType.Python => "Python",
        InterpreterType.PowerShell => "PowerShell",
        InterpreterType.Pwsh => "pwsh",
        InterpreterType.Cmd => "cmd",
        InterpreterType.Custom => "Personalizado",
        _ => "Executável",
    };

    public string ScheduleText => ScheduleDescriber.Describe(Model);

    public DisplayStatus Status => Model.GetDisplayStatus(IsRunning);

    public string StatusText => Status.ToString();

    public string LastRunText => Model.LastRunAtUtc is { } t
        ? $"{FormatDate(t)}  ·  {FormatDuration(Model.LastDurationMs)}"
        : "—";

    public string NextRunText => !Model.IsEnabled && HasSchedule
        ? "Pausado"
        : Model.NextRunAtUtc is { } t ? FormatDate(t) : "—";

    public string PauseGlyph => Model.IsEnabled ? "\uE769" : "\uE768"; // Pause / Play
    public string PauseTooltip => Model.IsEnabled ? "Pausar agendamento" : "Ativar agendamento";

    public string RunGlyph => IsRunning ? "\uE71A" : "\uE768"; // Stop / Play
    public string RunTooltip => IsRunning ? "Cancelar execução" : "Executar agora";

    partial void OnIsRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(RunGlyph));
        OnPropertyChanged(nameof(RunTooltip));
    }

    public void Update(ScriptTask model)
    {
        Model = model;
        Refresh();
    }

    private void Refresh() => OnPropertyChanged(string.Empty); // todas as propriedades

    private static string FormatDate(DateTime utc)
    {
        var local = utc.ToLocalTime();
        var today = DateTime.Today;
        if (local.Date == today) return $"Hoje {local:HH:mm}";
        if (local.Date == today.AddDays(1)) return $"Amanhã {local:HH:mm}";
        if (local.Date == today.AddDays(-1)) return $"Ontem {local:HH:mm}";
        return local.ToString("dd/MM HH:mm", PtBr);
    }

    internal static string FormatDuration(long? ms) => ms switch
    {
        null => "—",
        < 1000 => $"{ms} ms",
        < 60_000 => $"{ms / 1000.0:0.0} s",
        < 3_600_000 => $"{ms / 60_000} min {ms % 60_000 / 1000} s",
        _ => $"{ms / 3_600_000} h {ms % 3_600_000 / 60_000} min",
    };
}
