using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using HarborOps.Core.Models;

namespace HarborOps.Infrastructure.Scheduling;

/// <summary>
/// Interpreta XML 1.2 do Agendador de Tarefas do Windows e códigos de retorno (LastTaskResult)
/// para importar e monitorar tarefas já existentes no Windows dentro do HarborOps.
/// </summary>
public static class WindowsTaskXmlParser
{
    public static (string Command, string? Arguments, string? WorkingDirectory, string? Description) ExtractExecInfo(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml))
            return (string.Empty, null, null, null);

        try
        {
            var doc = XDocument.Parse(xml);
            var ns = doc.Root?.Name.Namespace ?? XNamespace.None;
            var exec = doc.Descendants(ns + "Exec").FirstOrDefault();
            var command = Unquote(exec?.Element(ns + "Command")?.Value);
            var arguments = NullIfEmpty(exec?.Element(ns + "Arguments")?.Value);
            var workingDir = NullIfEmpty(Unquote(exec?.Element(ns + "WorkingDirectory")?.Value));
            var description = NullIfEmpty(doc.Descendants(ns + "RegistrationInfo").FirstOrDefault()?.Element(ns + "Description")?.Value);
            return (command, arguments, workingDir, description);
        }
        catch
        {
            return (string.Empty, null, null, null);
        }
    }

    public static ScriptTask ToScriptTask(WindowsScheduledTaskInfo info)
    {
        var (status, _) = InterpretTaskResult(info.LastTaskResult, info.LastRunAtUtc, info.State);
        var filePath = !string.IsNullOrWhiteSpace(info.Command) ? info.Command : info.Path;

        var task = new ScriptTask
        {
            Name = info.Name,
            Description = info.Description ?? $"Tarefa vinculada do Agendador do Windows ({info.Path})",
            FilePath = filePath,
            Arguments = info.Arguments,
            Interpreter = InterpreterType.Auto,
            WorkingDirectory = info.WorkingDirectory,
            TimeoutSeconds = 3600,
            IsEnabled = info.Enabled,
            SyncWithWindowsTaskScheduler = true,
            ExternalWindowsTaskPath = info.Path,
            LastStatus = status,
            LastRunAtUtc = info.LastRunAtUtc,
            LastExitCode = info.LastRunAtUtc is not null && status is ExecutionStatus.Success or ExecutionStatus.Error
                ? info.LastTaskResult
                : null,
            NextRunAtUtc = info.NextRunAtUtc,
        };

        PopulateScheduleFromXml(task, info.Xml);
        return task;
    }

    public static (ExecutionStatus Status, string? ErrorMessage) InterpretTaskResult(int result, DateTime? lastRunAtUtc, int state)
    {
        if (state == 4 || result == 0x00041301)
            return (ExecutionStatus.Running, null);

        // Nunca executou ou apenas pronta/desabilitada
        if (lastRunAtUtc is null || result is 0x00041300 or 0x00041302 or 0x00041303)
            return (ExecutionStatus.None, null);

        if (result is 0 or 0x00041304)
            return (ExecutionStatus.Success, null);

        if (result == 0x00041306)
            return (ExecutionStatus.Cancelled, "Tarefa encerrada manualmente no Agendador de Tarefas do Windows (0x41306).");

        var reason = DescribeErrorCode(result);
        return (ExecutionStatus.Error, reason);
    }

    public static string DescribeErrorCode(int code) => unchecked((uint)code) switch
    {
        1 => "Código de saída 1 — o script ou programa retornou erro durante a execução.",
        2 => "Código de saída 2 — arquivo ou comando não encontrado.",
        5 => "Código de saída 5 — acesso negado.",
        0x80070002 => "Erro 0x80070002 — o sistema não encontrou o arquivo especificado.",
        0x80070005 => "Erro 0x80070005 — acesso negado.",
        0x8007010B => "Erro 0x8007010B — diretório de trabalho inválido.",
        0x8004131F => "Erro 0x8004131F — uma instância desta tarefa já estava em execução.",
        0xC000013A => "Erro 0xC000013A — processo interrompido (Ctrl+C / fechamento).",
        _ when code > 0 && code < 0x10000 => $"Código de saída {code} — falha reportada pelo script/programa.",
        _ => $"Erro do Agendador do Windows: 0x{unchecked((uint)code):X8} ({code}).",
    };

    private static void PopulateScheduleFromXml(ScriptTask task, string xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return;

        try
        {
            var doc = XDocument.Parse(xml);
            var ns = doc.Root?.Name.Namespace ?? XNamespace.None;
            var triggers = doc.Descendants(ns + "Triggers").FirstOrDefault();
            if (triggers is null) return;

            var calendar = triggers.Element(ns + "CalendarTrigger");
            if (calendar is not null)
            {
                var start = ParseBoundary(calendar.Element(ns + "StartBoundary")?.Value);
                if (calendar.Element(ns + "ScheduleByDay") is not null)
                {
                    task.ScheduleType = ScheduleType.Daily;
                    task.TimeOfDay = start?.TimeOfDay ?? new TimeSpan(8, 0, 0);
                    return;
                }

                var byWeek = calendar.Element(ns + "ScheduleByWeek");
                if (byWeek is not null)
                {
                    task.ScheduleType = ScheduleType.Weekly;
                    task.TimeOfDay = start?.TimeOfDay ?? new TimeSpan(8, 0, 0);
                    task.DaysOfWeek = ParseWeekDays(byWeek.Element(ns + "DaysOfWeek"));
                    return;
                }
            }

            var timeTrigger = triggers.Element(ns + "TimeTrigger");
            if (timeTrigger is not null)
            {
                var repInterval = timeTrigger.Element(ns + "Repetition")?.Element(ns + "Interval")?.Value;
                if (!string.IsNullOrWhiteSpace(repInterval))
                {
                    var ts = XmlConvert.ToTimeSpan(repInterval);
                    if (ts.TotalMinutes >= 1)
                    {
                        task.ScheduleType = ScheduleType.Interval;
                        task.IntervalMinutes = Math.Max(1, (int)Math.Round(ts.TotalMinutes));
                        return;
                    }
                }

                var start = ParseBoundary(timeTrigger.Element(ns + "StartBoundary")?.Value);
                if (start is not null)
                {
                    task.ScheduleType = ScheduleType.Once;
                    task.RunAtUtc = DateTime.SpecifyKind(start.Value, DateTimeKind.Local).ToUniversalTime();
                }
            }
        }
        catch
        {
            // Mantém ScheduleType.None se o gatilho for de tipo especial (ex.: LogonTrigger, BootTrigger).
        }
    }

    private static DateTime? ParseBoundary(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dt)
            ? dt
            : null;
    }

    private static WeekDays ParseWeekDays(XElement? element)
    {
        if (element is null) return WeekDays.None;
        var days = WeekDays.None;
        foreach (var child in element.Elements())
        {
            days |= child.Name.LocalName switch
            {
                "Sunday" => WeekDays.Sunday,
                "Monday" => WeekDays.Monday,
                "Tuesday" => WeekDays.Tuesday,
                "Wednesday" => WeekDays.Wednesday,
                "Thursday" => WeekDays.Thursday,
                "Friday" => WeekDays.Friday,
                "Saturday" => WeekDays.Saturday,
                _ => WeekDays.None,
            };
        }
        return days;
    }

    private static string Unquote(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var trimmed = value.Trim();
        return trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"'
            ? trimmed[1..^1].Trim()
            : trimmed;
    }

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
