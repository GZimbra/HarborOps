namespace ScriptDock.Core.Models;

/// <summary>Script cadastrado na doca, com sua configuração de execução e agendamento.</summary>
public class ScriptTask
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }

    /// <summary>Caminho absoluto do arquivo (.py, .ps1, .bat, .exe...).</summary>
    public string FilePath { get; set; } = string.Empty;

    /// <summary>
    /// Argumentos em texto livre. São quebrados em tokens (regras do Windows: aspas duplas agrupam)
    /// e passados via <c>ProcessStartInfo.ArgumentList</c>, nunca concatenados em linha de comando.
    /// </summary>
    public string? Arguments { get; set; }

    public InterpreterType Interpreter { get; set; } = InterpreterType.Auto;

    /// <summary>Executável do interpretador quando <see cref="Interpreter"/> = Custom, ou override do padrão (ex.: C:\Python312\python.exe).</summary>
    public string? CustomInterpreterPath { get; set; }

    /// <summary>Diretório de trabalho. Nulo = pasta do arquivo.</summary>
    public string? WorkingDirectory { get; set; }

    /// <summary>Tempo máximo de execução. 0 = sem limite. Ao estourar, a árvore de processos é encerrada.</summary>
    public int TimeoutSeconds { get; set; } = 3600;

    // ---- Agendamento -------------------------------------------------------

    public ScheduleType ScheduleType { get; set; } = ScheduleType.None;

    /// <summary>Data/hora única (UTC) para <see cref="ScheduleType.Once"/>.</summary>
    public DateTime? RunAtUtc { get; set; }

    /// <summary>Horário local para Daily/Weekly.</summary>
    public TimeSpan? TimeOfDay { get; set; }

    public WeekDays DaysOfWeek { get; set; } = WeekDays.None;

    public int? IntervalMinutes { get; set; }

    public string? CronExpression { get; set; }

    /// <summary>Agendamento ativo. Falso = Pausado (o script continua executável manualmente).</summary>
    public bool IsEnabled { get; set; } = true;

    // ---- Estado (desnormalizado para a grade principal não precisar agregar logs) ----

    public ExecutionStatus LastStatus { get; set; } = ExecutionStatus.None;
    public DateTime? LastRunAtUtc { get; set; }
    public long? LastDurationMs { get; set; }
    public int? LastExitCode { get; set; }
    public DateTime? NextRunAtUtc { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;

    public List<ExecutionLog> Executions { get; set; } = [];

    /// <summary>Status para a UI. Prioridade: Executando &gt; Pausado &gt; Erro &gt; Sucesso &gt; Aguardando.</summary>
    public DisplayStatus GetDisplayStatus(bool isRunning)
    {
        if (isRunning) return DisplayStatus.Executando;
        if (!IsEnabled) return DisplayStatus.Pausado;
        return LastStatus switch
        {
            ExecutionStatus.Error or ExecutionStatus.Timeout => DisplayStatus.Erro,
            ExecutionStatus.Success => DisplayStatus.Sucesso,
            _ => DisplayStatus.Aguardando,
        };
    }
}
