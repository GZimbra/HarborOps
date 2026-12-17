using Quartz;
using ScriptDock.Core.Abstractions;
using ScriptDock.Core.Models;

namespace ScriptDock.Infrastructure.Scheduling;

/// <summary>
/// Job Quartz que dispara um script. Uma instância de job por script (JobKey = id);
/// <see cref="DisallowConcurrentExecutionAttribute"/> impede sobreposição de disparos agendados,
/// e o runner impede sobreposição com execuções manuais.
/// </summary>
[DisallowConcurrentExecution]
public sealed class ScriptJob(IScriptRunner runner, QuartzSchedulerService scheduler) : IJob
{
    public const string TaskIdKey = "taskId";

    public async Task Execute(IJobExecutionContext context)
    {
        var taskId = context.MergedJobDataMap.GetInt(TaskIdKey);
        try
        {
            await runner.RunAsync(taskId, ExecutionTrigger.Scheduled, context.CancellationToken);
        }
        finally
        {
            // Próximo disparo já é conhecido; persiste para a grade.
            await scheduler.UpdateNextRunAsync(taskId, context.Trigger.GetNextFireTimeUtc());
        }
    }
}
