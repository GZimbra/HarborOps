using ScriptDock.Core.Models;

namespace ScriptDock.Core.Abstractions;

public interface ISchedulerService
{
    /// <summary>Próxima execução de um script mudou (reagendado, executado, pausado).</summary>
    event EventHandler<int>? NextRunChanged;

    /// <summary>Carrega todos os scripts ativos do banco e registra seus gatilhos.</summary>
    Task ScheduleAllAsync(CancellationToken cancellationToken = default);

    /// <summary>(Re)registra o gatilho de um script de acordo com sua configuração atual.</summary>
    Task RescheduleAsync(int scriptTaskId, CancellationToken cancellationToken = default);

    /// <summary>Remove o gatilho (script excluído ou pausado).</summary>
    Task UnscheduleAsync(int scriptTaskId, CancellationToken cancellationToken = default);
}
