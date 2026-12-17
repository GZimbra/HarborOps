using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ScriptDock.Core.Abstractions;
using ScriptDock.Core.Execution;
using ScriptDock.Core.Models;
using ScriptDock.Infrastructure.Data;

namespace ScriptDock.Infrastructure.Execution;

/// <summary>
/// Executa scripts como processos filhos, sem bloquear a UI.
/// <list type="bullet">
/// <item>stdout e stderr lidos em paralelo e de forma assíncrona (evita deadlock de pipe cheio).</item>
/// <item>Saída limitada por <see cref="BoundedTextBuffer"/>.</item>
/// <item>Timeout/cancelamento encerram a árvore de processos inteira.</item>
/// <item>Argumentos via ArgumentList (sem concatenação de linha de comando).</item>
/// <item>No máximo uma execução simultânea por script.</item>
/// </list>
/// </summary>
public sealed class ScriptRunnerService(
    IDbContextFactory<ScriptDockDbContext> dbFactory,
    RunnerOptions options,
    ILogger<ScriptRunnerService> logger) : IScriptRunner, IDisposable
{
    private sealed class RunState(CancellationTokenSource cts)
    {
        public CancellationTokenSource Cts { get; } = cts;
        public long ExecutionId { get; set; }
        public BoundedTextBuffer? StdOut { get; set; }
        public BoundedTextBuffer? StdErr { get; set; }
    }

    private readonly ConcurrentDictionary<int, RunState> _running = new();

    public event EventHandler<ExecutionEvent>? ExecutionStarted;
    public event EventHandler<ExecutionEvent>? ExecutionFinished;
    public event EventHandler<OutputChunk>? OutputReceived;

    public bool IsRunning(int scriptTaskId) => _running.ContainsKey(scriptTaskId);

    public IReadOnlyCollection<int> RunningTaskIds => _running.Keys.ToArray();

    /// <summary>Saída acumulada da execução em andamento (para abrir o visualizador no meio da execução).</summary>
    public (long ExecutionId, string StdOut, string StdErr)? GetLiveOutput(int scriptTaskId) =>
        _running.TryGetValue(scriptTaskId, out var s) && s.StdOut is not null
            ? (s.ExecutionId, s.StdOut.ToString(), s.StdErr?.ToString() ?? string.Empty)
            : null;

    public bool Cancel(int scriptTaskId)
    {
        if (!_running.TryGetValue(scriptTaskId, out var state)) return false;
        try { state.Cts.Cancel(); } catch (ObjectDisposedException) { return false; }
        return true;
    }

    public async Task<ExecutionLog?> RunAsync(int scriptTaskId, ExecutionTrigger trigger, CancellationToken cancellationToken = default)
    {
        var state = new RunState(CancellationTokenSource.CreateLinkedTokenSource(cancellationToken));
        if (!_running.TryAdd(scriptTaskId, state))
        {
            state.Cts.Dispose();
            logger.LogInformation("Script {Id} já em execução; disparo {Trigger} ignorado.", scriptTaskId, trigger);
            return null;
        }

        try
        {
            ScriptTask task;
            var log = new ExecutionLog
            {
                ScriptTaskId = scriptTaskId,
                Trigger = trigger,
                StartedAtUtc = DateTime.UtcNow,
                Status = ExecutionStatus.Running,
            };

            await using (var db = await dbFactory.CreateDbContextAsync(CancellationToken.None))
            {
                task = await db.ScriptTasks.AsNoTracking().FirstOrDefaultAsync(x => x.Id == scriptTaskId, CancellationToken.None)
                       ?? throw new InvalidOperationException($"Script {scriptTaskId} não existe.");
                db.ExecutionLogs.Add(log);
                await db.ScriptTasks.Where(x => x.Id == scriptTaskId)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastStatus, ExecutionStatus.Running), CancellationToken.None);
                await db.SaveChangesAsync(CancellationToken.None);
            }

            state.ExecutionId = log.Id;
            Raise(ExecutionStarted, new ExecutionEvent(scriptTaskId, Clone(log)));

            await ExecuteProcessAsync(task, log, state);

            await PersistResultAsync(log);
            // Libera o slot antes do evento: assinantes que consultam IsRunning já veem "parado".
            _running.TryRemove(new KeyValuePair<int, RunState>(scriptTaskId, state));
            Raise(ExecutionFinished, new ExecutionEvent(scriptTaskId, Clone(log)));
            return log;
        }
        finally
        {
            // Remove só o próprio estado (não o de uma execução posterior do mesmo script).
            _running.TryRemove(new KeyValuePair<int, RunState>(scriptTaskId, state));
            state.Cts.Dispose();
        }
    }

    private async Task ExecuteProcessAsync(ScriptTask task, ExecutionLog log, RunState state)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            CommandSpec spec;
            try
            {
                spec = CommandBuilder.Build(task);
            }
            catch (ArgumentException ex)
            {
                Fail(log, ex.Message);
                return;
            }

            log.CommandLine = spec.Display;

            if (Path.IsPathRooted(task.FilePath) && !File.Exists(task.FilePath))
            {
                Fail(log, $"Arquivo não encontrado: {task.FilePath}");
                return;
            }
            if (!Directory.Exists(spec.WorkingDirectory))
            {
                Fail(log, $"Diretório de trabalho não existe: {spec.WorkingDirectory}");
                return;
            }

            var psi = new ProcessStartInfo
            {
                FileName = spec.FileName,
                WorkingDirectory = spec.WorkingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            if (spec.RawArguments is not null) psi.Arguments = spec.RawArguments;
            else foreach (var a in spec.ArgumentList) psi.ArgumentList.Add(a);

            psi.Environment["PYTHONIOENCODING"] = "utf-8";
            psi.Environment["PYTHONUNBUFFERED"] = "1";

            using var process = new Process { StartInfo = psi };
            try
            {
                if (!process.Start())
                {
                    Fail(log, "Processo não iniciou.");
                    return;
                }
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
            {
                Fail(log, $"Falha ao iniciar '{spec.FileName}': {ex.Message}. Verifique se o interpretador está instalado e no PATH.");
                return;
            }

            // Script que espera input recebe EOF em vez de travar para sempre.
            try { process.StandardInput.Close(); } catch (IOException) { }

            var stdout = state.StdOut = new BoundedTextBuffer(options.MaxOutputChars);
            var stderr = state.StdErr = new BoundedTextBuffer(options.MaxOutputChars);

            // Leitura dos dois pipes em paralelo, desde já: se um enche (4–64 KB) e ninguém lê, o filho trava.
            var outPump = PumpAsync(process.StandardOutput, stdout, task.Id, log.Id, isError: false);
            var errPump = PumpAsync(process.StandardError, stderr, task.Id, log.Id, isError: true);

            using var timeoutCts = task.TimeoutSeconds > 0
                ? new CancellationTokenSource(TimeSpan.FromSeconds(task.TimeoutSeconds))
                : new CancellationTokenSource();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(state.Cts.Token, timeoutCts.Token);

            var killed = false;
            try
            {
                await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                killed = true;
                KillTree(process);
                try
                {
                    await process.WaitForExitAsync(CancellationToken.None).WaitAsync(options.PipeDrainTimeout).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    logger.LogWarning("Processo do script {Id} não saiu após Kill.", task.Id);
                }
            }

            // Processo saiu, mas um neto desanexado pode manter o pipe aberto: não esperar indefinidamente.
            var drained = await Task.WhenAll(outPump, errPump).WaitAsync(options.PipeDrainTimeout)
                .ContinueWith(t => t.IsCompletedSuccessfully, TaskScheduler.Default).ConfigureAwait(false);

            log.StdOut = stdout.ToString();
            log.StdErr = stderr.ToString();
            log.OutputTruncated = stdout.IsTruncated || stderr.IsTruncated;
            log.ExitCode = process.HasExited ? process.ExitCode : null;

            if (!drained)
                log.ErrorMessage = "Leitura da saída interrompida: um processo filho manteve stdout/stderr aberto após o término.";

            if (killed)
            {
                if (timeoutCts.IsCancellationRequested)
                {
                    log.Status = ExecutionStatus.Timeout;
                    log.ErrorMessage = $"Tempo limite de {task.TimeoutSeconds}s excedido. Árvore de processos encerrada.";
                }
                else
                {
                    log.Status = ExecutionStatus.Cancelled;
                    log.ErrorMessage = "Execução cancelada pelo usuário. Árvore de processos encerrada.";
                }
            }
            else
            {
                log.Status = process.ExitCode == 0 ? ExecutionStatus.Success : ExecutionStatus.Error;
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Erro inesperado executando script {Id}.", task.Id);
            Fail(log, $"Erro interno: {ex.Message}");
        }
        finally
        {
            sw.Stop();
            log.FinishedAtUtc = DateTime.UtcNow;
            log.DurationMs = sw.ElapsedMilliseconds;
        }
    }

    private async Task PumpAsync(StreamReader reader, BoundedTextBuffer buffer, int taskId, long executionId, bool isError)
    {
        var chunk = new char[4096];
        try
        {
            int read;
            while ((read = await reader.ReadAsync(chunk.AsMemory()).ConfigureAwait(false)) > 0)
            {
                buffer.Append(chunk.AsSpan(0, read));
                if (OutputReceived is not null)
                    Raise(OutputReceived, new OutputChunk(taskId, executionId, new string(chunk, 0, read), isError));
            }
        }
        catch (Exception ex) when (ex is ObjectDisposedException or IOException or InvalidOperationException)
        {
            // Pipe fechado/descartado após timeout de drenagem: fim esperado.
        }
    }

    private void KillTree(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            logger.LogWarning(ex, "Falha ao encerrar árvore de processos (PID {Pid}).", SafePid(process));
        }
    }

    private static int SafePid(Process p)
    {
        try { return p.Id; } catch { return -1; }
    }

    private static void Fail(ExecutionLog log, string message)
    {
        log.Status = ExecutionStatus.Error;
        log.ErrorMessage = message;
    }

    private async Task PersistResultAsync(ExecutionLog log)
    {
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(CancellationToken.None);
            db.ExecutionLogs.Attach(log);
            db.Entry(log).State = EntityState.Modified;
            await db.SaveChangesAsync(CancellationToken.None);

            await db.ScriptTasks.Where(x => x.Id == log.ScriptTaskId).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.LastStatus, log.Status)
                .SetProperty(x => x.LastRunAtUtc, log.StartedAtUtc)
                .SetProperty(x => x.LastDurationMs, log.DurationMs)
                .SetProperty(x => x.LastExitCode, log.ExitCode), CancellationToken.None);

            // Retenção: mantém os N logs mais recentes do script.
            var cutoff = await db.ExecutionLogs.Where(x => x.ScriptTaskId == log.ScriptTaskId)
                .OrderByDescending(x => x.Id).Skip(options.KeepLogsPerTask).Select(x => x.Id)
                .FirstOrDefaultAsync(CancellationToken.None);
            if (cutoff > 0)
                await db.ExecutionLogs.Where(x => x.ScriptTaskId == log.ScriptTaskId && x.Id <= cutoff)
                    .ExecuteDeleteAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            // Script pode ter sido excluído durante a execução; não propagar para o agendador.
            logger.LogError(ex, "Falha ao gravar resultado da execução {ExecId}.", log.Id);
        }
    }

    private static ExecutionLog Clone(ExecutionLog l) => new()
    {
        Id = l.Id, ScriptTaskId = l.ScriptTaskId, Trigger = l.Trigger, StartedAtUtc = l.StartedAtUtc,
        FinishedAtUtc = l.FinishedAtUtc, DurationMs = l.DurationMs, Status = l.Status, ExitCode = l.ExitCode,
        StdOut = l.StdOut, StdErr = l.StdErr, OutputTruncated = l.OutputTruncated,
        ErrorMessage = l.ErrorMessage, CommandLine = l.CommandLine,
    };

    private void Raise<T>(EventHandler<T>? handler, T args)
    {
        if (handler is null) return;
        // Um assinante com defeito não pode derrubar a execução.
        foreach (var d in handler.GetInvocationList())
        {
            try { ((EventHandler<T>)d)(this, args); }
            catch (Exception ex) { logger.LogError(ex, "Assinante de evento falhou."); }
        }
    }

    /// <summary>Encerra todas as execuções (chamado no shutdown do app).</summary>
    public void Dispose()
    {
        foreach (var s in _running.Values)
        {
            try { s.Cts.Cancel(); } catch (ObjectDisposedException) { }
        }
    }
}
