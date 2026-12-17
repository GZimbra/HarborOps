using HarborOps.Core.Models;

namespace HarborOps.Core.Abstractions;

/// <summary>
/// Sincroniza scripts agendados do HarborOps com o Agendador de Tarefas do Windows
/// (pasta \HarborOps), permitindo que executem mesmo com o aplicativo fechado.
/// </summary>
public interface IWindowsTaskSchedulerService
{
    /// <summary>Verdadeiro no Windows; falso em outros sistemas operacionais.</summary>
    bool IsSupported { get; }

    /// <summary>Nome completo da tarefa no Agendador de Tarefas do Windows (ex.: \HarborOps\Script_1).</summary>
    string GetTaskName(int scriptTaskId);

    /// <summary>
    /// Valida se a configuração de agendamento do script pode ser representada no Agendador de Tarefas do Windows.
    /// Retorna nulo se compatível, ou a mensagem explicativa em PT-BR caso contrário.
    /// </summary>
    string? ValidateCompatibility(ScriptTask task);

    /// <summary>Garante que a pasta \HarborOps exista no Agendador de Tarefas do Windows.</summary>
    Task EnsureFolderExistsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Cria ou atualiza a tarefa no Agendador de Tarefas do Windows quando a sincronização e o agendamento
    /// estiverem ativos; caso contrário, remove a tarefa se ela existir.
    /// </summary>
    Task SyncAsync(ScriptTask task, CancellationToken cancellationToken = default);

    /// <summary>Remove a tarefa do Agendador de Tarefas do Windows, se existir.</summary>
    Task RemoveAsync(int scriptTaskId, CancellationToken cancellationToken = default);

    /// <summary>Verifica se a tarefa existe atualmente no Agendador de Tarefas do Windows.</summary>
    Task<bool> ExistsAsync(int scriptTaskId, CancellationToken cancellationToken = default);

    /// <summary>Lista tarefas já existentes no Agendador de Tarefas do Windows para importação/vínculo.</summary>
    Task<IReadOnlyList<WindowsScheduledTaskInfo>> ListExistingTasksAsync(
        bool includeMicrosoftFolder = false,
        CancellationToken cancellationToken = default);

    /// <summary>Consulta o estado atual de uma tarefa existente pelo caminho completo (ex.: \Consolidar mon).</summary>
    Task<WindowsScheduledTaskInfo?> GetExistingTaskAsync(
        string taskPath,
        CancellationToken cancellationToken = default);

    /// <summary>Ativa ou desativa uma tarefa existente do Agendador de Tarefas do Windows.</summary>
    Task SetExternalTaskEnabledAsync(
        string taskPath,
        bool enabled,
        CancellationToken cancellationToken = default);
}
