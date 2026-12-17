using ScriptDock.Core.Models;

namespace ScriptDock.Core.Abstractions;

public sealed record OutputChunk(int ScriptTaskId, long ExecutionId, string Text, bool IsError);

public sealed record ExecutionEvent(int ScriptTaskId, ExecutionLog Log);

/// <summary>Motor de execução. Thread-safe; eventos disparam fora da thread de UI.</summary>
public interface IScriptRunner
{
    /// <summary>Execução iniciada (log já persistido com status Running).</summary>
    event EventHandler<ExecutionEvent>? ExecutionStarted;

    /// <summary>Execução finalizada (log já persistido com status final).</summary>
    event EventHandler<ExecutionEvent>? ExecutionFinished;

    /// <summary>Trecho de stdout/stderr recebido, para visualização ao vivo.</summary>
    event EventHandler<OutputChunk>? OutputReceived;

    bool IsRunning(int scriptTaskId);

    IReadOnlyCollection<int> RunningTaskIds { get; }

    /// <summary>
    /// Executa o script. Retorna nulo se ele já estiver em execução (sem sobreposição por script).
    /// </summary>
    Task<ExecutionLog?> RunAsync(int scriptTaskId, ExecutionTrigger trigger, CancellationToken cancellationToken = default);

    /// <summary>Saída acumulada da execução em andamento, ou nulo se o script não está rodando.</summary>
    (long ExecutionId, string StdOut, string StdErr)? GetLiveOutput(int scriptTaskId);

    /// <summary>Cancela a execução em andamento, encerrando a árvore de processos.</summary>
    bool Cancel(int scriptTaskId);
}
