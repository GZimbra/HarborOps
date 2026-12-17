using Quartz;
using ScriptDock.Core.Models;
using ScriptDock.Infrastructure.Scheduling;

namespace ScriptDock.Tests;

public class TriggerFactoryTests
{
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;
    // Quarta-feira, 17/12/2026 10:00 UTC
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset? FirstFire(ScriptTask t)
    {
        Assert.True(TriggerFactory.TryCreate(t, Now, Utc, out var trigger, out var error), error);
        Assert.NotNull(trigger);
        return ((Quartz.Spi.IOperableTrigger)trigger!).ComputeFirstFireTimeUtc(null);
    }

    [Fact]
    public void Daily_fires_next_day_if_time_passed() =>
        Assert.Equal(new DateTimeOffset(2026, 12, 18, 8, 30, 0, TimeSpan.Zero),
            FirstFire(new ScriptTask { ScheduleType = ScheduleType.Daily, TimeOfDay = new TimeSpan(8, 30, 0) }));

    [Fact]
    public void Daily_fires_today_if_time_ahead() =>
        Assert.Equal(new DateTimeOffset(2026, 12, 17, 11, 0, 0, TimeSpan.Zero),
            FirstFire(new ScriptTask { ScheduleType = ScheduleType.Daily, TimeOfDay = new TimeSpan(11, 0, 0) }));

    [Fact]
    public void Weekly_picks_next_selected_day() =>
        // Próxima segunda após quarta 17/12 = 21/12
        Assert.Equal(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero),
            FirstFire(new ScriptTask { ScheduleType = ScheduleType.Weekly, DaysOfWeek = WeekDays.Monday, TimeOfDay = new TimeSpan(9, 0, 0) }));

    [Fact]
    public void Interval_starts_after_one_interval() =>
        Assert.Equal(Now.AddMinutes(15),
            FirstFire(new ScriptTask { ScheduleType = ScheduleType.Interval, IntervalMinutes = 15 }));

    [Fact]
    public void Unix_cron_is_accepted() =>
        // dias úteis às 08:00 -> quinta 18/12
        Assert.Equal(new DateTimeOffset(2026, 12, 18, 8, 0, 0, TimeSpan.Zero),
            FirstFire(new ScriptTask { ScheduleType = ScheduleType.Cron, CronExpression = "0 8 * * 1-5" }));

    [Fact]
    public void Once_in_future_fires_at_date() =>
        Assert.Equal(Now.AddHours(2),
            FirstFire(new ScriptTask { ScheduleType = ScheduleType.Once, RunAtUtc = Now.AddHours(2).UtcDateTime }));

    [Theory]
    [InlineData(ScheduleType.Once)]
    [InlineData(ScheduleType.Daily)]
    [InlineData(ScheduleType.Weekly)]
    [InlineData(ScheduleType.Interval)]
    [InlineData(ScheduleType.Cron)]
    public void Incomplete_configuration_is_rejected(ScheduleType type) =>
        Assert.NotNull(TriggerFactory.Validate(new ScriptTask { ScheduleType = type, CronExpression = "bogus" }, Now, Utc));

    [Fact]
    public void Once_in_past_is_rejected() =>
        Assert.NotNull(TriggerFactory.Validate(
            new ScriptTask { ScheduleType = ScheduleType.Once, RunAtUtc = Now.AddMinutes(-1).UtcDateTime }, Now, Utc));

    [Fact]
    public void Manual_has_no_trigger()
    {
        Assert.True(TriggerFactory.TryCreate(new ScriptTask(), Now, Utc, out var t, out var e));
        Assert.Null(t);
        Assert.Null(e);
    }
}
