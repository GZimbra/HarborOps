using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using HarborOps.Core.Models;
using HarborOps.Core.Scheduling;

namespace HarborOps.Infrastructure.Scheduling;

/// <summary>
/// Gera XML 1.2 compatível com o Agendador de Tarefas do Windows (schtasks /Create /XML).
/// Independente de idioma/formato de data regional do SO.
/// </summary>
public static class WindowsTaskXmlBuilder
{
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    public static string? Validate(ScriptTask task, DateTimeOffset? now = null, TimeZoneInfo? tz = null)
    {
        if (task.ScheduleType == ScheduleType.None) return null;
        return TryBuildTriggers(task, now ?? DateTimeOffset.UtcNow, tz ?? TimeZoneInfo.Local, out _, out var error)
            ? null
            : error;
    }

    public static string BuildXml(
        ScriptTask task,
        string command,
        string arguments,
        string? workingDirectory,
        DateTimeOffset? now = null,
        TimeZoneInfo? tz = null)
    {
        var currentNow = now ?? DateTimeOffset.UtcNow;
        var zone = tz ?? TimeZoneInfo.Local;

        if (!TryBuildTriggers(task, currentNow, zone, out var triggers, out var error))
            throw new InvalidOperationException(error ?? "Agendamento incompatível com o Agendador de Tarefas do Windows.");

        if (task.ScheduleType != ScheduleType.None && triggers.Count == 0)
            throw new InvalidOperationException(error ?? "Agendamento incompatível com o Agendador de Tarefas do Windows.");

        var description = string.IsNullOrWhiteSpace(task.Description)
            ? $"HarborOps #{task.Id}: {task.Name} ({task.FilePath})"
            : $"HarborOps #{task.Id}: {task.Name} — {task.Description}";

        // Dá 60s de folga para o ScriptRunnerService encerrar a árvore e gravar o log de timeout no SQLite.
        var executionTimeLimit = task.TimeoutSeconds <= 0
            ? "PT0S"
            : $"PT{task.TimeoutSeconds + 60}S";

        var exec = new XElement(Ns + "Exec",
            new XElement(Ns + "Command", command),
            new XElement(Ns + "Arguments", arguments));

        if (!string.IsNullOrWhiteSpace(workingDirectory))
            exec.Add(new XElement(Ns + "WorkingDirectory", workingDirectory));

        var doc = new XDocument(
            new XDeclaration("1.0", "UTF-16", null),
            new XElement(Ns + "Task",
                new XAttribute("version", "1.2"),
                new XElement(Ns + "RegistrationInfo",
                    new XElement(Ns + "Author", "HarborOps"),
                    new XElement(Ns + "Description", description)),
                new XElement(Ns + "Triggers", triggers),
                new XElement(Ns + "Principals",
                    new XElement(Ns + "Principal",
                        new XAttribute("id", "Author"),
                        new XElement(Ns + "LogonType", "InteractiveToken"),
                        new XElement(Ns + "RunLevel", "LeastPrivilege"))),
                new XElement(Ns + "Settings",
                    new XElement(Ns + "MultipleInstancesPolicy", "IgnoreNew"),
                    new XElement(Ns + "DisallowStartIfOnBatteries", "false"),
                    new XElement(Ns + "StopIfGoingOnBatteries", "false"),
                    new XElement(Ns + "AllowHardTerminate", "true"),
                    new XElement(Ns + "StartWhenAvailable", "false"),
                    new XElement(Ns + "RunOnlyIfNetworkAvailable", "false"),
                    new XElement(Ns + "AllowStartOnDemand", "true"),
                    new XElement(Ns + "Enabled", "true"),
                    new XElement(Ns + "Hidden", "false"),
                    new XElement(Ns + "RunOnlyIfIdle", "false"),
                    new XElement(Ns + "WakeToRun", "false"),
                    new XElement(Ns + "ExecutionTimeLimit", executionTimeLimit),
                    new XElement(Ns + "Priority", "7")),
                new XElement(Ns + "Actions",
                    new XAttribute("Context", "Author"),
                    exec)));

        var settings = new XmlWriterSettings
        {
            Indent = true,
            Encoding = Encoding.Unicode,
            OmitXmlDeclaration = false,
        };
        using var sw = new Utf16StringWriter();
        using (var xw = XmlWriter.Create(sw, settings))
            doc.Save(xw);
        return sw.ToString();
    }

