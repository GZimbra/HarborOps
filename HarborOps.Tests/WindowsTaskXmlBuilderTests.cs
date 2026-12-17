using System.Xml.Linq;
using HarborOps.Core.Models;
using HarborOps.Infrastructure.Scheduling;
using Xunit;

namespace HarborOps.Tests;

public sealed class WindowsTaskXmlBuilderTests
{
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 17, 13, 0, 0, TimeSpan.Zero);

    [Fact]
    public void BuildXml_Once_GeneratesTimeTriggerAndExecAction()
    {
        var task = new ScriptTask
        {
            Id = 7,
            Name = "Relatorio & Exportacao",
            FilePath = @"C:\scripts\report.py",
            ScheduleType = ScheduleType.Once,
            RunAtUtc = FixedNow.AddHours(2).UtcDateTime,
            TimeoutSeconds = 1800,
            SyncWithWindowsTaskScheduler = true,
        };

        var xml = WindowsTaskXmlBuilder.BuildXml(
            task,
            @"C:\app\HarborOps.exe",
            "--run-task 7",
            @"C:\app",
            FixedNow,
            TimeZoneInfo.Utc);

        var doc = XDocument.Parse(xml);
        Assert.Equal("1.2", doc.Root?.Attribute("version")?.Value);
        Assert.Equal("2026-12-17T15:00:00", doc.Descendants(Ns + "TimeTrigger").Single().Element(Ns + "StartBoundary")?.Value);
        Assert.Equal("PT1860S", doc.Descendants(Ns + "ExecutionTimeLimit").Single().Value);
        Assert.Equal("InteractiveToken", doc.Descendants(Ns + "LogonType").Single().Value);
        Assert.Equal("LeastPrivilege", doc.Descendants(Ns + "RunLevel").Single().Value);

        var exec = doc.Descendants(Ns + "Exec").Single();
        Assert.Equal(@"C:\app\HarborOps.exe", exec.Element(Ns + "Command")?.Value);
        Assert.Equal("--run-task 7", exec.Element(Ns + "Arguments")?.Value);
        Assert.Equal(@"C:\app", exec.Element(Ns + "WorkingDirectory")?.Value);
    }

    [Fact]
    public void BuildXml_Daily_GeneratesScheduleByDay()
    {
        var task = new ScriptTask
        {
            Id = 2,
            Name = "Limpeza",
            ScheduleType = ScheduleType.Daily,
            TimeOfDay = new TimeSpan(8, 30, 0),
            TimeoutSeconds = 0,
            SyncWithWindowsTaskScheduler = true,
        };

        var xml = WindowsTaskXmlBuilder.BuildXml(task, "HarborOps.exe", "--run-task 2", null, FixedNow, TimeZoneInfo.Utc);
        var doc = XDocument.Parse(xml);

        var trigger = doc.Descendants(Ns + "CalendarTrigger").Single();
        Assert.Equal("2026-12-17T08:30:00", trigger.Element(Ns + "StartBoundary")?.Value);
        Assert.Equal("1", trigger.Element(Ns + "ScheduleByDay")?.Element(Ns + "DaysInterval")?.Value);
        Assert.Equal("PT0S", doc.Descendants(Ns + "ExecutionTimeLimit").Single().Value);
    }

    [Fact]
    public void BuildXml_Weekly_GeneratesSelectedDaysOfWeek()
    {
        var task = new ScriptTask
        {
            Id = 3,
            Name = "Backup semanal",
            ScheduleType = ScheduleType.Weekly,
            TimeOfDay = new TimeSpan(22, 0, 0),
            DaysOfWeek = WeekDays.Monday | WeekDays.Wednesday | WeekDays.Friday,
            SyncWithWindowsTaskScheduler = true,
        };

        var xml = WindowsTaskXmlBuilder.BuildXml(task, "HarborOps.exe", "--run-task 3", null, FixedNow, TimeZoneInfo.Utc);
        var doc = XDocument.Parse(xml);

        var days = doc.Descendants(Ns + "DaysOfWeek").Single().Elements().Select(e => e.Name.LocalName).ToArray();
        Assert.Equal(["Monday", "Wednesday", "Friday"], days);
    }

    [Fact]
    public void BuildXml_Interval_GeneratesRepetitionInMinutes()
    {
        var task = new ScriptTask
        {
            Id = 4,
            Name = "Sync 15m",
            ScheduleType = ScheduleType.Interval,
            IntervalMinutes = 15,
            SyncWithWindowsTaskScheduler = true,
        };

        var xml = WindowsTaskXmlBuilder.BuildXml(task, "HarborOps.exe", "--run-task 4", null, FixedNow, TimeZoneInfo.Utc);
        var doc = XDocument.Parse(xml);

        var trigger = doc.Descendants(Ns + "TimeTrigger").Single();
        Assert.Equal("2026-12-17T13:15:00", trigger.Element(Ns + "StartBoundary")?.Value);
        Assert.Equal("PT15M", trigger.Element(Ns + "Repetition")?.Element(Ns + "Interval")?.Value);
    }

    [Fact]
    public void BuildXml_CronWorkdays_TranslatesToWeeklyTrigger()
    {
        var task = new ScriptTask
        {
            Id = 5,
            Name = "Cron dias uteis",
            ScheduleType = ScheduleType.Cron,
            CronExpression = "0 8 * * 1-5",
            SyncWithWindowsTaskScheduler = true,
        };

        Assert.Null(WindowsTaskXmlBuilder.Validate(task, FixedNow, TimeZoneInfo.Utc));
        var xml = WindowsTaskXmlBuilder.BuildXml(task, "HarborOps.exe", "--run-task 5", null, FixedNow, TimeZoneInfo.Utc);
        var doc = XDocument.Parse(xml);

        var days = doc.Descendants(Ns + "DaysOfWeek").Single().Elements().Select(e => e.Name.LocalName).ToArray();
        Assert.Equal(["Monday", "Tuesday", "Wednesday", "Thursday", "Friday"], days);
        Assert.Equal("2026-12-17T08:00:00", doc.Descendants(Ns + "StartBoundary").Single().Value);
    }

    [Fact]
    public void BuildXml_CronEvery15Minutes_TranslatesToIntervalTrigger()
    {
        var task = new ScriptTask
        {
            Id = 6,
            Name = "Cron 15m",
            ScheduleType = ScheduleType.Cron,
            CronExpression = "*/15 * * * *",
            SyncWithWindowsTaskScheduler = true,
        };

        Assert.Null(WindowsTaskXmlBuilder.Validate(task, FixedNow, TimeZoneInfo.Utc));
        var xml = WindowsTaskXmlBuilder.BuildXml(task, "HarborOps.exe", "--run-task 6", null, FixedNow, TimeZoneInfo.Utc);
        var doc = XDocument.Parse(xml);

        Assert.Equal("PT15M", doc.Descendants(Ns + "Interval").Single().Value);
    }

    [Fact]
    public void BuildXml_Manual_GeneratesEmptyTriggersAndAllowStartOnDemand()
    {
        var task = new ScriptTask
        {
            Id = 9,
            Name = "Manual Sob Demanda",
            FilePath = @"C:\scripts\manual.py",
            ScheduleType = ScheduleType.None,
            SyncWithWindowsTaskScheduler = true,
        };

        Assert.Null(WindowsTaskXmlBuilder.Validate(task, FixedNow, TimeZoneInfo.Utc));
        var xml = WindowsTaskXmlBuilder.BuildXml(task, "HarborOps.exe", "--run-task 9", null, FixedNow, TimeZoneInfo.Utc);
        var doc = XDocument.Parse(xml);

        var triggers = doc.Descendants(Ns + "Triggers").Single();
        Assert.Empty(triggers.Elements());
        Assert.Equal("true", doc.Descendants(Ns + "AllowStartOnDemand").Single().Value);
    }

    [Fact]
    public void Validate_UnsupportedComplexCron_ReturnsError()
    {
        var task = new ScriptTask
        {
            Id = 8,
            Name = "Cron complexo",
            ScheduleType = ScheduleType.Cron,
            CronExpression = "0 9-17/2 * * 1-5",
            SyncWithWindowsTaskScheduler = true,
        };

        var error = WindowsTaskXmlBuilder.Validate(task, FixedNow, TimeZoneInfo.Utc);
        Assert.NotNull(error);
        Assert.Contains("Agendador de Tarefas do Windows", error);
    }
}
