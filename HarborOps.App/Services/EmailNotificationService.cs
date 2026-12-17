using System.Net;
using System.Net.Mail;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.Logging;
using HarborOps.Core.Models;
using HarborOps.Core.Notifications;

namespace HarborOps.App.Services;

public sealed record EmailSendResult(bool Sent, string Message);

/// <summary>
/// Envia alertas por e-mail quando uma automação falha (ou e-mail de teste),
/// suportando Outlook Desktop (COM) e SMTP tradicional.
/// </summary>
public sealed class EmailNotificationService(ILogger<EmailNotificationService>? logger = null)
{
    private static readonly TimeSpan SmtpTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan OutlookRetryTimeout = TimeSpan.FromSeconds(15);
    private const int RpcECallRejected = unchecked((int)0x80010001);
    private const int RpcEServerCallRetryLater = unchecked((int)0x8001010A);
    private const int CoEServerExecFailure = unchecked((int)0x80080005);

    public async Task<EmailSendResult> SendFailureAlertAsync(
        ScriptTask task,
        ExecutionLog log,
        AppSettings settings,
        CancellationToken ct = default)
    {
        if (!settings.EmailNotifyOnError)
            return new EmailSendResult(false, "Alertas por e-mail desativados nas configurações.");

        if (!task.NotifyByEmailOnError)
            return new EmailSendResult(false, $"Envio de e-mail desativado para '{task.Name}'.");

        var rawRecipients = FailureEmailBuilder.ResolveRecipientsRaw(task, settings.EmailRecipients);
        var (recipients, invalid) = FailureEmailBuilder.ParseRecipients(rawRecipients);
        if (recipients.Count == 0)
        {
            var reason = invalid.Count > 0
                ? $"Destinatário(s) inválido(s): {string.Join(", ", invalid)}."
                : "Nenhum destinatário de e-mail configurado.";
            logger?.LogWarning("Alerta por e-mail ignorado para '{Name}': {Reason}", task.Name, reason);
            return new EmailSendResult(false, reason);
        }

        var content = FailureEmailBuilder.BuildFailureEmail(task, log, Environment.MachineName, Environment.UserName);
        return await SendCoreAsync(recipients, content, settings, ct).ConfigureAwait(false);
    }

    public async Task<EmailSendResult> SendTestEmailAsync(AppSettings settings, CancellationToken ct = default)
    {
        var (recipients, invalid) = FailureEmailBuilder.ParseRecipients(settings.EmailRecipients);
        if (invalid.Count > 0)
            return new EmailSendResult(false, $"Endereço(s) de e-mail inválido(s): {string.Join(", ", invalid)}.");

        if (recipients.Count == 0)
            return new EmailSendResult(false, "Informe ao menos um e-mail destinatário antes de testar.");

        var methodLabel = settings.EmailDeliveryMethod == EmailDeliveryMethod.Outlook
            ? "Outlook Desktop"
            : $"SMTP ({settings.SmtpHost}:{settings.SmtpPort})";

        var content = FailureEmailBuilder.BuildTestEmail(Environment.MachineName, Environment.UserName, methodLabel);
        return await SendCoreAsync(recipients, content, settings, ct).ConfigureAwait(false);
    }

