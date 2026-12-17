using System.Globalization;
using System.Net;
using System.Net.Mail;
using System.Text;
using HarborOps.Core.Models;

namespace HarborOps.Core.Notifications;

public sealed record EmailMessageContent(string Subject, string HtmlBody, string PlainTextBody);

/// <summary>
/// Valida destinatários e monta o conteúdo dos e-mails de alerta de falha e de teste.
/// </summary>
public static class FailureEmailBuilder
{
    private const int MaxSnippetChars = 4000;
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    /// <summary>
    /// Resolve os destinatários efetivos: usa o override da automação se preenchido,
    /// caso contrário usa o destinatário padrão das configurações globais.
    /// </summary>
    public static string? ResolveRecipientsRaw(ScriptTask task, string? defaultRecipients) =>
        !string.IsNullOrWhiteSpace(task.EmailRecipientsOverride)
            ? task.EmailRecipientsOverride
            : defaultRecipients;

    /// <summary>
    /// Quebra uma lista de e-mails separados por vírgula, ponto e vírgula ou quebra de linha,
    /// removendo duplicados e validando o formato de cada endereço.
    /// </summary>
    public static (List<string> Valid, List<string> Invalid) ParseRecipients(string? raw)
    {
        var valid = new List<string>();
        var invalid = new List<string>();
        if (string.IsNullOrWhiteSpace(raw)) return (valid, invalid);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var parts = raw.Split([';', ',', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var part in parts)
        {
            if (MailAddress.TryCreate(part, out var parsed) && parsed.Address.Contains('.', StringComparison.Ordinal))
            {
                if (seen.Add(parsed.Address))
                    valid.Add(parsed.Address);
            }
            else
            {
                invalid.Add(part);
            }
        }
        return (valid, invalid);
    }

    public static EmailMessageContent BuildFailureEmail(
        ScriptTask task,
        ExecutionLog log,
        string machineName,
        string userName)
    {
        var isTimeout = log.Status == ExecutionStatus.Timeout;
        var statusLabel = isTimeout ? "Tempo limite excedido" : "Erro na execução";
        var exitCodeText = log.ExitCode?.ToString(PtBr) ?? "—";
        var startedLocal = log.StartedAtUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss", PtBr);
        var finishedLocal = (log.FinishedAtUtc ?? DateTime.UtcNow).ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss", PtBr);
        var durationText = FormatDuration(log.DurationMs);
        var triggerText = log.Trigger == ExecutionTrigger.Scheduled ? "Agendada" : "Manual";

        var subject = isTimeout
            ? $"[HarborOps] Tempo limite excedido: {task.Name}"
            : $"[HarborOps] Falha na automação: {task.Name} (código {exitCodeText})";

        var errorMessage = string.IsNullOrWhiteSpace(log.ErrorMessage) ? null : TrimTail(log.ErrorMessage.Trim(), MaxSnippetChars);
        var stdErr = string.IsNullOrWhiteSpace(log.StdErr) ? null : TrimTail(log.StdErr.Trim(), MaxSnippetChars);
        var stdOut = string.IsNullOrWhiteSpace(log.StdOut) ? null : TrimTail(log.StdOut.Trim(), MaxSnippetChars / 2);

        var plain = new StringBuilder();
        plain.AppendLine($"HarborOps — Alerta de Falha em Automação");
        plain.AppendLine(new string('-', 48));
        plain.AppendLine($"Automação:   {task.Name}");
        plain.AppendLine($"Status:      {statusLabel}");
        plain.AppendLine($"Código:      {exitCodeText}");
        plain.AppendLine($"Origem:      {triggerText}");
        plain.AppendLine($"Início:      {startedLocal}");
        plain.AppendLine($"Término:     {finishedLocal}");
        plain.AppendLine($"Duração:     {durationText}");
        plain.AppendLine($"Arquivo:     {task.FilePath}");
        plain.AppendLine($"Máquina:     {machineName} ({userName})");
        if (!string.IsNullOrWhiteSpace(log.CommandLine))
            plain.AppendLine($"Comando:     {log.CommandLine}");
        if (errorMessage is not null)
        {
            plain.AppendLine();
            plain.AppendLine("Mensagem de erro:");
            plain.AppendLine(errorMessage);
        }
        if (stdErr is not null)
        {
            plain.AppendLine();
            plain.AppendLine("Saída de erro (stderr):");
            plain.AppendLine(stdErr);
        }
        if (stdOut is not null)
        {
            plain.AppendLine();
            plain.AppendLine("Saída padrão (stdout - trecho final):");
            plain.AppendLine(stdOut);
        }

        var html = new StringBuilder();
        html.AppendLine("<!DOCTYPE html><html><body style=\"font-family:'Segoe UI',Arial,sans-serif;background:#f4f5f7;margin:0;padding:24px;color:#1f2937;\">");
        html.AppendLine("<div style=\"max-width:680px;margin:0 auto;background:#ffffff;border:1px solid #e5e7eb;border-radius:10px;overflow:hidden;\">");
        html.AppendLine("<div style=\"background:#b91c1c;color:#ffffff;padding:18px 24px;\">");
        html.AppendLine($"<div style=\"font-size:12px;text-transform:uppercase;letter-spacing:0.6px;opacity:0.9;\">HarborOps · Alerta de Automação</div>");
        html.AppendLine($"<div style=\"font-size:20px;font-weight:600;margin-top:4px;\">{Encode(task.Name)}</div>");
        html.AppendLine($"<div style=\"font-size:13px;margin-top:4px;opacity:0.95;\">{Encode(statusLabel)} · Código de saída: {Encode(exitCodeText)}</div>");
        html.AppendLine("</div>");

        html.AppendLine("<div style=\"padding:20px 24px;\">");
        html.AppendLine("<table style=\"width:100%;border-collapse:collapse;font-size:13px;\">");
        AppendRow(html, "Status", statusLabel);
        AppendRow(html, "Código de saída", exitCodeText);
        AppendRow(html, "Tipo de disparo", triggerText);
        AppendRow(html, "Início", startedLocal);
        AppendRow(html, "Término", finishedLocal);
        AppendRow(html, "Duração", durationText);
        AppendRow(html, "Arquivo", task.FilePath);
        if (!string.IsNullOrWhiteSpace(log.CommandLine))
            AppendRow(html, "Comando", log.CommandLine);
        AppendRow(html, "Máquina / Usuário", $"{machineName} ({userName})");
        html.AppendLine("</table>");

        if (errorMessage is not null)
        {
            html.AppendLine("<div style=\"margin-top:18px;\">");
            html.AppendLine("<div style=\"font-size:13px;font-weight:600;color:#991b1b;margin-bottom:6px;\">Mensagem de erro</div>");
            html.AppendLine($"<pre style=\"margin:0;padding:12px;background:#fef2f2;border:1px solid #fecaca;border-radius:6px;font-family:Consolas,monospace;font-size:12px;white-space:pre-wrap;word-break:break-word;color:#7f1d1d;\">{Encode(errorMessage)}</pre>");
            html.AppendLine("</div>");
        }

        if (stdErr is not null)
        {
            html.AppendLine("<div style=\"margin-top:18px;\">");
            html.AppendLine("<div style=\"font-size:13px;font-weight:600;color:#374151;margin-bottom:6px;\">Saída de erro (stderr)</div>");
            html.AppendLine($"<pre style=\"margin:0;padding:12px;background:#111827;border-radius:6px;font-family:Consolas,monospace;font-size:12px;white-space:pre-wrap;word-break:break-word;color:#fca5a5;\">{Encode(stdErr)}</pre>");
            html.AppendLine("</div>");
        }

        if (stdOut is not null)
        {
            html.AppendLine("<div style=\"margin-top:18px;\">");
            html.AppendLine("<div style=\"font-size:13px;font-weight:600;color:#374151;margin-bottom:6px;\">Saída padrão (stdout — trecho final)</div>");
            html.AppendLine($"<pre style=\"margin:0;padding:12px;background:#111827;border-radius:6px;font-family:Consolas,monospace;font-size:12px;white-space:pre-wrap;word-break:break-word;color:#e5e7eb;\">{Encode(stdOut)}</pre>");
            html.AppendLine("</div>");
        }

        html.AppendLine("<div style=\"margin-top:20px;padding-top:12px;border-top:1px solid #e5e7eb;font-size:12px;color:#6b7280;\">");
        html.AppendLine("Abra o HarborOps para visualizar o log completo desta execução.");
        html.AppendLine("</div></div></div></body></html>");

        return new EmailMessageContent(subject, html.ToString(), plain.ToString());
    }

    public static EmailMessageContent BuildTestEmail(string machineName, string userName, string deliveryLabel)
    {
        var now = DateTime.Now.ToString("dd/MM/yyyy HH:mm:ss", PtBr);
        var subject = "[HarborOps] Teste de notificação por e-mail";
        var plain =
            $"HarborOps — Teste de notificação por e-mail\n\n" +
            $"Se você recebeu esta mensagem, o envio de alertas por e-mail está configurado corretamente.\n" +
            $"Método: {deliveryLabel}\n" +
            $"Máquina: {machineName} ({userName})\n" +
            $"Data/Hora: {now}";

        var html =
            "<!DOCTYPE html><html><body style=\"font-family:'Segoe UI',Arial,sans-serif;background:#f4f5f7;margin:0;padding:24px;color:#1f2937;\">" +
            "<div style=\"max-width:600px;margin:0 auto;background:#ffffff;border:1px solid #e5e7eb;border-radius:10px;overflow:hidden;\">" +
            "<div style=\"background:#0284c7;color:#ffffff;padding:18px 24px;\">" +
            "<div style=\"font-size:12px;text-transform:uppercase;letter-spacing:0.6px;opacity:0.9;\">HarborOps · Teste de Configuração</div>" +
            "<div style=\"font-size:19px;font-weight:600;margin-top:4px;\">Alertas por e-mail ativos</div>" +
            "</div>" +
            "<div style=\"padding:20px 24px;font-size:13.5px;line-height:1.5;\">" +
            "<p style=\"margin-top:0;\">Se você recebeu esta mensagem, o HarborOps está pronto para avisá-lo por e-mail sempre que uma automação falhar.</p>" +
            $"<p style=\"color:#4b5563;font-size:12.5px;margin-bottom:0;\"><strong>Método:</strong> {Encode(deliveryLabel)}<br/>" +
            $"<strong>Máquina:</strong> {Encode(machineName)} ({Encode(userName)})<br/>" +
            $"<strong>Data/Hora:</strong> {Encode(now)}</p>" +
            "</div></div></body></html>";

        return new EmailMessageContent(subject, html, plain);
    }

    private static void AppendRow(StringBuilder html, string label, string value)
    {
        html.AppendLine("<tr>");
        html.AppendLine($"<td style=\"padding:6px 12px 6px 0;color:#6b7280;white-space:nowrap;vertical-align:top;width:150px;\">{Encode(label)}</td>");
        html.AppendLine($"<td style=\"padding:6px 0;color:#111827;font-weight:500;word-break:break-word;\">{Encode(value)}</td>");
        html.AppendLine("</tr>");
    }

    private static string Encode(string value) => WebUtility.HtmlEncode(value);

    private static string TrimTail(string text, int maxChars)
    {
        if (text.Length <= maxChars) return text;
        return "... [trecho anterior omitido] ...\n" + text[^maxChars..];
    }

    private static string FormatDuration(long? ms) => ms switch
    {
        null => "—",
        < 1000 => $"{ms} ms",
        < 60_000 => $"{ms / 1000.0:0.0} s",
        < 3_600_000 => $"{ms / 60_000}m {ms % 60_000 / 1000}s",
        _ => $"{ms / 3_600_000}h {ms % 3_600_000 / 60_000}m",
    };
}
