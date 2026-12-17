using ScriptDock.Core.Execution;
using ScriptDock.Core.Models;
using ScriptDock.Core.Scheduling;
using ScriptDock.Infrastructure.Execution;

namespace ScriptDock.Tests;

public class ArgumentParserTests
{
    [Theory]
    [InlineData("", new string[0])]
    [InlineData("a b  c", new[] { "a", "b", "c" })]
    [InlineData("\"C:\\Program Files\\x\" --flag", new[] { "C:\\Program Files\\x", "--flag" })]
    [InlineData("say \\\"hi\\\"", new[] { "say", "\"hi\"" })]
    [InlineData("\"a \"\"b\"\" c\"", new[] { "a \"b\" c" })]
    [InlineData("\"\" x", new[] { "", "x" })]
    [InlineData("C:\\dir\\ next", new[] { "C:\\dir\\", "next" })]
    [InlineData("--x=1;rm -rf /", new[] { "--x=1;rm", "-rf", "/" })]
    public void Split_follows_msvc_rules(string input, string[] expected) =>
        Assert.Equal(expected, ArgumentParser.Split(input));
}

public class CommandBuilderTests
{
    [Fact]
    public void Python_uses_unbuffered_and_argument_list()
    {
        var spec = CommandBuilder.Build(new ScriptTask { FilePath = "/tmp/a.py", Arguments = "--n \"x y\"" });
        Assert.Equal("python", spec.FileName);
        Assert.Equal(new[] { "-u", "/tmp/a.py", "--n", "x y" }, spec.ArgumentList);
        Assert.Null(spec.RawArguments);
    }

    [Fact]
    public void PowerShell_uses_file_mode()
    {
        var spec = CommandBuilder.Build(new ScriptTask { FilePath = "C:\\s\\a.ps1" });
        Assert.Equal("powershell", spec.FileName);
        Assert.Contains("-File", spec.ArgumentList);
        Assert.Contains("-NonInteractive", spec.ArgumentList);
    }

    [Fact]
    public void Cmd_builds_quoted_raw_command()
    {
        var spec = CommandBuilder.Build(new ScriptTask { FilePath = "C:\\my dir\\run.bat", Arguments = "a \"b c\"", WorkingDirectory = "C:\\" });
        Assert.Equal("cmd.exe", spec.FileName);
        Assert.Equal("/d /s /c \"\"C:\\my dir\\run.bat\" a \"b c\"\"", spec.RawArguments);
    }

    [Theory]
    [InlineData("x & calc")]
    [InlineData("x | whoami")]
    [InlineData("%PATH%")]
    [InlineData("a^b")]
    [InlineData("> out.txt")]
    public void Cmd_rejects_metacharacters(string args) =>
        Assert.Throws<ArgumentException>(() =>
            CommandBuilder.Build(new ScriptTask { FilePath = "C:\\run.bat", Arguments = args, WorkingDirectory = "C:\\" }));

    [Fact]
    public void Custom_without_path_fails() =>
        Assert.Throws<ArgumentException>(() =>
            CommandBuilder.Build(new ScriptTask { FilePath = "/tmp/a.sh", Interpreter = InterpreterType.Custom }));
}

public class CronConverterTests
{
    [Theory]
    [InlineData("*/5 * * * *", "0 */5 * * * ?")]
    [InlineData("30 8 * * 1-5", "0 30 8 ? * 2-6")]
    [InlineData("0 0 * * 0,7", "0 0 0 ? * 1,1")]
    [InlineData("0 12 1 * *", "0 0 12 1 * ?")]
    [InlineData("0 9 * * 5#2", "0 0 9 ? * 6#2")]
    [InlineData("0 9 * * MON-FRI", "0 0 9 ? * MON-FRI")]
    [InlineData("0 0/15 * * * ?", "0 0/15 * * * ?")]
    public void Converts_unix_to_quartz(string unix, string quartz) =>
        Assert.Equal(quartz, CronConverter.ToQuartz(unix));

    [Theory]
    [InlineData("0 0 1 * 1")]
    [InlineData("* * *")]
    [InlineData("")]
    public void Rejects_unsupported(string expr) =>
        Assert.Throws<FormatException>(() => CronConverter.ToQuartz(expr));
}

public class BoundedTextBufferTests
{
    [Fact]
    public void Keeps_everything_under_limit()
    {
        var b = new BoundedTextBuffer(100);
        b.Append("hello");
        b.Append(" world");
        Assert.Equal("hello world", b.ToString());
        Assert.False(b.IsTruncated);
    }

    [Fact]
    public void Keeps_head_and_tail_when_over_limit()
    {
        var b = new BoundedTextBuffer(10);
        b.Append("ABCDE");                 // head cheio
        for (var i = 0; i < 1000; i++) b.Append("x");
        b.Append("VWXYZ");                 // tail
        var s = b.ToString();
        Assert.True(b.IsTruncated);
        Assert.StartsWith("ABCDE", s);
        Assert.EndsWith("VWXYZ", s);
        Assert.Contains("omitidos", s);
        Assert.Equal(1010, b.TotalChars);
    }

    [Fact]
    public void Single_huge_append_keeps_last_chars()
    {
        var b = new BoundedTextBuffer(10);
        b.Append(new string('a', 5) + new string('b', 100) + "12345");
        Assert.EndsWith("12345", b.ToString());
        Assert.StartsWith("aaaaa", b.ToString());
    }
}

public class ScheduleDescriberTests
{
    [Fact]
    public void Describes_common_cases()
    {
        Assert.Equal("Manual", ScheduleDescriber.Describe(new ScriptTask()));
        Assert.Equal("Diário às 08:05", ScheduleDescriber.Describe(new ScriptTask { ScheduleType = ScheduleType.Daily, TimeOfDay = new TimeSpan(8, 5, 0) }));
        Assert.Equal("Seg a Sex às 18:00", ScheduleDescriber.Describe(new ScriptTask { ScheduleType = ScheduleType.Weekly, DaysOfWeek = WeekDays.WorkDays, TimeOfDay = new TimeSpan(18, 0, 0) }));
        Assert.Equal("A cada 2 h", ScheduleDescriber.Describe(new ScriptTask { ScheduleType = ScheduleType.Interval, IntervalMinutes = 120 }));
        Assert.Equal("A cada 15 min", ScheduleDescriber.Describe(new ScriptTask { ScheduleType = ScheduleType.Interval, IntervalMinutes = 15 }));
    }
}
