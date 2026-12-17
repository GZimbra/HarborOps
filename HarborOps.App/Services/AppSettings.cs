using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using HarborOps.Infrastructure;

namespace HarborOps.App.Services;

public enum EmailDeliveryMethod
{
    /// <summary>Usa o Outlook Desktop clássico instalado no Windows (sem precisar de servidor SMTP/senha).</summary>
    Outlook = 0,

    /// <summary>Usa um servidor SMTP configurado (Office 365, Gmail, relay corporativo, etc.).</summary>
    Smtp = 1,
}

/// <summary>Preferências do usuário em %LOCALAPPDATA%\HarborOps\settings.json.</summary>
public sealed class AppSettings
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Fechar/minimizar esconde na bandeja; agendamentos continuam rodando.</summary>
    public bool MinimizeToTray { get; set; } = true;

    /// <summary>Iniciar escondido na bandeja (útil com inicialização automática do Windows).</summary>
    public bool StartMinimized { get; set; }

    /// <summary>Balão na bandeja quando uma execução agendada falha.</summary>
    public bool NotifyOnError { get; set; } = true;

    // ---- Alertas por e-mail ------------------------------------------------

    /// <summary>Enviar e-mail ao usuário quando uma automação falhar.</summary>
    public bool EmailNotifyOnError { get; set; }

    /// <summary>Método de envio de e-mail: Outlook Desktop ou SMTP.</summary>
    public EmailDeliveryMethod EmailDeliveryMethod { get; set; } = EmailDeliveryMethod.Outlook;

    /// <summary>Destinatário(s) padrão separados por ';' ou ','.</summary>
    public string EmailRecipients { get; set; } = string.Empty;

    /// <summary>Servidor SMTP (ex.: smtp.office365.com ou smtp.gmail.com).</summary>
    public string SmtpHost { get; set; } = string.Empty;

    /// <summary>Porta SMTP (padrão 587).</summary>
    public int SmtpPort { get; set; } = 587;

    /// <summary>Usar criptografia SSL/TLS na conexão SMTP.</summary>
    public bool SmtpUseSsl { get; set; } = true;

    /// <summary>Usuário de autenticação SMTP.</summary>
    public string SmtpUsername { get; set; } = string.Empty;

    /// <summary>Senha SMTP criptografada com Windows DPAPI (CurrentUser), em Base64.</summary>
    public string SmtpPasswordProtected { get; set; } = string.Empty;

    /// <summary>Endereço remetente SMTP (opcional; vazio usa SmtpUsername).</summary>
    public string EmailFrom { get; set; } = string.Empty;

    public string GetSmtpPassword() => DpapiSecret.Unprotect(SmtpPasswordProtected);

    public void SetSmtpPassword(string? plainPassword) =>
        SmtpPasswordProtected = DpapiSecret.Protect(plainPassword);

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(AppPaths.SettingsPath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(AppPaths.SettingsPath), Json) ?? new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // Arquivo corrompido: volta ao padrão em vez de impedir o app de abrir.
        }
        return new AppSettings();
    }

    public void Save()
    {
        AppPaths.EnsureCreated();
        var tmp = AppPaths.SettingsPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
        File.Move(tmp, AppPaths.SettingsPath, overwrite: true); // escrita atômica
    }

    /// <summary>Proteção de segredos no escopo do usuário atual via Windows DPAPI (crypt32.dll).</summary>
    private static class DpapiSecret
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct DataBlob
        {
            public int cbData;
            public IntPtr pbData;
        }

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CryptProtectData(
            ref DataBlob pDataIn,
            string? szDataDescr,
            IntPtr pOptionalEntropy,
            IntPtr pvReserved,
            IntPtr pPromptStruct,
            int dwFlags,
            out DataBlob pDataOut);

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CryptUnprotectData(
            ref DataBlob pDataIn,
            IntPtr ppszDataDescr,
            IntPtr pOptionalEntropy,
            IntPtr pvReserved,
            IntPtr pPromptStruct,
            int dwFlags,
            out DataBlob pDataOut);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr LocalFree(IntPtr hMem);

        public static string Protect(string? plainText)
        {
            if (string.IsNullOrEmpty(plainText)) return string.Empty;
            var inputBytes = Encoding.UTF8.GetBytes(plainText);
            var inBlob = new DataBlob { cbData = inputBytes.Length, pbData = Marshal.AllocHGlobal(inputBytes.Length) };
            try
            {
                Marshal.Copy(inputBytes, 0, inBlob.pbData, inputBytes.Length);
                if (!CryptProtectData(ref inBlob, "HarborOps.SmtpPassword", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out var outBlob))
                    return string.Empty;
                try
                {
                    var protectedBytes = new byte[outBlob.cbData];
                    Marshal.Copy(outBlob.pbData, protectedBytes, 0, outBlob.cbData);
                    return Convert.ToBase64String(protectedBytes);
                }
                finally
                {
                    if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(inBlob.pbData);
            }
        }

        public static string Unprotect(string? protectedBase64)
        {
            if (string.IsNullOrWhiteSpace(protectedBase64)) return string.Empty;
            try
            {
                var inputBytes = Convert.FromBase64String(protectedBase64);
                var inBlob = new DataBlob { cbData = inputBytes.Length, pbData = Marshal.AllocHGlobal(inputBytes.Length) };
                try
                {
                    Marshal.Copy(inputBytes, 0, inBlob.pbData, inputBytes.Length);
                    if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out var outBlob))
                        return string.Empty;
                    try
                    {
                        var plainBytes = new byte[outBlob.cbData];
                        Marshal.Copy(outBlob.pbData, plainBytes, 0, outBlob.cbData);
                        return Encoding.UTF8.GetString(plainBytes);
                    }
                    finally
                    {
                        if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(inBlob.pbData);
                }
            }
            catch
            {
                return string.Empty;
            }
        }
    }
}