    private static bool TryBuildTriggers(
        ScriptTask task,
        DateTimeOffset nowUtc,
        TimeZoneInfo tz,
        out List<XElement> triggers,
        out string? error)
    {
        triggers = [];
        error = null;
        var localNow = TimeZoneInfo.ConvertTime(nowUtc, tz);

        switch (task.ScheduleType)
        {
            case ScheduleType.None:
                return true;

            case ScheduleType.Once:
            {
                if (task.RunAtUtc is not { } runAtUtc)
                {
                    error = "Informe data e hora da execução.";
                    return false;
                }
                var utc = new DateTimeOffset(DateTime.SpecifyKind(runAtUtc, DateTimeKind.Utc));
                if (utc <= nowUtc)
                {
                    error = "Data/hora da execução única já passou.";
                    return false;
                }
                var local = TimeZoneInfo.ConvertTime(utc, tz);
                triggers.Add(new XElement(Ns + "TimeTrigger",
                    new XElement(Ns + "StartBoundary", FormatBoundary(local.DateTime)),
                    new XElement(Ns + "Enabled", "true")));
                return true;
            }

            case ScheduleType.Daily:
            {
                if (task.TimeOfDay is not { } tod)
                {
                    error = "Informe o horário.";
                    return false;
                }
                var start = localNow.Date + tod;
                triggers.Add(BuildDailyTrigger(start));
                return true;
            }

            case ScheduleType.Weekly:
            {
                if (task.TimeOfDay is not { } tod)
                {
                    error = "Informe o horário.";
                    return false;
                }
                var days = ScheduleDescriber.ToDayOfWeek(task.DaysOfWeek).ToArray();
                if (days.Length == 0)
                {
                    error = "Selecione ao menos um dia da semana.";
                    return false;
                }
                var start = localNow.Date + tod;
                triggers.Add(BuildWeeklyTrigger(start, days));
                return true;
            }

            case ScheduleType.Interval:
            {
                if (task.IntervalMinutes is not > 0)
                {
                    error = "Intervalo deve ser maior que zero.";
                    return false;
                }
                var minutes = task.IntervalMinutes.Value;
                var start = localNow.DateTime.AddMinutes(minutes);
                triggers.Add(BuildIntervalTrigger(start, minutes));
                return true;
            }

            case ScheduleType.Cron:
                return TryBuildCronTrigger(task.CronExpression, localNow.DateTime, triggers, out error);

            default:
                error = "Tipo de agendamento desconhecido.";
                return false;
        }
    }

    private static bool TryBuildCronTrigger(
        string? rawCron,
        DateTime localNow,
        List<XElement> triggers,
        out string? error)
    {
        error = null;
        string quartz;
        try
        {
            quartz = CronConverter.ToQuartz(rawCron ?? string.Empty);
        }
        catch (FormatException ex)
        {
            error = ex.Message;
            return false;
        }

        var parts = quartz.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 6)
        {
            error = "Expressão cron inválida.";
            return false;
        }

        var sec = parts[0];
        var min = parts[1];
        var hour = parts[2];
        var dom = parts[3];
        var month = parts[4];
        var dow = parts[5];

        // Só traduzimos expressões com segundos = 0 e todos os meses (*) sem ano específico.
        var hasYear = parts.Length == 7 && parts[6] != "*";
        if (sec != "0" || month != "*" || hasYear)
        {
            error = UnsupportedCronMessage();
            return false;
        }

        // Caso 1: a cada N minutos (0 */N * * * ? ou 0 0/N * * * ?)
        if (TryParseStep(min, out var stepMin) && hour == "*" && IsWildcard(dom) && IsWildcard(dow))
        {
            triggers.Add(BuildIntervalTrigger(localNow.AddMinutes(stepMin), stepMin));
            return true;
        }

