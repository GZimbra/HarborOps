namespace HarborOps.Core.Models;

/// <summary>Snapshot de uma tarefa existente no Agendador de Tarefas do Windows.</summary>
public sealed class WindowsScheduledTaskInfo
{
    public string Path { get; init; } = string.Empty;
    public string Folder { get; init; } = @"\";
    public string Name { get; init; } = string.Empty;
    public string? Description { get; init; }
    public string Command { get; init; } = string.Empty;
    public string? Arguments { get; init; }
    public string? WorkingDirectory { get; init; }
    public bool Enabled { get; init; }

    /// <summary>TASK_STATE do Windows: 1=Disabled, 2=Queued, 3=Ready, 4=Running.</summary>
    public int State { get; init; }

    public DateTime? LastRunAtUtc { get; init; }
    public DateTime? NextRunAtUtc { get; init; }

    /// <summary>Código retornado pela última execução no Windows (0 = sucesso; 0x41301 = executando; 0x41303 = nunca executou).</summary>
    public int LastTaskResult { get; init; }

    public string Xml { get; init; } = string.Empty;

    public bool IsRunning => State == 4 || LastTaskResult == 0x00041301;
}
