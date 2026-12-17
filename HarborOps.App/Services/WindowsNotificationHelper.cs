using System.Media;
using System.Windows.Media.Imaging;
using Hardcodet.Wpf.TaskbarNotification;
using HarborOps.Core.Models;

namespace HarborOps.App.Services;

/// <summary>
/// Formata resumos de erro de execução e exibe notificações nativas do Windows
/// (inclusive em modo headless --run-task quando a janela principal está fechada).
/// </summary>
public static class WindowsNotificationHelper
{
    public static string BuildErrorSummary(string scriptName, ExecutionLog log)
    {
        var headline = log.Status switch
        {
            ExecutionStatus.Timeout => $"'{scriptName}' excedeu o tempo limite.",
            _ => $"'{scriptName}' falhou (código {log.ExitCode?.ToString() ?? "—"}).",
        };

        var detail = ExtractDetail(log);
        return string.IsNullOrWhiteSpace(detail)
            ? headline
            : $"{headline}\n{detail}";
    }

    public static string ExtractDetail(ExecutionLog log)
    {
        var raw = !string.IsNullOrWhiteSpace(log.ErrorMessage)
            ? log.ErrorMessage
            : LastNonEmptyLine(log.StdErr);

        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;

        raw = raw.Trim();
        return raw.Length > 180 ? raw[..177] + "..." : raw;
    }

    /// <summary>
    /// Exibe um balão de notificação no Windows durante execução headless (--run-task)
    /// e aguarda brevemente para garantir entrega à Central de Notificações antes de encerrar o processo.
    /// </summary>
    public static async Task ShowStandaloneBalloonAsync(string title, string message, bool isError)
    {
        try
        {
            using var icon = new TaskbarIcon
            {
                IconSource = new BitmapImage(new Uri("pack://application:,,,/Assets/harborops.ico")),
                ToolTipText = "HarborOps",
            };
            icon.ShowBalloonTip(title, message, isError ? BalloonIcon.Error : BalloonIcon.Info);
            if (isError) TryPlayAlertSound();
            await Task.Delay(TimeSpan.FromSeconds(5));
        }
        catch
        {
            // Melhor esforço: não deve impedir o encerramento limpo da execução headless.
        }
    }

    public static void TryPlayAlertSound()
    {
        try { SystemSounds.Exclamation.Play(); } catch { }
    }

    private static string LastNonEmptyLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return lines.Length > 0 ? lines[^1] : string.Empty;
    }
}
