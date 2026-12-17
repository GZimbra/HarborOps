using System.Text.RegularExpressions;

namespace ScriptDock.Core.Scheduling;

/// <summary>
/// Converte cron Unix (5 campos: min hora dia mês dia-da-semana) para o formato Quartz
/// (seg min hora dia mês dia-da-semana). Expressões com 6/7 campos são tratadas como Quartz nativo.
/// Diferenças tratadas: campo de segundos, '?' obrigatório em dia-do-mês ou dia-da-semana,
/// e numeração do dia da semana (Unix 0-6 com 0/7=domingo; Quartz 1-7 com 1=domingo).
/// </summary>
public static partial class CronConverter
{
    public static string ToQuartz(string expression)
    {
        if (string.IsNullOrWhiteSpace(expression))
            throw new FormatException("Expressão cron vazia.");

        var fields = expression.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length is 6 or 7) return string.Join(' ', fields);
        if (fields.Length != 5)
            throw new FormatException("Cron deve ter 5 campos (min hora dia mês dia-semana) ou 6/7 (Quartz).");

        var (min, hour, dom, mon, dow) = (fields[0], fields[1], fields[2], fields[3], fields[4]);

        var domAny = dom is "*" or "?";
        var dowAny = dow is "*" or "?";

        if (dowAny)
        {
            dow = "?";
            if (dom == "?") dom = "*";
        }
        else
        {
            if (!domAny)
                throw new FormatException("Quartz não suporta dia do mês e dia da semana ao mesmo tempo. Use '*' em um deles.");
            dom = "?";
            dow = ConvertDayOfWeek(dow);
        }

        return $"0 {min} {hour} {dom} {mon} {dow}";
    }

    private static string ConvertDayOfWeek(string field) =>
        string.Join(',', field.Split(',').Select(ConvertDowPart));

    private static string ConvertDowPart(string part)
    {
        // base[/passo] — o passo não é deslocado.
        var slash = part.IndexOf('/');
        var basePart = slash >= 0 ? part[..slash] : part;
        var step = slash >= 0 ? part[slash..] : string.Empty;

        // Desloca apenas o(s) número(s) do início de cada lado de um intervalo e antes de L/#.
        var converted = DowNumber().Replace(basePart, m =>
        {
            var n = int.Parse(m.Value);
            if (n is < 0 or > 7) throw new FormatException($"Dia da semana inválido: {n}.");
            return (n == 7 ? 1 : n + 1).ToString();
        });
        return converted + step;
    }

    // Número no início ou após '-', não precedido por '#'.
    [GeneratedRegex(@"(?<=^|-)\d+")]
    private static partial Regex DowNumber();
}
