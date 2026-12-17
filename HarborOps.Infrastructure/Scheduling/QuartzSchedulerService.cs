using Microsoft.Extensions.Logging;
using Quartz;
using HarborOps.Core.Abstractions;
using HarborOps.Core.Models;

namespace HarborOps.Infrastructure.Scheduling;

/// <summary>
/// Mantém os gatilhos do Quartz (RAMJobStore) e do Agendador de Tarefas do Windows sincronizados com o SQLite.
/// O banco é a fonte da verdade: no startup todos os scripts ativos são reagendados.
/// Quando um script está marcado com <see cref="ScriptTask.SyncWithWindowsTaskScheduler"/>, o Agendador
/// de Tarefas do Windows assume o disparo (evitando execução duplicada com o Quartz).
/// </summary>
public sealed class QuartzSchedulerService(
    ISchedulerFactory schedulerFactory,
    IScriptTaskRepository repository,
    IWindowsTaskSchedulerService windowsTaskScheduler,
    ILogger<QuartzSchedulerService> logger) : ISchedulerService
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public event EventHandler<int>? NextRunChanged;

    private static JobKey JobKeyFor(int taskId) => new($"script-{taskId}", "scripts");

    public async Task ScheduleAllAsync(CancellationToken cancellationToken = default)
    {
        await windowsTaskScheduler.EnsureFolderExistsAsync(cancellationToken);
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
            if (task is null)
            {
                await windowsTaskScheduler.RemoveAsync(scriptTaskId, cancellationToken);
                return;
            }

            // Tarefa pré-existente vinculada do Agendador de Tarefas do Windows:
            // não sobrescrevemos nem criamos duplicata no Quartz ou em \HarborOps.
            if (!string.IsNullOrWhiteSpace(task.ExternalWindowsTaskPath))
            {
                if (windowsTaskScheduler.IsSupported)
                {
                    var current = await windowsTaskScheduler.GetExistingTaskAsync(task.ExternalWindowsTaskPath, cancellationToken);
                    if (current is not null && current.Enabled != task.IsEnabled)
                    {
                        await windowsTaskScheduler.SetExternalTaskEnabledAsync(task.ExternalWindowsTaskPath, task.IsEnabled, cancellationToken);
                        current = await windowsTaskScheduler.GetExistingTaskAsync(task.ExternalWindowsTaskPath, cancellationToken);
                    }
                    await repository.SetNextRunAsync(scriptTaskId, current?.NextRunAtUtc, cancellationToken);
                }
                NextRunChanged?.Invoke(this, scriptTaskId);
                return;
            }

            await windowsTaskScheduler.SyncAsync(task, cancellationToken);

            DateTimeOffset? next = null;
            if (task.IsEnabled && task.ScheduleType != ScheduleType.None)
            {
                if (task.SyncWithWindowsTaskScheduler && windowsTaskScheduler.IsSupported)
                {
                    // O disparo fica sob responsabilidade do Agendador de Tarefas do Windows;
                    // calculamos apenas a próxima execução para exibir na grade do HarborOps.
                    var preview = TriggerFactory.PreviewNextRuns(task, 1);
                    if (preview.Count > 0) next = preview[0];
                }
                else if (TriggerFactory.TryCreate(task, DateTimeOffset.UtcNow, TimeZoneInfo.Local, out var trigger, out var error)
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
            await windowsTaskScheduler.RemoveAsync(scriptTaskId, cancellationToken);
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
