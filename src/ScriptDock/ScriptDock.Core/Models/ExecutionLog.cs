namespace ScriptDock.Core.Models;

/// <summary>Registro de uma execução: tempos, status, código de saída e saída do console.</summary>
public class ExecutionLog
{
    public long Id { get; set; }

    public int ScriptTaskId { get; set; }
    public ScriptTask? ScriptTask { get; set; }

    public ExecutionTrigger Trigger { get; set; }

    public DateTime StartedAtUtc { get; set; }
    public DateTime? FinishedAtUtc { get; set; }
    public long? DurationMs { get; set; }

    public ExecutionStatus Status { get; set; } = ExecutionStatus.Running;

    /// <summary>Nulo quando o processo não chegou a iniciar ou foi morto antes de reportar.</summary>
    public int? ExitCode { get; set; }

    public string StdOut { get; set; } = string.Empty;
    public string StdErr { get; set; } = string.Empty;

    /// <summary>Verdadeiro se stdout/stderr excederam o limite e o meio foi descartado.</summary>
    public bool OutputTruncated { get; set; }

    /// <summary>Falha do próprio ScriptDock (arquivo inexistente, interpretador não encontrado, timeout...).</summary>
    public string? ErrorMessage { get; set; }

    /// <summary>Linha de comando efetiva, apenas para diagnóstico.</summary>
    public string? CommandLine { get; set; }
}