        // Caso 2: a cada H horas (0 0 */H * * ? ou 0 M */H * * ?)
        if (int.TryParse(min, NumberStyles.Integer, CultureInfo.InvariantCulture, out var fixedMinForHourStep)
            && fixedMinForHourStep is >= 0 and <= 59
            && TryParseStep(hour, out var stepHour)
            && IsWildcard(dom) && IsWildcard(dow))
        {
            var intervalMinutes = stepHour * 60;
            var start = new DateTime(localNow.Year, localNow.Month, localNow.Day, localNow.Hour, fixedMinForHourStep, 0);
            if (start <= localNow) start = start.AddHours(1);
            triggers.Add(BuildIntervalTrigger(start, intervalMinutes));
            return true;
        }

        // Casos 3, 4 e 5 exigem minuto e hora fixos.
        if (!int.TryParse(min, NumberStyles.Integer, CultureInfo.InvariantCulture, out var m) || m is < 0 or > 59 ||
            !int.TryParse(hour, NumberStyles.Integer, CultureInfo.InvariantCulture, out var h) || h is < 0 or > 23)
        {
            error = UnsupportedCronMessage();
            return false;
        }

        var boundary = localNow.Date + new TimeSpan(h, m, 0);

        // Caso 3: Diário (0 M H * * ? ou 0 M H ? * *)
        if (IsWildcard(dom) && IsWildcard(dow))
        {
            triggers.Add(BuildDailyTrigger(boundary));
            return true;
        }

        // Caso 4: Semanal (0 M H ? * MON-FRI / 1-5 / MON,WED)
        if (IsWildcard(dom) && !IsWildcard(dow) && TryParseQuartzDaysOfWeek(dow, out var days) && days.Length > 0)
        {
            triggers.Add(BuildWeeklyTrigger(boundary, days));
            return true;
        }

        // Caso 5: Mensal em dias específicos (0 M H 1 * ? ou 0 M H 1,15 * ?)
        if (!IsWildcard(dom) && IsWildcard(dow) && TryParseDaysOfMonth(dom, out var monthDays) && monthDays.Length > 0)
        {
            triggers.Add(BuildMonthlyTrigger(boundary, monthDays));
            return true;
        }

