using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Quartz;
using ScriptDock.Core.Abstractions;
using ScriptDock.Infrastructure.Data;
using ScriptDock.Infrastructure.Execution;
using ScriptDock.Infrastructure.Scheduling;

namespace ScriptDock.Infrastructure;

public static class ServiceCollectionExtensions
{
    /// <summary>Registra banco, runner e agendador. A UI depende apenas das interfaces do Core.</summary>
    public static IServiceCollection AddScriptDockInfrastructure(this IServiceCollection services, string databasePath)
    {
        // Factory, não DbContext scoped: runner, jobs Quartz e UI acessam o banco em threads diferentes.
        services.AddDbContextFactory<ScriptDockDbContext>(o =>
            o.UseSqlite($"Data Source={databasePath};Foreign Keys=True"));

        services.AddSingleton<IScriptTaskRepository, ScriptTaskRepository>();
        services.AddSingleton(new RunnerOptions());
        services.AddSingleton<ScriptRunnerService>();
        services.AddSingleton<IScriptRunner>(sp => sp.GetRequiredService<ScriptRunnerService>());
        services.AddSingleton<QuartzSchedulerService>();
        services.AddSingleton<ISchedulerService>(sp => sp.GetRequiredService<QuartzSchedulerService>());

        services.AddQuartz(q =>
        {
            q.SchedulerName = "ScriptDock";
            // Teto de execuções agendadas simultâneas (manuais não contam).
            q.UseDefaultThreadPool(tp => tp.MaxConcurrency = 8);
            q.MisfireThreshold = TimeSpan.FromSeconds(60);
        });
        services.AddQuartzHostedService(o =>
        {
            // No shutdown, sinaliza cancelamento aos jobs: o runner mata as árvores de processos.
            o.WaitForJobsToComplete = false;
        });
        services.AddTransient<ScriptJob>();

        return services;
    }
}
