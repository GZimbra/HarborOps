namespace HarborOps.Infrastructure;

/// <summary>Local dos dados: %LOCALAPPDATA%\HarborOps (ou ~/.local/share/HarborOps fora do Windows).</summary>
public static class AppPaths
{
    public static string DataDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HarborOps");

    public static string DatabasePath => Path.Combine(DataDirectory, "harborops.db");
    public static string SettingsPath => Path.Combine(DataDirectory, "settings.json");
    public static string ErrorLogPath => Path.Combine(DataDirectory, "harborops-errors.log");

    public static void EnsureCreated()
    {
        Directory.CreateDirectory(DataDirectory);
        MigrateLegacyDataIfNeeded();
    }

    private static void MigrateLegacyDataIfNeeded()
    {
        try
        {
            var legacyDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScriptDock");
            if (!Directory.Exists(legacyDir)) return;

            var legacyDb = Path.Combine(legacyDir, "scriptdock.db");
            if (!File.Exists(DatabasePath) && File.Exists(legacyDb))
            {
                File.Copy(legacyDb, DatabasePath, overwrite: false);
                foreach (var suffix in new[] { "-wal", "-shm" })
                {
                    var legacySidecar = legacyDb + suffix;
                    if (File.Exists(legacySidecar))
                        File.Copy(legacySidecar, DatabasePath + suffix, overwrite: false);
                }
            }

            var legacySettings = Path.Combine(legacyDir, "settings.json");
            if (!File.Exists(SettingsPath) && File.Exists(legacySettings))
                File.Copy(legacySettings, SettingsPath, overwrite: false);
        }
        catch
        {
            // Migração best-effort: não impede a inicialização do HarborOps.
        }
    }
}
