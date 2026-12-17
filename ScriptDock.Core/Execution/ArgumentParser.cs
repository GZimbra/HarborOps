using System.Text;

namespace ScriptDock.Core.Execution;

/// <summary>
/// Quebra uma string de argumentos em tokens usando as regras do runtime MSVC/CommandLineToArgvW:
/// espaço separa, aspas duplas agrupam, <c>\"</c> é aspas literal, <c>""</c> dentro de aspas é aspas literal.
/// O resultado vai para <c>ProcessStartInfo.ArgumentList</c>: nenhum shell interpreta o conteúdo.
/// </summary>
public static class ArgumentParser
{
    public static IReadOnlyList<string> Split(string? arguments)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(arguments)) return result;

        var current = new StringBuilder();
        var inQuotes = false;
        var hasToken = false; // distingue "" (token vazio) de nada
        var i = 0;
        var s = arguments;

        while (i < s.Length)
        {
            var c = s[i];

            if (c == '\\')
            {
                var start = i;
                while (i < s.Length && s[i] == '\\') i++;
                var count = i - start;
                if (i < s.Length && s[i] == '"')
                {
                    // 2n barras + aspas => n barras e a aspa é delimitador; 2n+1 => n barras e aspa literal.
                    current.Append('\\', count / 2);
                    if (count % 2 == 1)
                    {
                        current.Append('"');
                        i++;
                    }
                }
                else
                {
                    current.Append('\\', count);
                }
                hasToken = true;
                continue;
            }

            if (c == '"')
            {
                if (inQuotes && i + 1 < s.Length && s[i + 1] == '"')
                {
                    current.Append('"');
                    i += 2;
                    continue;
                }
                inQuotes = !inQuotes;
                hasToken = true;
                i++;
                continue;
            }

            if (!inQuotes && char.IsWhiteSpace(c))
            {
                if (hasToken)
                {
                    result.Add(current.ToString());
                    current.Clear();
                    hasToken = false;
                }
                i++;
                continue;
            }

            current.Append(c);
            hasToken = true;
            i++;
        }

        if (hasToken) result.Add(current.ToString());
        return result;
    }
}