        error = UnsupportedCronMessage();
        return false;
    }

    private static XElement BuildDailyTrigger(DateTime startLocal) =>
        new(Ns + "CalendarTrigger",
            new XElement(Ns + "StartBoundary", FormatBoundary(startLocal)),
            new XElement(Ns + "Enabled", "true"),
            new XElement(Ns + "ScheduleByDay",
                new XElement(Ns + "DaysInterval", "1")));

    private static XElement BuildWeeklyTrigger(DateTime startLocal, DayOfWeek[] days) =>
        new(Ns + "CalendarTrigger",
            new XElement(Ns + "StartBoundary", FormatBoundary(startLocal)),
            new XElement(Ns + "Enabled", "true"),
            new XElement(Ns + "ScheduleByWeek",
                new XElement(Ns + "WeeksInterval", "1"),
                new XElement(Ns + "DaysOfWeek", days.Distinct().Select(d => new XElement(Ns + DayElementName(d))))));

    private static XElement BuildMonthlyTrigger(DateTime startLocal, int[] daysOfMonth) =>
        new(Ns + "CalendarTrigger",
            new XElement(Ns + "StartBoundary", FormatBoundary(startLocal)),
            new XElement(Ns + "Enabled", "true"),
            new XElement(Ns + "ScheduleByMonth",
                new XElement(Ns + "DaysOfMonth", daysOfMonth.Select(d => new XElement(Ns + "Day", d))),
                new XElement(Ns + "Months",
                    new XElement(Ns + "January"), new XElement(Ns + "February"), new XElement(Ns + "March"),
                    new XElement(Ns + "April"), new XElement(Ns + "May"), new XElement(Ns + "June"),
                    new XElement(Ns + "July"), new XElement(Ns + "August"), new XElement(Ns + "September"),
                    new XElement(Ns + "October"), new XElement(Ns + "November"), new XElement(Ns + "December"))));

    private static XElement BuildIntervalTrigger(DateTime startLocal, int minutes) =>
        new(Ns + "TimeTrigger",
            new XElement(Ns + "StartBoundary", FormatBoundary(startLocal)),
            new XElement(Ns + "Enabled", "true"),
            new XElement(Ns + "Repetition",
                new XElement(Ns + "Interval", $"PT{minutes}M"),
                new XElement(Ns + "StopAtDurationEnd", "false")));

    private static bool IsWildcard(string field) => field is "*" or "?";

    private static bool TryParseStep(string field, out int step)
    {
        step = 0;
        if (field.StartsWith("*/", StringComparison.Ordinal))
            return int.TryParse(field[2..], NumberStyles.Integer, CultureInfo.InvariantCulture, out step) && step > 0;
        if (field.StartsWith("0/", StringComparison.Ordinal))
            return int.TryParse(field[2..], NumberStyles.Integer, CultureInfo.InvariantCulture, out step) && step > 0;
        return false;
    }

    private static bool TryParseQuartzDaysOfWeek(string field, out DayOfWeek[] days)
    {
        var set = new HashSet<DayOfWeek>();
        foreach (var token in field.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var dash = token.IndexOf('-');
            if (dash > 0)
            {
                if (!TryParseQuartzDow(token[..dash], out var start) || !TryParseQuartzDow(token[(dash + 1)..], out var end))
                {
                    days = [];
                    return false;
                }
                var cur = (int)start;
                for (var guard = 0; guard < 7; guard++)
                {
                    set.Add((DayOfWeek)cur);
                    if (cur == (int)end) break;
                    cur = (cur + 1) % 7;
                }
            }
            else
            {
                if (!TryParseQuartzDow(token, out var single))
                {
                    days = [];
                    return false;
                }
                set.Add(single);
            }
        }
        days = set.OrderBy(d => d).ToArray();
        return days.Length > 0;
    }

    private static bool TryParseQuartzDow(string token, out DayOfWeek day)
    {
        // No Quartz: 1=SUN, 2=MON, ..., 7=SAT
        switch (token.Trim().ToUpperInvariant())
        {
            case "1" or "SUN": day = DayOfWeek.Sunday; return true;
            case "2" or "MON": day = DayOfWeek.Monday; return true;
            case "3" or "TUE": day = DayOfWeek.Tuesday; return true;
            case "4" or "WED": day = DayOfWeek.Wednesday; return true;
            case "5" or "THU": day = DayOfWeek.Thursday; return true;
            case "6" or "FRI": day = DayOfWeek.Friday; return true;
            case "7" or "SAT": day = DayOfWeek.Saturday; return true;
            default: day = default; return false;
        }
    }

    private static bool TryParseDaysOfMonth(string field, out int[] days)
    {
        var list = new List<int>();
        foreach (var token in field.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var d) || d is < 1 or > 31)
            {
                days = [];
                return false;
            }
            list.Add(d);
        }
        days = list.Distinct().OrderBy(d => d).ToArray();
        return days.Length > 0;
    }

    private static string DayElementName(DayOfWeek day) => day switch
    {
        DayOfWeek.Sunday => "Sunday",
        DayOfWeek.Monday => "Monday",
        DayOfWeek.Tuesday => "Tuesday",
        DayOfWeek.Wednesday => "Wednesday",
        DayOfWeek.Thursday => "Thursday",
        DayOfWeek.Friday => "Friday",
        DayOfWeek.Saturday => "Saturday",
        _ => throw new ArgumentOutOfRangeException(nameof(day)),
    };

    private static string FormatBoundary(DateTime local) =>
        local.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);

    private static string UnsupportedCronMessage() =>
        "Esta expressão cron não pode ser sincronizada diretamente com o Agendador de Tarefas do Windows. " +
        "Use Diário, Semanal, Intervalo ou um cron simples (ex.: '0 8 * * 1-5', '*/15 * * * *', '0 9 1 * *').";

    private sealed class Utf16StringWriter : StringWriter
    {
        public override Encoding Encoding => Encoding.Unicode;
    }
}
