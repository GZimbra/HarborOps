namespace ScriptDock.Infrastructure;

/// <summary>Local dos dados: %LOCALAPPDATA%\ScriptDock (ou ~/.local/share/ScriptDock fora do Windows).</summary>
public static class AppPaths
{
    public static string DataDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScriptDock");

    public static string DatabasePath => Path.Combine(DataDirectory, "scriptdock.db");
    public static string SettingsPath => Path.Combine(DataDirectory, "settings.json");
    public static string ErrorLogPath => Path.Combine(DataDirectory, "scriptdock-errors.log");

    public static void EnsureCreated() => Directory.CreateDirectory(DataDirectory);
}
