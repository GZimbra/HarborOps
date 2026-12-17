using Microsoft.Extensions.Logging;
using Quartz;
using ScriptDock.Core.Abstractions;
using ScriptDock.Core.Models;

namespace ScriptDock.Infrastructure.Scheduling;

/// <summary>
/// Mantém os gatilhos do Quartz (RAMJobStore) sincronizados com o SQLite.
/// O banco é a fonte da verdade: no startup todos os scripts ativos são reagendados.
/// </summary>
public sealed class QuartzSchedulerService(
    ISchedulerFactory schedulerFactory,
    IScriptTaskRepository repository,
    ILogger<QuartzSchedulerService> logger) : ISchedulerService
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public event EventHandler<int>? NextRunChanged;

    private static JobKey JobKeyFor(int taskId) => new($"script-{taskId}", "scripts");

    public async Task ScheduleAllAsync(CancellationToken cancellationToken = default)
    {
        foreach (var task in await repository.GetAllAsync(cancellationToken))
            await RescheduleAsync(task.Id, cancellationToken);
    }

    public async Task RescheduleAsync(int scriptTaskId, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var scheduler = await schedulerFactory.GetScheduler(cancellationToken);
            await scheduler.DeleteJob(JobKeyFor(scriptTaskId), cancellationToken);

            var task = await repository.GetAsync(scriptTaskId, cancellationToken);
            if (task is null) return;

            DateTimeOffset? next = null;
            if (task.IsEnabled && task.ScheduleType != ScheduleType.None)
            {
                if (TriggerFactory.TryCreate(task, DateTimeOffset.UtcNow, TimeZoneInfo.Local, out var trigger, out var error)
                    && trigger is not null)
                {
                    var job = JobBuilder.Create<ScriptJob>()
                        .WithIdentity(JobKeyFor(scriptTaskId))
                        .UsingJobData(ScriptJob.TaskIdKey, scriptTaskId)
                        .Build();
                    next = await scheduler.ScheduleJob(job, trigger, cancellationToken);
                }
                else if (error is not null)
                {
                    logger.LogWarning("Script {Id} não agendado: {Error}", scriptTaskId, error);
                }
            }

            await repository.SetNextRunAsync(scriptTaskId, next?.UtcDateTime, cancellationToken);
            NextRunChanged?.Invoke(this, scriptTaskId);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task UnscheduleAsync(int scriptTaskId, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var scheduler = await schedulerFactory.GetScheduler(cancellationToken);
            await scheduler.DeleteJob(JobKeyFor(scriptTaskId), cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
        try
        {
            await repository.SetNextRunAsync(scriptTaskId, null, cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "SetNextRun após unschedule falhou (script excluído?).");
        }
        NextRunChanged?.Invoke(this, scriptTaskId);
    }

    internal async Task UpdateNextRunAsync(int scriptTaskId, DateTimeOffset? next)
    {
        try
        {
            await repository.SetNextRunAsync(scriptTaskId, next?.UtcDateTime);
            NextRunChanged?.Invoke(this, scriptTaskId);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Falha ao gravar próxima execução do script {Id}.", scriptTaskId);
        }
    }
}