    private async Task<EmailSendResult> SendCoreAsync(
        List<string> recipients,
        EmailMessageContent content,
        AppSettings settings,
        CancellationToken ct)
    {
        try
        {
            if (settings.EmailDeliveryMethod == EmailDeliveryMethod.Outlook)
            {
                await SendViaOutlookAsync(recipients, content, ct).ConfigureAwait(false);
            }
            else
            {
                await SendViaSmtpAsync(recipients, content, settings, ct).ConfigureAwait(false);
            }

            var target = string.Join(", ", recipients);
            logger?.LogInformation("E-mail '{Subject}' enviado para {Recipients} via {Method}.",
                content.Subject, target, settings.EmailDeliveryMethod);
            return new EmailSendResult(true, $"E-mail enviado para {target}.");
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "Falha ao enviar e-mail '{Subject}' via {Method}.",
                content.Subject, settings.EmailDeliveryMethod);
            return new EmailSendResult(false, ex.Message);
        }
    }

    private static async Task SendViaSmtpAsync(
        List<string> recipients,
        EmailMessageContent content,
        AppSettings settings,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(settings.SmtpHost))
            throw new InvalidOperationException("Informe o servidor SMTP nas configurações.");

        if (settings.SmtpPort is <= 0 or > 65535)
            throw new InvalidOperationException("Informe uma porta SMTP válida (ex.: 587 ou 465).");

        var fromAddress = !string.IsNullOrWhiteSpace(settings.EmailFrom)
            ? settings.EmailFrom.Trim()
            : settings.SmtpUsername.Trim();

        if (!MailAddress.TryCreate(fromAddress, out var parsedFrom))
            throw new InvalidOperationException("Informe um e-mail remetente (ou usuário SMTP com formato de e-mail válido).");

        using var message = new MailMessage
        {
            From = parsedFrom,
            Subject = content.Subject,
            SubjectEncoding = Encoding.UTF8,
            Body = content.HtmlBody,
            BodyEncoding = Encoding.UTF8,
            IsBodyHtml = true,
        };

        foreach (var recipient in recipients)
            message.To.Add(recipient);

        using var client = new SmtpClient(settings.SmtpHost.Trim(), settings.SmtpPort)
        {
            EnableSsl = settings.SmtpUseSsl,
            DeliveryMethod = SmtpDeliveryMethod.Network,
            Timeout = (int)SmtpTimeout.TotalMilliseconds,
        };

        if (!string.IsNullOrWhiteSpace(settings.SmtpUsername))
        {
            client.UseDefaultCredentials = false;
            client.Credentials = new NetworkCredential(settings.SmtpUsername.Trim(), settings.GetSmtpPassword());
        }
        else
        {
            client.UseDefaultCredentials = true;
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(SmtpTimeout);
        await client.SendMailAsync(message, timeoutCts.Token).ConfigureAwait(false);
    }

    private static Task SendViaOutlookAsync(
        List<string> recipients,
        EmailMessageContent content,
        CancellationToken ct)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var thread = new Thread(() =>
        {
            object? outlookApp = null;
            object? mapiNamespace = null;
            object? mailItem = null;
            using var messageFilter = OleMessageFilter.Register(OutlookRetryTimeout);
            try
            {
                ct.ThrowIfCancellationRequested();

                var outlookType = Type.GetTypeFromProgID("Outlook.Application")
                    ?? throw new InvalidOperationException(
                        "Outlook Desktop (clássico) não encontrado neste computador. Instale/abra o Outlook clássico ou altere o método para SMTP.");

                outlookApp = InvokeComWithRetry(() => Activator.CreateInstance(outlookType), ct)
                    ?? throw new InvalidOperationException("Não foi possível iniciar a automação do Outlook Desktop.");

                // Garante inicialização da sessão MAPI quando o Outlook é iniciado em segundo plano via COM.
                try
                {
                    mapiNamespace = InvokeComWithRetry(
                        () => outlookType.InvokeMember(
                            "GetNamespace",
                            BindingFlags.InvokeMethod,
                            binder: null,
                            target: outlookApp,
                            args: ["MAPI"]),
                        ct);

                    if (mapiNamespace is not null)
                    {
                        var nsType = mapiNamespace.GetType();
                        InvokeComWithRetry(
                            () => nsType.InvokeMember(
                                "Logon",
                                BindingFlags.InvokeMethod,
                                binder: null,
                                target: mapiNamespace,
                                args: [Missing.Value, Missing.Value, false, false]),
                            ct);
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex) when (TryExtractComException(ex) is { } comEx && IsTransientComBusy(comEx))
                {
                    throw;
                }
                catch
                {
                    // Se o Outlook já estiver com sessão ativa ou rejeitar Logon redundante, segue para CreateItem.
                }

                // 0 = OlItemType.olMailItem
                mailItem = InvokeComWithRetry(
                    () => outlookType.InvokeMember(
                        "CreateItem",
                        BindingFlags.InvokeMethod,
                        binder: null,
                        target: outlookApp,
                        args: [0]),
                    ct)
                    ?? throw new InvalidOperationException("Não foi possível criar o e-mail no Outlook.");

                var mailType = mailItem.GetType();
                InvokeComWithRetry(
                    () => mailType.InvokeMember("To", BindingFlags.SetProperty, null, mailItem, [string.Join("; ", recipients)]),
                    ct);
                InvokeComWithRetry(
                    () => mailType.InvokeMember("Subject", BindingFlags.SetProperty, null, mailItem, [content.Subject]),
                    ct);
                InvokeComWithRetry(
                    () => mailType.InvokeMember("HTMLBody", BindingFlags.SetProperty, null, mailItem, [content.HtmlBody]),
                    ct);
                InvokeComWithRetry(
                    () => mailType.InvokeMember("Send", BindingFlags.InvokeMethod, null, mailItem, null),
                    ct);

                tcs.TrySetResult();
            }
            catch (OperationCanceledException)
            {
                tcs.TrySetCanceled(ct);
            }
            catch (Exception ex) when (TryExtractComException(ex) is { } comEx)
            {
                tcs.TrySetException(new InvalidOperationException(FormatOutlookComError(comEx), comEx));
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                tcs.TrySetException(new InvalidOperationException(
                    $"Erro ao enviar via Outlook Desktop: {ex.InnerException.Message}", ex.InnerException));
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
            finally
            {
                ReleaseComObjectSafe(mailItem);
                ReleaseComObjectSafe(mapiNamespace);
                ReleaseComObjectSafe(outlookApp);
            }
        })
        {
            IsBackground = true,
            Name = "HarborOps.OutlookEmail",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        return tcs.Task;
    }

    private static T InvokeComWithRetry<T>(Func<T> action, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + OutlookRetryTimeout;
        var attempt = 0;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return action();
            }
            catch (Exception ex) when (TryExtractComException(ex) is { } comEx && IsTransientComBusy(comEx))
            {
                var remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero)
                    throw;

                attempt++;
                var delayMs = Math.Min(250 * attempt, 1000);
                var wait = TimeSpan.FromMilliseconds(Math.Min(delayMs, Math.Max(50, remaining.TotalMilliseconds)));

                // WaitHandle.WaitOne em thread STA bombeia mensagens COM/RPC enquanto aguarda.
                if (ct.WaitHandle.WaitOne(wait))
                    ct.ThrowIfCancellationRequested();
            }
        }
    }

    private static COMException? TryExtractComException(Exception ex) => ex switch
    {
        COMException comEx => comEx,
        TargetInvocationException { InnerException: COMException innerComEx } => innerComEx,
        _ => null,
    };

    private static bool IsTransientComBusy(COMException ex) =>
        ex.HResult is RpcECallRejected or RpcEServerCallRetryLater;

    private static string FormatOutlookComError(COMException ex)
    {
        if (IsTransientComBusy(ex))
        {
            return $"O Outlook Desktop está ocupado ou com uma janela/diálogo aberto bloqueando a automação (0x{ex.HResult:X8}). " +
                   "Abra o Outlook clássico, feche eventuais pop-ups ou telas de login/perfil e tente novamente, ou use o método SMTP.";
        }

        if (ex.HResult == CoEServerExecFailure)
        {
            return $"Não foi possível conectar ao Outlook Desktop (0x{ex.HResult:X8}): verifique se o HarborOps e o Outlook clássico estão sendo executados com o mesmo nível de permissão (não misture Administrador com usuário normal), ou use o método SMTP.";
        }

        return $"O Outlook Desktop recusou ou falhou ao enviar o e-mail (0x{ex.HResult:X8}): {ex.Message}. Verifique se o Outlook clássico está configurado ou use o método SMTP.";
    }

    private static void ReleaseComObjectSafe(object? comObject)
    {
        if (comObject is not null && Marshal.IsComObject(comObject))
        {
            try
            {
                Marshal.FinalReleaseComObject(comObject);
            }
            catch
            {
                // Ignora falhas ao liberar referência COM já desconectada.
            }
        }
    }

    /// <summary>
    /// Filtro de mensagens COM (IOleMessageFilter) para threads STA que automatizam o Outlook/Office,
    /// instruindo o COM a tentar novamente quando o servidor retornar SERVERCALL_RETRYLATER.
    /// </summary>
    private sealed class OleMessageFilter : IOleMessageFilter, IDisposable
    {
        private const int ServerCallIsHandled = 0;
        private const int ServerCallRetryLater = 2;
        private const int PendingMsgWaitDefProcess = 2;

        private readonly DateTime _deadlineUtc;
        private IOleMessageFilter? _previousFilter;
        private bool _registered;

        private OleMessageFilter(TimeSpan maxRetryDuration)
        {
            _deadlineUtc = DateTime.UtcNow + maxRetryDuration;
        }

        public static OleMessageFilter Register(TimeSpan maxRetryDuration)
        {
            var filter = new OleMessageFilter(maxRetryDuration);
            try
            {
                if (CoRegisterMessageFilter(filter, out var oldFilter) == 0)
                {
                    filter._previousFilter = oldFilter;
                    filter._registered = true;
                }
            }
            catch
            {
                // Se não for possível registrar o filtro COM, o retry gerenciado ainda protege as chamadas.
            }

            return filter;
        }

        public void Dispose()
        {
            if (!_registered) return;
            _registered = false;
            try
            {
                CoRegisterMessageFilter(_previousFilter, out _);
            }
            catch
            {
                // Ignora falhas ao restaurar filtro anterior.
            }
            _previousFilter = null;
        }

        int IOleMessageFilter.HandleInComingCall(int dwCallType, IntPtr hTaskCaller, int dwTickCount, IntPtr lpInterfaceInfo)
            => ServerCallIsHandled;

        int IOleMessageFilter.RetryRejectedCall(IntPtr hTaskCallee, int dwTickCount, int dwRejectType)
        {
            if (dwRejectType == ServerCallRetryLater && DateTime.UtcNow < _deadlineUtc)
                return 100; // tenta novamente em 100 ms

            return -1; // cancela para o loop gerenciado tratar ou encerrar
        }

        int IOleMessageFilter.MessagePending(IntPtr hTaskCallee, int dwTickCount, int dwPendingType)
            => PendingMsgWaitDefProcess;

        [DllImport("ole32.dll")]
        private static extern int CoRegisterMessageFilter(IOleMessageFilter? newFilter, out IOleMessageFilter? oldFilter);
    }

    [ComImport]
    [Guid("00000016-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IOleMessageFilter
    {
        [PreserveSig]
        int HandleInComingCall(int dwCallType, IntPtr hTaskCaller, int dwTickCount, IntPtr lpInterfaceInfo);

        [PreserveSig]
        int RetryRejectedCall(IntPtr hTaskCallee, int dwTickCount, int dwRejectType);

        [PreserveSig]
        int MessagePending(IntPtr hTaskCallee, int dwTickCount, int dwPendingType);
    }
}
