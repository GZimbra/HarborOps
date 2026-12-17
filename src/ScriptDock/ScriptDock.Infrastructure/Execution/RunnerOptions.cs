namespace ScriptDock.Infrastructure.Execution;

public sealed class RunnerOptions
{
    /// <summary>Máximo de caracteres guardados por stream (stdout e stderr separadamente).</summary>
    public int MaxOutputChars { get; set; } = 1_000_000;

    /// <summary>Quantos logs manter por script; os mais antigos são removidos após cada execução.</summary>
    public int KeepLogsPerTask { get; set; } = 200;

    /// <summary>Espera pelos pipes após o processo sair/ser morto, antes de abandonar a leitura.</summary>
    public TimeSpan PipeDrainTimeout { get; set; } = TimeSpan.FromSeconds(5);
}
