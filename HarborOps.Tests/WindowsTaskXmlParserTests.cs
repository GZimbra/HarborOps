using HarborOps.Core.Models;
using HarborOps.Infrastructure.Scheduling;
using Xunit;

namespace HarborOps.Tests;

public sealed class WindowsTaskXmlParserTests
{
    [Fact]
    public void ToScriptTask_DailyBatTaskWithError_ParsesQuotedCommandAndErrorStatus()
    {
        const string xml = """
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Author>VW\USER</Author>
                <URI>\Consolidar mon</URI>
              </RegistrationInfo>
              <Triggers>
                <CalendarTrigger>
                  <StartBoundary>2026-11-11T09:00:00</StartBoundary>
                  <ScheduleByDay>
                    <DaysInterval>1</DaysInterval>
                  </ScheduleByDay>
                </CalendarTrigger>
              </Triggers>
              <Actions Context="Author">
                <Exec>
                  <Command>"C:\Users\Test\Desktop\MON\Executar_Consolidacao_Diaria.bat"</Command>
                </Exec>
              </Actions>
            </Task>
            """;

        var (cmd, args, wd, desc) = WindowsTaskXmlParser.ExtractExecInfo(xml);
        Assert.Equal(@"C:\Users\Test\Desktop\MON\Executar_Consolidacao_Diaria.bat", cmd);
        Assert.Null(args);
        Assert.Null(wd);
        Assert.Null(desc);

        var info = new WindowsScheduledTaskInfo
        {
            Path = @"\Consolidar mon",
            Folder = @"\",
            Name = "Consolidar mon",
            Command = cmd,
            Enabled = true,
            State = 3,
            LastRunAtUtc = new DateTime(2026, 12, 17, 12, 0, 1, DateTimeKind.Utc),
            NextRunAtUtc = new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc),
            LastTaskResult = 1,
            Xml = xml,
        };

        var task = WindowsTaskXmlParser.ToScriptTask(info);
        Assert.Equal("Consolidar mon", task.Name);
        Assert.Equal(@"\Consolidar mon", task.ExternalWindowsTaskPath);
        Assert.Equal(ScheduleType.Daily, task.ScheduleType);
        Assert.Equal(new TimeSpan(9, 0, 0), task.TimeOfDay);
        Assert.Equal(ExecutionStatus.Error, task.LastStatus);
        Assert.Equal(1, task.LastExitCode);
        Assert.True(task.SyncWithWindowsTaskScheduler);
    }

    [Theory]
    [InlineData(0, 3, ExecutionStatus.Success)]
    [InlineData(1, 3, ExecutionStatus.Error)]
    [InlineData(0x00041301, 4, ExecutionStatus.Running)]
    [InlineData(0x00041303, 3, ExecutionStatus.None)]
    [InlineData(0x00041306, 3, ExecutionStatus.Cancelled)]
    public void InterpretTaskResult_MapsWindowsCodesCorrectly(int code, int state, ExecutionStatus expected)
    {
        var (status, error) = WindowsTaskXmlParser.InterpretTaskResult(
            code,
            new DateTime(2026, 12, 17, 12, 0, 0, DateTimeKind.Utc),
            state);

        Assert.Equal(expected, status);
        if (expected == ExecutionStatus.Error)
            Assert.False(string.IsNullOrWhiteSpace(error));
    }
}
