using HarborOps.Core.Models;

namespace HarborOps.Core.Abstractions;

/// <summary>Acesso a dados. Cada método abre seu próprio DbContext: seguro para chamadas concorrentes.</summary>
public interface IScriptTaskRepository
{
    Task<List<ScriptTask>> GetAllAsync(CancellationToken ct = default);
    Task<ScriptTask?> GetAsync(int id, CancellationToken ct = default);
    Task<ScriptTask> AddAsync(ScriptTask task, CancellationToken ct = default);
    Task UpdateAsync(ScriptTask task, CancellationToken ct = default);
    Task DeleteAsync(int id, CancellationToken ct = default);
    Task SetEnabledAsync(int id, bool enabled, CancellationToken ct = default);
    Task SetNextRunAsync(int id, DateTime? nextRunUtc, CancellationToken ct = default);
    Task SyncExternalRunStateAsync(
        int id,
        bool isEnabled,
        ExecutionStatus lastStatus,
        DateTime? lastRunAtUtc,
        int? lastExitCode,
        DateTime? nextRunAtUtc,
        ExecutionLog? newExternalLog,
        CancellationToken ct = default);

    /// <summary>Logs de um script, mais recentes primeiro, sem stdout/stderr (leve para listas).</summary>
    Task<List<ExecutionLog>> GetExecutionSummariesAsync(int scriptTaskId, int take = 200, CancellationToken ct = default);

    /// <summary>Log completo, com saída do console.</summary>
    Task<ExecutionLog?> GetExecutionAsync(long executionId, CancellationToken ct = default);
}
