using Microsoft.EntityFrameworkCore;
using HarborOps.Core.Abstractions;
using HarborOps.Core.Models;

namespace HarborOps.Infrastructure.Data;

public sealed class ScriptTaskRepository(IDbContextFactory<HarborOpsDbContext> factory) : IScriptTaskRepository
{
    public async Task<List<ScriptTask>> GetAllAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.ScriptTasks.AsNoTracking().OrderBy(x => x.Name).ToListAsync(ct);
    }

    public async Task<ScriptTask?> GetAsync(int id, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.ScriptTasks.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
    }

    public async Task<ScriptTask> AddAsync(ScriptTask task, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        task.Id = 0;
        task.CreatedAtUtc = task.UpdatedAtUtc = DateTime.UtcNow;
        task.Executions = [];
        db.ScriptTasks.Add(task);
        await db.SaveChangesAsync(ct);
        return task;
    }

    /// <summary>Atualiza apenas a configuração; não sobrescreve o estado de execução gravado pelo runner.</summary>
    public async Task UpdateAsync(ScriptTask task, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var e = await db.ScriptTasks.FirstOrDefaultAsync(x => x.Id == task.Id, ct)
                ?? throw new InvalidOperationException($"Script {task.Id} não encontrado.");

        e.Name = task.Name;
        e.Description = task.Description;
        e.FilePath = task.FilePath;
        e.Arguments = task.Arguments;
        e.Interpreter = task.Interpreter;
        e.CustomInterpreterPath = task.CustomInterpreterPath;
        e.WorkingDirectory = task.WorkingDirectory;
        e.TimeoutSeconds = task.TimeoutSeconds;
        e.ScheduleType = task.ScheduleType;
        e.RunAtUtc = task.RunAtUtc;
        e.TimeOfDay = task.TimeOfDay;
        e.DaysOfWeek = task.DaysOfWeek;
        e.IntervalMinutes = task.IntervalMinutes;
        e.CronExpression = task.CronExpression;
        e.IsEnabled = task.IsEnabled;
        e.SyncWithWindowsTaskScheduler = task.SyncWithWindowsTaskScheduler;
        e.ExternalWindowsTaskPath = task.ExternalWindowsTaskPath;
        e.NotifyByEmailOnError = task.NotifyByEmailOnError;
        e.EmailRecipientsOverride = task.EmailRecipientsOverride;
        e.UpdatedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteAsync(int id, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        // Cascade remove os logs (FK ON DELETE CASCADE).
        await db.ScriptTasks.Where(x => x.Id == id).ExecuteDeleteAsync(ct);
    }

    public async Task SetEnabledAsync(int id, bool enabled, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await db.ScriptTasks.Where(x => x.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.IsEnabled, enabled)
            .SetProperty(x => x.UpdatedAtUtc, DateTime.UtcNow), ct);
    }

    public async Task SetNextRunAsync(int id, DateTime? nextRunUtc, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await db.ScriptTasks.Where(x => x.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.NextRunAtUtc, nextRunUtc), ct);
    }

    public async Task SyncExternalRunStateAsync(
        int id,
        bool isEnabled,
        ExecutionStatus lastStatus,
        DateTime? lastRunAtUtc,
        int? lastExitCode,
        DateTime? nextRunAtUtc,
        ExecutionLog? newExternalLog,
        CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await db.ScriptTasks.Where(x => x.Id == id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.IsEnabled, isEnabled)
                .SetProperty(x => x.LastStatus, lastStatus)
                .SetProperty(x => x.LastRunAtUtc, lastRunAtUtc)
                .SetProperty(x => x.LastExitCode, lastExitCode)
                .SetProperty(x => x.NextRunAtUtc, nextRunAtUtc), ct);

        if (newExternalLog is not null)
        {
            newExternalLog.ScriptTaskId = id;
            db.ExecutionLogs.Add(newExternalLog);
            await db.SaveChangesAsync(ct);
        }
    }

    public async Task<List<ExecutionLog>> GetExecutionSummariesAsync(int scriptTaskId, int take = 200, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        // Projeção sem StdOut/StdErr: a lista não deve carregar megabytes de texto.
        return await db.ExecutionLogs.AsNoTracking()
            .Where(x => x.ScriptTaskId == scriptTaskId)
            .OrderByDescending(x => x.Id)
            .Take(take)
            .Select(x => new ExecutionLog
            {
                Id = x.Id,
                ScriptTaskId = x.ScriptTaskId,
                Trigger = x.Trigger,
                StartedAtUtc = x.StartedAtUtc,
                FinishedAtUtc = x.FinishedAtUtc,
                DurationMs = x.DurationMs,
                Status = x.Status,
                ExitCode = x.ExitCode,
                OutputTruncated = x.OutputTruncated,
                ErrorMessage = x.ErrorMessage,
            })
            .ToListAsync(ct);
    }

    public async Task<ExecutionLog?> GetExecutionAsync(long executionId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.ExecutionLogs.AsNoTracking().FirstOrDefaultAsync(x => x.Id == executionId, ct);
    }
}
