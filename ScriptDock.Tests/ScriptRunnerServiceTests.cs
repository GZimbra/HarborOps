using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using ScriptDock.Core.Models;
using ScriptDock.Infrastructure.Data;
using ScriptDock.Infrastructure.Execution;

namespace ScriptDock.Tests;

/// <summary>
/// Testes de integração do runner com SQLite real e processos reais.
/// Usam /bin/sh, então só rodam fora do Windows; no Windows o mesmo código é exercitado pelo app.
/// </summary>
public sealed class ScriptRunnerServiceTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "scriptdock-tests-" + Guid.NewGuid().ToString("N"));
    private TestDbFactory _factory = null!;
    private ScriptRunnerService _runner = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        _factory = new TestDbFactory(Path.Combine(_dir, "test.db"));
        await using var db = _factory.CreateDbContext();
        await DatabaseInitializer.InitializeAsync(db);
        _runner = new ScriptRunnerService(_factory,
            new RunnerOptions { MaxOutputChars = 200_000, KeepLogsPerTask = 3, PipeDrainTimeout = TimeSpan.FromSeconds(2) },
            NullLogger<ScriptRunnerService>.Instance);
    }

    public Task DisposeAsync()
    {
        _runner.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
        return Task.CompletedTask;
    }

    private async Task<int> AddShellTask(string body, string? args = null, int timeout = 30)
    {
        var path = Path.Combine(_dir, $"s{Guid.NewGuid():N}.sh");
        await File.WriteAllTextAsync(path, body);
        await using var db = _factory.CreateDbContext();
        var t = new ScriptTask
        {
            Name = "t", FilePath = path, Arguments = args, Interpreter = InterpreterType.Custom,
            CustomInterpreterPath = "/bin/sh", TimeoutSeconds = timeout,
        };
        db.ScriptTasks.Add(t);
        await db.SaveChangesAsync();
        return t.Id;
    }

    private static bool OnUnix => !OperatingSystem.IsWindows();

    [Fact]
    public async Task Captures_stdout_stderr_exit_code_and_duration()
    {
        if (!OnUnix) return;
        var id = await AddShellTask("echo \"out:$1\"; echo err >&2; exit 0", "\"a b\"");
        var log = await _runner.RunAsync(id, ExecutionTrigger.Manual);

        Assert.NotNull(log);
        Assert.Equal(ExecutionStatus.Success, log!.Status);
        Assert.Equal(0, log.ExitCode);
        Assert.Equal("out:a b\n", log.StdOut);
        Assert.Equal("err\n", log.StdErr);
        Assert.NotNull(log.DurationMs);

        await using var db = _factory.CreateDbContext();
        var task = await db.ScriptTasks.SingleAsync(x => x.Id == id);
        Assert.Equal(ExecutionStatus.Success, task.LastStatus);
        var stored = await db.ExecutionLogs.SingleAsync(x => x.Id == log.Id);
        Assert.Equal("out:a b\n", stored.StdOut);
    }

    [Fact]
    public async Task Shell_metacharacters_in_arguments_are_not_interpreted()
    {
        if (!OnUnix) return;
        var marker = Path.Combine(_dir, "pwned");
        var id = await AddShellTask("printf '%s' \"$1\"", $"\"; touch {marker}\"");
        var log = await _runner.RunAsync(id, ExecutionTrigger.Manual);
        Assert.Equal($"; touch {marker}", log!.StdOut);
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task Non_zero_exit_is_error()
    {
        if (!OnUnix) return;
        var id = await AddShellTask("echo falhou >&2; exit 3");
        var log = await _runner.RunAsync(id, ExecutionTrigger.Scheduled);
        Assert.Equal(ExecutionStatus.Error, log!.Status);
        Assert.Equal(3, log.ExitCode);
        Assert.Equal(ExecutionTrigger.Scheduled, log.Trigger);
    }

    [Fact]
    public async Task Large_output_on_both_pipes_does_not_deadlock_and_is_truncated()
    {
        if (!OnUnix) return;
        // ~4 MB em cada stream, intercalado: sem leitura paralela o processo trava com pipe cheio.
        var id = await AddShellTask(
            "i=0; while [ $i -lt 40 ]; do head -c 100000 /dev/zero | tr '\\0' 'o'; head -c 100000 /dev/zero | tr '\\0' 'e' >&2; i=$((i+1)); done; echo FIM",
            timeout: 60);
        var sw = Stopwatch.StartNew();
        var log = await _runner.RunAsync(id, ExecutionTrigger.Manual);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(30));
        Assert.Equal(ExecutionStatus.Success, log!.Status);
        Assert.True(log.OutputTruncated);
        Assert.EndsWith("FIM\n", log.StdOut);
        Assert.True(log.StdOut.Length < 210_000);
    }

    [Fact]
    public async Task Timeout_kills_process_tree()
    {
        if (!OnUnix) return;
        var pidFile = Path.Combine(_dir, "child.pid");
        // Filho em background que dorme 60s e herda os pipes.
        var id = await AddShellTask($"sleep 60 & echo $! > {pidFile}; wait", timeout: 1);
        var sw = Stopwatch.StartNew();
        var log = await _runner.RunAsync(id, ExecutionTrigger.Manual);

        Assert.Equal(ExecutionStatus.Timeout, log!.Status);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"demorou {sw.Elapsed}");
        var childPid = int.Parse((await File.ReadAllTextAsync(pidFile)).Trim());
        await Task.Delay(300);
        Assert.False(IsAlive(childPid), "processo filho sobreviveu ao timeout");
    }

    [Fact]
    public async Task Cancel_stops_execution()
    {
        if (!OnUnix) return;
        var id = await AddShellTask("sleep 30");
        var run = _runner.RunAsync(id, ExecutionTrigger.Manual);
        await WaitUntil(() => _runner.IsRunning(id));
        await Task.Delay(200);
        Assert.True(_runner.Cancel(id));
        var log = await run;
        Assert.Equal(ExecutionStatus.Cancelled, log!.Status);
        Assert.False(_runner.IsRunning(id));
    }

    [Fact]
    public async Task Same_task_does_not_run_twice_concurrently()
    {
        if (!OnUnix) return;
        var id = await AddShellTask("sleep 1");
        var first = _runner.RunAsync(id, ExecutionTrigger.Manual);
        await WaitUntil(() => _runner.IsRunning(id));
        var second = await _runner.RunAsync(id, ExecutionTrigger.Scheduled);
        Assert.Null(second);
        Assert.Equal(ExecutionStatus.Success, (await first)!.Status);
    }

    [Fact]
    public async Task Missing_interpreter_is_reported_as_error()
    {
        if (!OnUnix) return;
        var id = await AddShellTask("echo x");
        await using (var db = _factory.CreateDbContext())
        {
            await db.ScriptTasks.Where(x => x.Id == id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.CustomInterpreterPath, "/nao/existe/python"));
        }
        var log = await _runner.RunAsync(id, ExecutionTrigger.Manual);
        Assert.Equal(ExecutionStatus.Error, log!.Status);
        Assert.Null(log.ExitCode);
        Assert.Contains("Falha ao iniciar", log.ErrorMessage);
    }

    [Fact]
    public async Task Missing_file_is_reported_as_error()
    {
        if (!OnUnix) return;
        var id = await AddShellTask("echo x");
        await using (var db = _factory.CreateDbContext())
        {
            await db.ScriptTasks.Where(x => x.Id == id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.FilePath, "/nao/existe.sh"));
        }
        var log = await _runner.RunAsync(id, ExecutionTrigger.Manual);
        Assert.Equal(ExecutionStatus.Error, log!.Status);
        Assert.Contains("não encontrado", log.ErrorMessage);
    }

    [Fact]
    public async Task Old_logs_are_pruned()
    {
        if (!OnUnix) return;
        var id = await AddShellTask("echo x");
        for (var i = 0; i < 5; i++) await _runner.RunAsync(id, ExecutionTrigger.Manual);
        await using var db = _factory.CreateDbContext();
        Assert.Equal(3, await db.ExecutionLogs.CountAsync(x => x.ScriptTaskId == id));
    }

    [Fact]
    public async Task Live_output_events_are_raised()
    {
        if (!OnUnix) return;
        var id = await AddShellTask("echo um; echo dois >&2");
        var chunks = new List<(string, bool)>();
        _runner.OutputReceived += (_, c) => { lock (chunks) chunks.Add((c.Text, c.IsError)); };
        await _runner.RunAsync(id, ExecutionTrigger.Manual);
        Assert.Contains(chunks, c => c.Item1.Contains("um") && !c.Item2);
        Assert.Contains(chunks, c => c.Item1.Contains("dois") && c.Item2);
    }

    private static bool IsAlive(int pid)
    {
        // Zumbi (Z) = já morto, aguardando reap pelo init do container.
        var stat = $"/proc/{pid}/stat";
        if (File.Exists(stat))
        {
            try
            {
                var text = File.ReadAllText(stat);
                var state = text[(text.LastIndexOf(')') + 2)..].Split(' ')[0];
                return state != "Z" && state != "X";
            }
            catch (IOException) { return false; }
        }
        try { return !Process.GetProcessById(pid).HasExited; }
        catch (ArgumentException) { return false; }
    }

    private static async Task WaitUntil(Func<bool> cond)
    {
        var sw = Stopwatch.StartNew();
        while (!cond() && sw.Elapsed < TimeSpan.FromSeconds(5)) await Task.Delay(20);
        Assert.True(cond());
    }

    private sealed class TestDbFactory(string path) : IDbContextFactory<ScriptDockDbContext>
    {
        public ScriptDockDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<ScriptDockDbContext>().UseSqlite($"Data Source={path}").Options);
    }
}
