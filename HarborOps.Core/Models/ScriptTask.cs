namespace HarborOps.Core.Models;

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

    /// <summary>
    /// Quando verdadeiro, o agendamento é registrado no Agendador de Tarefas do Windows
    /// (\HarborOps\Script_{Id}), permitindo disparo mesmo com o HarborOps fechado.
    /// </summary>
    public bool SyncWithWindowsTaskScheduler { get; set; }

    /// <summary>
    /// Caminho de uma tarefa pré-existente do Agendador de Tarefas do Windows (ex.: \Consolidar mon)
    /// vinculada/importada para monitoramento e notificação de erros no HarborOps.
    /// </summary>
    public string? ExternalWindowsTaskPath { get; set; }

    // ---- Notificações por e-mail -------------------------------------------

    /// <summary>Quando verdadeiro (e alertas por e-mail estiverem ativos nas configurações), envia e-mail ao falhar.</summary>
    public bool NotifyByEmailOnError { get; set; } = true;

    /// <summary>Destinatário(s) específicos para esta automação (opcional; vazio usa o padrão das configurações).</summary>
    public string? EmailRecipientsOverride { get; set; }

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
