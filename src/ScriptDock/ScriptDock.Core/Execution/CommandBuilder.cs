using ScriptDock.Core.Models;

namespace ScriptDock.Core.Execution;

/// <summary>Monta o <see cref="CommandSpec"/> a partir de um <see cref="ScriptTask"/>. Puro e testável.</summary>
public static class CommandBuilder
{
    /// <summary>
    /// Caracteres que o cmd.exe interpreta mesmo dentro de argumentos (encadeamento, redirecionamento,
    /// escape, expansão de variáveis). Recusados para evitar injeção via .bat/.cmd (classe "BatBadBut").
    /// </summary>
    private static readonly char[] CmdMetaChars = ['&', '|', '<', '>', '^', '%', '!', '"', '\r', '\n', '(', ')'];

    public static InterpreterType Resolve(ScriptTask task)
    {
        if (task.Interpreter != InterpreterType.Auto) return task.Interpreter;

        return Path.GetExtension(task.FilePath).ToLowerInvariant() switch
        {
            ".py" or ".pyw" => InterpreterType.Python,
            ".ps1" => InterpreterType.PowerShell,
            ".bat" or ".cmd" => InterpreterType.Cmd,
            _ => InterpreterType.Direct, // .exe, .com, binários e scripts com shebang (Linux)
        };
    }

    public static CommandSpec Build(ScriptTask task)
    {
        if (string.IsNullOrWhiteSpace(task.FilePath))
            throw new ArgumentException("Caminho do script não informado.");

        var file = task.FilePath.Trim();
        var args = ArgumentParser.Split(task.Arguments);
        var workDir = !string.IsNullOrWhiteSpace(task.WorkingDirectory)
            ? task.WorkingDirectory!
            : Path.GetDirectoryName(Path.GetFullPath(file)) ?? Environment.CurrentDirectory;

        var custom = string.IsNullOrWhiteSpace(task.CustomInterpreterPath) ? null : task.CustomInterpreterPath!.Trim();
        var interpreter = Resolve(task);

        switch (interpreter)
        {
            case InterpreterType.Direct:
                return new CommandSpec(file, args, null, workDir);

            case InterpreterType.Python:
                // -u: stdout/stderr sem buffer, para o log em tempo real refletir a execução.
                return new CommandSpec(custom ?? "python", ["-u", file, .. args], null, workDir);

            case InterpreterType.PowerShell:
            case InterpreterType.Pwsh:
                var ps = custom ?? (interpreter == InterpreterType.Pwsh ? "pwsh" : "powershell");
                // -File: argumentos após o arquivo chegam como strings literais, sem avaliação de expressões.
                return new CommandSpec(ps,
                    ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", file, .. args],
                    null, workDir);

            case InterpreterType.Cmd:
                return BuildCmd(custom ?? "cmd.exe", file, args, workDir);

            case InterpreterType.Custom:
                if (custom is null)
                    throw new ArgumentException("Interpretador personalizado exige o caminho do executável.");
                return new CommandSpec(custom, [file, .. args], null, workDir);

            default:
                throw new ArgumentOutOfRangeException(nameof(task), interpreter, "Interpretador não suportado.");
        }
    }

    /// <summary>
    /// cmd.exe não usa as regras de aspas do MSVC, então ArgumentList não protege nada aqui.
    /// Montamos <c>/d /s /c ""arquivo" "arg 1" arg2"</c> e recusamos metacaracteres do cmd.
    /// </summary>
    private static CommandSpec BuildCmd(string cmd, string file, IReadOnlyList<string> args, string workDir)
    {
        if (file.IndexOfAny(['%', '"', '\r', '\n']) >= 0)
            throw new ArgumentException("Caminho de .bat/.cmd não pode conter % ou aspas.");

        foreach (var a in args)
        {
            if (a.IndexOfAny(CmdMetaChars) >= 0)
                throw new ArgumentException(
                    $"Argumento '{a}' contém caractere especial do cmd ({string.Join(' ', CmdMetaChars.Where(c => !char.IsControl(c)))}). " +
                    "Recusado para evitar injeção de comandos.");
        }

        var quoted = args.Select(a => a.Length == 0 || a.Any(char.IsWhiteSpace) ? $"\"{a}\"" : a);
        // /d: ignora AutoRun do registro; /s: remove apenas as aspas externas; /c: executa e sai.
        var raw = $"/d /s /c \"\"{file}\"{(args.Count > 0 ? " " + string.Join(' ', quoted) : string.Empty)}\"";
        return new CommandSpec(cmd, [], raw, workDir);
    }
}
