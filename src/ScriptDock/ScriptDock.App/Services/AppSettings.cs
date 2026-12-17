using System.IO;
using System.Text.Json;
using ScriptDock.Infrastructure;

namespace ScriptDock.App.Services;

/// <summary>Preferências do usuário em %LOCALAPPDATA%\ScriptDock\settings.json.</summary>
public sealed class AppSettings
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Fechar/minimizar esconde na bandeja; agendamentos continuam rodando.</summary>
    public bool MinimizeToTray { get; set; } = true;

    /// <summary>Iniciar escondido na bandeja (útil com inicialização automática do Windows).</summary>
    public bool StartMinimized { get; set; }

    /// <summary>Balão na bandeja quando uma execução agendada falha.</summary>
    public bool NotifyOnError { get; set; } = true;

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
}
