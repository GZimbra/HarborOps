using Microsoft.EntityFrameworkCore;
using ScriptDock.Core.Models;

namespace ScriptDock.Infrastructure.Data;

public static class DatabaseInitializer
{
    /// <summary>
    /// Aplica migrations, liga WAL (leitura da UI não bloqueia gravação do runner)
    /// e corrige estado órfão: execuções marcadas Running de uma sessão que caiu.
    /// </summary>
    public static async Task InitializeAsync(ScriptDockDbContext db, CancellationToken ct = default)
    {
        await db.Database.MigrateAsync(ct);
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", ct);

        var now = DateTime.UtcNow;
        await db.ExecutionLogs.Where(x => x.Status == ExecutionStatus.Running)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, ExecutionStatus.Cancelled)
                .SetProperty(x => x.FinishedAtUtc, now)
                .SetProperty(x => x.ErrorMessage, "Interrompido: o ScriptDock foi encerrado durante a execução."), ct);

        await db.ScriptTasks.Where(x => x.LastStatus == ExecutionStatus.Running)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastStatus, ExecutionStatus.Cancelled), ct);
    }
}
