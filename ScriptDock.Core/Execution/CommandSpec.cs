namespace ScriptDock.Core.Execution;

/// <summary>
/// Comando pronto para o <c>Process</c>. Use <see cref="ArgumentList"/> sempre que possível;
/// <see cref="RawArguments"/> existe só para cmd.exe, que não segue as regras de parsing do MSVC.
/// </summary>
public sealed record CommandSpec(
    string FileName,
    IReadOnlyList<string> ArgumentList,
    string? RawArguments,
    string WorkingDirectory)
{
    public string Display =>
        RawArguments is not null
            ? $"{FileName} {RawArguments}"
            : string.Join(' ', new[] { FileName }.Concat(ArgumentList).Select(Quote));

    private static string Quote(string a) =>
        a.Length == 0 || a.Any(char.IsWhiteSpace) ? $"\"{a}\"" : a;
}
