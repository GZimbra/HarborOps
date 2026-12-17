using System.Globalization;
using ScriptDock.Core.Models;

namespace ScriptDock.Core.Scheduling;

/// <summary>Texto curto em PT-BR descrevendo o agendamento, para a grade.</summary>
public static class ScheduleDescriber
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    private static readonly (WeekDays Flag, string Label)[] Days =
    [
        (WeekDays.Sunday, "Dom"), (WeekDays.Monday, "Seg"), (WeekDays.Tuesday, "Ter"),
        (WeekDays.Wednesday, "Qua"), (WeekDays.Thursday, "Qui"), (WeekDays.Friday, "Sex"),
        (WeekDays.Saturday, "Sáb"),
    ];

    public static string Describe(ScriptTask t) => t.ScheduleType switch
    {
        ScheduleType.None => "Manual",
        ScheduleType.Once => t.RunAtUtc is { } at
            ? $"Uma vez em {at.ToLocalTime().ToString("dd/MM/yyyy HH:mm", PtBr)}"
            : "Uma vez (sem data)",
        ScheduleType.Daily => $"Diário às {FormatTime(t.TimeOfDay)}",
        ScheduleType.Weekly => $"{DescribeDays(t.DaysOfWeek)} às {FormatTime(t.TimeOfDay)}",
        ScheduleType.Interval => DescribeInterval(t.IntervalMinutes),
        ScheduleType.Cron => $"Cron: {t.CronExpression}",
        _ => "?",
    };

    public static string DescribeDays(WeekDays days)
    {
        if (days == WeekDays.All) return "Todos os dias";
        if (days == WeekDays.WorkDays) return "Seg a Sex";
        var labels = Days.Where(d => days.HasFlag(d.Flag)).Select(d => d.Label).ToList();
        return labels.Count == 0 ? "Nenhum dia" : string.Join(", ", labels);
    }

    private static string FormatTime(TimeSpan? t) => t is { } v ? $"{v.Hours:00}:{v.Minutes:00}" : "--:--";

    private static string DescribeInterval(int? minutes)
    {
        if (minutes is not > 0) return "Intervalo inválido";
        var m = minutes.Value;
        if (m % 1440 == 0) return $"A cada {m / 1440} dia(s)";
        if (m % 60 == 0) return $"A cada {m / 60} h";
        return $"A cada {m} min";
    }

    public static IEnumerable<DayOfWeek> ToDayOfWeek(WeekDays days)
    {
        for (var i = 0; i < 7; i++)
            if (((int)days & (1 << i)) != 0) yield return (DayOfWeek)i; // Sunday=0 em ambos
    }
}
