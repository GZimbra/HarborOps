using HarborOps.Core.Models;
using HarborOps.Core.Notifications;
using Xunit;

namespace HarborOps.Tests;

public class FailureEmailBuilderTests
{
    [Fact]
    public void ParseRecipients_SplitsSeparators_DeduplicatesAndReportsInvalid()
    {
        var (valid, invalid) = FailureEmailBuilder.ParseRecipients(
            "alice@empresa.com; BOB@empresa.com, alice@empresa.com\ninvalido; semdominio@localhost");

        Assert.Equal(["alice@empresa.com", "BOB@empresa.com"], valid);
        Assert.Equal(["invalido", "semdominio@localhost"], invalid);
    }

    [Fact]
    public void ResolveRecipientsRaw_PrefersTaskOverrideOverGlobalDefault()
    {
        var task = new ScriptTask { EmailRecipientsOverride = "especifico@empresa.com" };
        Assert.Equal("especifico@empresa.com", FailureEmailBuilder.ResolveRecipientsRaw(task, "padrao@empresa.com"));

        task.EmailRecipientsOverride = "   ";
        Assert.Equal("padrao@empresa.com", FailureEmailBuilder.ResolveRecipientsRaw(task, "padrao@empresa.com"));
    }

    [Fact]
    public void BuildFailureEmail_Error_IncludesDetailsAndHtmlEncodesContent()
    {
        var task = new ScriptTask
        {
            Name = "Relatório <Diário>",
            FilePath = @"C:\scripts\relatorio.py",
        };
        var log = new ExecutionLog
        {
            Status = ExecutionStatus.Error,
            Trigger = ExecutionTrigger.Scheduled,
            ExitCode = 2,
            StartedAtUtc = new DateTime(2026, 12, 17, 12, 0, 0, DateTimeKind.Utc),
            FinishedAtUtc = new DateTime(2026, 12, 17, 12, 0, 5, DateTimeKind.Utc),
            DurationMs = 5000,
            ErrorMessage = "Falha <crítica> ao conectar",
            StdErr = "Traceback: ConnectionRefusedError",
            CommandLine = "python relatorio.py",
        };

        var email = FailureEmailBuilder.BuildFailureEmail(task, log, "PC-FAB01", "user1");

        Assert.StartsWith("[HarborOps]", email.Subject);
        Assert.Contains("Falha na automação: Relatório <Diário>", email.Subject);
        Assert.Contains("código 2", email.Subject);
        Assert.Contains("HarborOps", email.HtmlBody);
        Assert.Contains("HarborOps", email.PlainTextBody);
        Assert.DoesNotContain("ScriptDock", email.Subject);
        Assert.DoesNotContain("ScriptDock", email.HtmlBody);
        Assert.DoesNotContain("ScriptDock", email.PlainTextBody);
        Assert.Contains("&lt;Di", email.HtmlBody);
        Assert.DoesNotContain("<Diário>", email.HtmlBody);
        Assert.DoesNotContain("<crítica>", email.HtmlBody);
        Assert.Contains("ConnectionRefusedError", email.HtmlBody);
        Assert.Contains("PC-FAB01 (user1)", email.PlainTextBody);
    }

    [Fact]
    public void BuildFailureEmail_Timeout_UsesTimeoutSubject()
    {
        var task = new ScriptTask { Name = "Importação SAP", FilePath = @"C:\scripts\sap.ps1" };
        var log = new ExecutionLog
        {
            Status = ExecutionStatus.Timeout,
            Trigger = ExecutionTrigger.Manual,
            StartedAtUtc = DateTime.UtcNow.AddMinutes(-10),
            FinishedAtUtc = DateTime.UtcNow,
            DurationMs = 600_000,
            ErrorMessage = "Tempo limite de 600s excedido.",
        };

        var email = FailureEmailBuilder.BuildFailureEmail(task, log, "PC-FAB01", "user1");

        Assert.Contains("Tempo limite excedido: Importação SAP", email.Subject);
        Assert.Contains("Tempo limite excedido", email.HtmlBody);
    }

    [Fact]
    public void BuildTestEmail_ContainsDeliveryMethodAndMachine()
    {
        var email = FailureEmailBuilder.BuildTestEmail("PC-FAB01", "user1", "Outlook Desktop");

        Assert.StartsWith("[HarborOps]", email.Subject);
        Assert.Contains("Teste de notificação", email.Subject);
        Assert.Contains("HarborOps", email.HtmlBody);
        Assert.Contains("Outlook Desktop", email.HtmlBody);
        Assert.Contains("PC-FAB01", email.PlainTextBody);
    }
}
