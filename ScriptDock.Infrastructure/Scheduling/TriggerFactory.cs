using Quartz;
using ScriptDock.Core.Models;
using ScriptDock.Core.Scheduling;

namespace ScriptDock.Infrastructure.Scheduling;

/// <summary>Traduz a configuração de agendamento de um <see cref="ScriptTask"/> em um gatilho Quartz.</summary>
public static class TriggerFactory
{
    public static TriggerKey KeyFor(int taskId) => new($"script-{taskId}", "scripts");

    /// <summary>
    /// Valida a configuração. Retorna nulo se válida (ou manual), senão a mensagem de erro em PT-BR.
    /// Usado pelo editor antes de salvar.
    /// </summary>
    public static string? Validate(ScriptTask task, DateTimeOffset? now = null, TimeZoneInfo? tz = null)
    {
        if (task.ScheduleType == ScheduleType.None) return null;
        TryCreate(task, now ?? DateTimeOffset.UtcNow, tz ?? TimeZoneInfo.Local, out _, out var error);
        return error;
    }

    /// <summary>Próximos <paramref name="count"/> disparos (UTC), para pré-visualização no editor.</summary>
    public static IReadOnlyList<DateTimeOffset> PreviewNextRuns(ScriptTask task, int count, DateTimeOffset? now = null, TimeZoneInfo? tz = null)
    {
        var start = now ?? DateTimeOffset.UtcNow;
        if (!TryCreate(task, start, tz ?? TimeZoneInfo.Local, out var trigger, out _) || trigger is null)
            return [];

        var operable = (Quartz.Spi.IOperableTrigger)trigger;
        var result = new List<DateTimeOffset>(count);
        var next = operable.ComputeFirstFireTimeUtc(null);
        while (next is { } n && result.Count < count)
        {
            result.Add(n);
            next = operable.GetFireTimeAfter(n);
        }
        return result;
    }

    /// <summary>
    /// Cria o gatilho. <paramref name="trigger"/> nulo sem erro = nada a agendar (manual).
    /// Horários Daily/Weekly/Cron são interpretados no fuso <paramref name="tz"/> (local da máquina).
    /// </summary>
    public static bool TryCreate(ScriptTask task, DateTimeOffset now, TimeZoneInfo tz, out ITrigger? trigger, out string? error)
    {
        trigger = null;
        error = null;
        var builder = TriggerBuilder.Create().WithIdentity(KeyFor(task.Id));

        switch (task.ScheduleType)
        {
            case ScheduleType.None:
                return true;

            case ScheduleType.Once:
                if (task.RunAtUtc is not { } at) { error = "Informe data e hora da execução."; return false; }
                var atUtc = new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc));
                if (atUtc <= now) { error = "Data/hora da execução única já passou."; return false; }
                trigger = builder.StartAt(atUtc)
                    .WithSimpleSchedule(s => s.WithRepeatCount(0).WithMisfireHandlingInstructionFireNow())
                    .Build();
                return true;

            case ScheduleType.Daily:
                if (task.TimeOfDay is not { } daily) { error = "Informe o horário."; return false; }
                trigger = builder.StartAt(now)
                    .WithSchedule(CronScheduleBuilder.DailyAtHourAndMinute(daily.Hours, daily.Minutes)
                        .InTimeZone(tz).WithMisfireHandlingInstructionDoNothing())
                    .Build();
                return true;

            case ScheduleType.Weekly:
                if (task.TimeOfDay is not { } weekly) { error = "Informe o horário."; return false; }
                var days = ScheduleDescriber.ToDayOfWeek(task.DaysOfWeek).ToArray();
                if (days.Length == 0) { error = "Selecione ao menos um dia da semana."; return false; }
                trigger = builder.StartAt(now)
                    .WithSchedule(CronScheduleBuilder.AtHourAndMinuteOnGivenDaysOfWeek(weekly.Hours, weekly.Minutes, days)
                        .InTimeZone(tz).WithMisfireHandlingInstructionDoNothing())
                    .Build();
                return true;

            case ScheduleType.Interval:
                if (task.IntervalMinutes is not > 0) { error = "Intervalo deve ser maior que zero."; return false; }
                var minutes = task.IntervalMinutes.Value;
                // Primeiro disparo após um intervalo: abrir o app não deve executar tudo de imediato.
                trigger = builder.StartAt(now.AddMinutes(minutes))
                    .WithSimpleSchedule(s => s.WithIntervalInMinutes(minutes).RepeatForever()
                        .WithMisfireHandlingInstructionNextWithRemainingCount())
                    .Build();
                return true;

            case ScheduleType.Cron:
                string quartzExpr;
                try
                {
                    quartzExpr = CronConverter.ToQuartz(task.CronExpression ?? string.Empty);
                }
                catch (FormatException ex) { error = ex.Message; return false; }

                if (!CronExpression.IsValidExpression(quartzExpr))
                {
                    error = $"Expressão cron inválida: '{task.CronExpression}' (Quartz: '{quartzExpr}').";
                    return false;
                }
                var cron = new CronExpression(quartzExpr) { TimeZone = tz };
                if (cron.GetNextValidTimeAfter(now) is null)
                {
                    error = "Expressão cron nunca dispara no futuro.";
                    return false;
                }
                trigger = builder.StartAt(now)
                    .WithSchedule(CronScheduleBuilder.CronSchedule(cron).WithMisfireHandlingInstructionDoNothing())
                    .Build();
                return true;

            default:
                error = "Tipo de agendamento desconhecido.";
                return false;
        }
    }
}
