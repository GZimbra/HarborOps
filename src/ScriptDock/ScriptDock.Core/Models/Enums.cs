namespace ScriptDock.Core.Models;

/// <summary>Como o arquivo do script é executado.</summary>
public enum InterpreterType
{
    /// <summary>Inferido pela extensão (.py, .ps1, .bat/.cmd, .exe).</summary>
    Auto = 0,
    /// <summary>Executável chamado diretamente (.exe, .com ou binário).</summary>
    Direct = 1,
    Python = 2,
    /// <summary>Windows PowerShell 5.1 (powershell.exe).</summary>
    PowerShell = 3,
    /// <summary>PowerShell 7+ (pwsh.exe).</summary>
    Pwsh = 4,
    Cmd = 5,
    /// <summary>Executável informado em <see cref="ScriptTask.CustomInterpreterPath"/>.</summary>
    Custom = 6,
}

public enum ScheduleType
{
    /// <summary>Somente execução manual.</summary>
    None = 0,
    /// <summary>Uma vez, em <see cref="ScriptTask.RunAtUtc"/>.</summary>
    Once = 1,
    /// <summary>Todo dia em <see cref="ScriptTask.TimeOfDay"/>.</summary>
    Daily = 2,
    /// <summary>Nos dias de <see cref="ScriptTask.DaysOfWeek"/> em <see cref="ScriptTask.TimeOfDay"/>.</summary>
    Weekly = 3,
    /// <summary>A cada <see cref="ScriptTask.IntervalMinutes"/> minutos.</summary>
    Interval = 4,
    /// <summary>Expressão cron (5 campos Unix ou 6/7 campos Quartz).</summary>
    Cron = 5,
}

/// <summary>Dias da semana como flags para persistir em uma única coluna.</summary>
[Flags]
public enum WeekDays
{
    None = 0,
    Sunday = 1 << 0,
    Monday = 1 << 1,
    Tuesday = 1 << 2,
    Wednesday = 1 << 3,
    Thursday = 1 << 4,
    Friday = 1 << 5,
    Saturday = 1 << 6,
    WorkDays = Monday | Tuesday | Wednesday | Thursday | Friday,
    All = WorkDays | Saturday | Sunday,
}

/// <summary>Resultado persistido de uma execução.</summary>
public enum ExecutionStatus
{
    None = 0,
    Running = 1,
    Success = 2,
    Error = 3,
    Timeout = 4,
    Cancelled = 5,
}

public enum ExecutionTrigger
{
    Manual = 0,
    Scheduled = 1,
}

/// <summary>Status exibido na UI, derivado de <see cref="ScriptTask"/>.</summary>
public enum DisplayStatus
{
    Aguardando,
    Executando,
    Sucesso,
    Erro,
    Pausado,
}
