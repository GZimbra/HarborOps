using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.Logging;
using HarborOps.Core.Abstractions;
using HarborOps.Core.Models;

namespace HarborOps.Infrastructure.Scheduling;

/// <summary>
/// Integra scripts agendados ao Agendador de Tarefas do Windows (pasta \HarborOps)
/// via schtasks.exe + XML 1.2, sem exigir elevação de administrador.
/// Cada tarefa dispara o próprio HarborOps em modo headless (--run-task &lt;id&gt;),
/// mantendo captura de stdout/stderr, timeout e histórico no SQLite.
/// </summary>
public sealed class WindowsTaskSchedulerService(ILogger<WindowsTaskSchedulerService> logger)
    : IWindowsTaskSchedulerService
{
    public const string TaskFolder = @"\HarborOps";
    private const string LegacyTaskFolder = @"\ScriptDock";

    public bool IsSupported => OperatingSystem.IsWindows();

    public string GetTaskName(int scriptTaskId) => $@"{TaskFolder}\Script_{scriptTaskId}";

    public string? ValidateCompatibility(ScriptTask task)
    {
        if (!task.SyncWithWindowsTaskScheduler || task.ScheduleType == ScheduleType.None)
            return null;

        if (!IsSupported)
            return "A sincronização com o Agendador de Tarefas só está disponível no Windows.";

        return WindowsTaskXmlBuilder.Validate(task);
    }

    public Task EnsureFolderExistsAsync(CancellationToken cancellationToken = default)
    {
        if (!IsSupported) return Task.CompletedTask;

        return Task.Run(() =>
        {
            if (!OperatingSystem.IsWindows()) return;
            var serviceType = Type.GetTypeFromProgID("Schedule.Service");
            if (serviceType is null) return;

            dynamic? service = Activator.CreateInstance(serviceType);
            if (service is null) return;

            try
            {
                service.Connect();
                dynamic root = service.GetFolder(@"\");
                try
                {
                    _ = root.GetFolder(TaskFolder);
                }
                catch
                {
                    _ = root.CreateFolder(TaskFolder.TrimStart('\\'));
                    logger.LogInformation("Pasta '{Folder}' criada no Agendador de Tarefas do Windows.", TaskFolder);
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Não foi possível garantir a criação da pasta '{Folder}' no Agendador do Windows.", TaskFolder);
            }
            finally
            {
                try { Marshal.FinalReleaseComObject(service); } catch { }
            }
        }, cancellationToken);
    }

    public async Task SyncAsync(ScriptTask task, CancellationToken cancellationToken = default)
    {
        if (!IsSupported) return;

        if (!task.SyncWithWindowsTaskScheduler || !task.IsEnabled)
        {
            await RemoveAsync(task.Id, cancellationToken);
            return;
        }

        await EnsureFolderExistsAsync(cancellationToken);

        var validationError = WindowsTaskXmlBuilder.Validate(task);
        if (validationError is not null)
        {
            logger.LogWarning("Script {Id} não pôde ser sincronizado com o Agendador de Tarefas do Windows: {Error}",
                task.Id, validationError);
            await RemoveAsync(task.Id, cancellationToken);
            return;
        }

        var (command, arguments, workingDir) = ResolveHeadlessLauncher(task.Id);
        var xml = WindowsTaskXmlBuilder.BuildXml(task, command, arguments, workingDir);

        var tempFile = Path.Combine(Path.GetTempPath(), $"harborops-task-{task.Id}-{Guid.NewGuid():N}.xml");
        try
        {
            await File.WriteAllTextAsync(tempFile, xml, Encoding.Unicode, cancellationToken);

            var taskName = GetTaskName(task.Id);
            var (exitCode, stdOut, stdErr) = await RunSchtasksAsync(
                ["/Create", "/TN", taskName, "/XML", tempFile, "/F"],
                cancellationToken);

            if (exitCode != 0)
            {
                var detail = string.IsNullOrWhiteSpace(stdErr) ? stdOut : stdErr;
                throw new InvalidOperationException(
                    $"Falha ao registrar a tarefa '{taskName}' no Agendador de Tarefas do Windows (código {exitCode}): {detail.Trim()}");
            }

            logger.LogInformation("Tarefa '{TaskName}' sincronizada no Agendador de Tarefas do Windows.", taskName);

            // Remove tarefa legada em \ScriptDock se existir após migração para \HarborOps.
            _ = await RunSchtasksAsync(["/Delete", "/TN", $@"{LegacyTaskFolder}\Script_{task.Id}", "/F"], cancellationToken);
        }
        finally
        {
            try { File.Delete(tempFile); } catch { /* limpeza best-effort */ }
        }
    }

    public async Task RemoveAsync(int scriptTaskId, CancellationToken cancellationToken = default)
    {
        if (!IsSupported) return;

        var taskName = GetTaskName(scriptTaskId);
        var (exitCode, _, stdErr) = await RunSchtasksAsync(
            ["/Delete", "/TN", taskName, "/F"],
            cancellationToken);

        if (exitCode == 0)
            logger.LogInformation("Tarefa '{TaskName}' removida do Agendador de Tarefas do Windows.", taskName);
        else
            logger.LogDebug("Remoção de '{TaskName}' retornou {Code}: {Err}", taskName, exitCode, stdErr.Trim());

        _ = await RunSchtasksAsync(["/Delete", "/TN", $@"{LegacyTaskFolder}\Script_{scriptTaskId}", "/F"], cancellationToken);
    }

    public async Task<bool> ExistsAsync(int scriptTaskId, CancellationToken cancellationToken = default)
    {
        if (!IsSupported) return false;
        var (exitCode, _, _) = await RunSchtasksAsync(
            ["/Query", "/TN", GetTaskName(scriptTaskId)],
            cancellationToken);
        return exitCode == 0;
    }

    public Task<IReadOnlyList<WindowsScheduledTaskInfo>> ListExistingTasksAsync(
        bool includeMicrosoftFolder = false,
        CancellationToken cancellationToken = default)
    {
        if (!IsSupported)
            return Task.FromResult<IReadOnlyList<WindowsScheduledTaskInfo>>([]);

        return Task.Run<IReadOnlyList<WindowsScheduledTaskInfo>>(() =>
        {
            var results = new List<WindowsScheduledTaskInfo>();
            if (!OperatingSystem.IsWindows()) return results;

            var serviceType = Type.GetTypeFromProgID("Schedule.Service");
            if (serviceType is null) return results;

            dynamic? service = Activator.CreateInstance(serviceType);
            if (service is null) return results;

            try
            {
                service.Connect();
                dynamic root = service.GetFolder(@"\");
                CollectTasksRecursive(root, includeMicrosoftFolder, results, cancellationToken);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Falha ao listar tarefas existentes do Agendador de Tarefas do Windows.");
                throw;
            }
            finally
            {
                if (OperatingSystem.IsWindows())
                    try { Marshal.FinalReleaseComObject(service); } catch { }
            }

            return results
                .OrderBy(t => t.Folder, StringComparer.OrdinalIgnoreCase)
                .ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }, cancellationToken);
    }

    public Task<WindowsScheduledTaskInfo?> GetExistingTaskAsync(
        string taskPath,
        CancellationToken cancellationToken = default)
    {
        if (!IsSupported || string.IsNullOrWhiteSpace(taskPath))
            return Task.FromResult<WindowsScheduledTaskInfo?>(null);

        return Task.Run<WindowsScheduledTaskInfo?>(() =>
        {
            if (!OperatingSystem.IsWindows()) return null;

            var serviceType = Type.GetTypeFromProgID("Schedule.Service");
            if (serviceType is null) return null;

            dynamic? service = Activator.CreateInstance(serviceType);
            if (service is null) return null;

            try
            {
                service.Connect();
                var normalized = taskPath.StartsWith('\\') ? taskPath : "\\" + taskPath;
                var lastSlash = normalized.LastIndexOf('\\');
                var folderPath = lastSlash <= 0 ? @"\" : normalized[..lastSlash];
                var taskName = normalized[(lastSlash + 1)..];

                dynamic folder = service.GetFolder(folderPath);
                dynamic task = folder.GetTask(taskName);
                WindowsScheduledTaskInfo info = ReadTaskInfo(task, folderPath);
                return info;
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Não foi possível consultar tarefa '{Path}' no Agendador do Windows.", taskPath);
                return null;
            }
            finally
            {
                if (OperatingSystem.IsWindows())
                    try { Marshal.FinalReleaseComObject(service); } catch { }
            }
        }, cancellationToken);
    }

    public async Task SetExternalTaskEnabledAsync(
        string taskPath,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        if (!IsSupported || string.IsNullOrWhiteSpace(taskPath)) return;

        var flag = enabled ? "/ENABLE" : "/DISABLE";
        var (exitCode, stdOut, stdErr) = await RunSchtasksAsync(
            ["/Change", "/TN", taskPath, flag],
            cancellationToken);

        if (exitCode != 0)
        {
            var detail = string.IsNullOrWhiteSpace(stdErr) ? stdOut : stdErr;
            throw new InvalidOperationException(
                $"Falha ao {(enabled ? "ativar" : "pausar")} a tarefa '{taskPath}' no Agendador do Windows (código {exitCode}): {detail.Trim()}");
        }
    }

    private void CollectTasksRecursive(
        dynamic folder,
        bool includeMicrosoftFolder,
        List<WindowsScheduledTaskInfo> results,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string folderPath = folder.Path;

        // Ignora tarefas criadas pelo próprio HarborOps (\HarborOps) e, por padrão, tarefas internas do Windows (\Microsoft).
        if (folderPath.Equals(TaskFolder, StringComparison.OrdinalIgnoreCase)
            || folderPath.StartsWith(TaskFolder + @"\", StringComparison.OrdinalIgnoreCase))
            return;

        if (!includeMicrosoftFolder
            && (folderPath.Equals(@"\Microsoft", StringComparison.OrdinalIgnoreCase)
                || folderPath.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase)))
            return;

        try
        {
            dynamic tasks = folder.GetTasks(0);
            foreach (dynamic task in tasks)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    results.Add(ReadTaskInfo(task, folderPath));
                }
                catch (Exception ex)
                {
                    logger.LogDebug(ex, "Ignorando tarefa sem permissão de leitura em {Folder}.", folderPath);
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Sem permissão para listar tarefas em {Folder}.", folderPath);
        }

        try
        {
            dynamic subFolders = folder.GetFolders(0);
            foreach (dynamic sub in subFolders)
                CollectTasksRecursive(sub, includeMicrosoftFolder, results, ct);
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Sem permissão para listar subpastas em {Folder}.", folderPath);
        }
    }

    private static WindowsScheduledTaskInfo ReadTaskInfo(dynamic task, string folderPath)
    {
        string xml = task.Xml ?? string.Empty;
        var (command, arguments, workingDir, description) = WindowsTaskXmlParser.ExtractExecInfo(xml);

        DateTime? lastRunUtc = ToNullableUtc((DateTime)task.LastRunTime);
        DateTime? nextRunUtc = ToNullableUtc((DateTime)task.NextRunTime);

        return new WindowsScheduledTaskInfo
        {
            Path = (string)task.Path,
            Folder = folderPath,
            Name = (string)task.Name,
            Description = description,
            Command = command,
            Arguments = arguments,
            WorkingDirectory = workingDir,
            Enabled = (bool)task.Enabled,
            State = (int)task.State,
            LastRunAtUtc = lastRunUtc,
            NextRunAtUtc = nextRunUtc,
            LastTaskResult = (int)task.LastTaskResult,
            Xml = xml,
        };
    }

    private static DateTime? ToNullableUtc(DateTime value)
    {
        // O COM do Task Scheduler retorna 1899-12-30 (OLE Automation 0) quando não há data.
        if (value.Year < 1950) return null;
        return DateTime.SpecifyKind(value, DateTimeKind.Local).ToUniversalTime();
    }

    /// <summary>
    /// Resolve o executável para rodar --run-task &lt;id&gt;.
    /// Se for um executável single-file/self-contained, chama o .exe direto;
    /// se for framework-dependent com .dll irmã, usa o dotnet.exe do runtime ativo
    /// para funcionar mesmo quando o .NET 8 está apenas em %USERPROFILE%\.dotnet.
    /// </summary>
    internal static (string Command, string Arguments, string? WorkingDirectory) ResolveHeadlessLauncher(int scriptTaskId)
    {
        var processPath = Environment.ProcessPath;
        var baseDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (!string.IsNullOrWhiteSpace(processPath))
        {
            var isDotnetHost = string.Equals(
                Path.GetFileName(processPath), "dotnet.exe", StringComparison.OrdinalIgnoreCase);

            var entryDll = Path.Combine(baseDir, "HarborOps.dll");

            if (isDotnetHost && File.Exists(entryDll))
                return (processPath, $"\"{entryDll}\" --run-task {scriptTaskId}", baseDir);

            // Se existir HarborOps.dll ao lado do HarborOps.exe (build framework-dependent),
            // preferimos invocar o dotnet.exe do runtime atual caso ele esteja fora do Program Files.
            if (!isDotnetHost && File.Exists(entryDll))
            {
                var dotnetFromRuntime = TryFindActiveDotnetExe();
                if (dotnetFromRuntime is not null)
                    return (dotnetFromRuntime, $"\"{entryDll}\" --run-task {scriptTaskId}", baseDir);
            }

            return (processPath, $"--run-task {scriptTaskId}", baseDir);
        }

        var fallbackExe = Path.Combine(baseDir, "HarborOps.exe");
        return (fallbackExe, $"--run-task {scriptTaskId}", baseDir);
    }

    private static string? TryFindActiveDotnetExe()
    {
        try
        {
            // RuntimeDirectory costuma ser: <dotnetRoot>\shared\Microsoft.NETCore.App\8.0.x\
            var runtimeDir = RuntimeEnvironment.GetRuntimeDirectory().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var root = Directory.GetParent(runtimeDir)?.Parent?.Parent?.FullName;
            if (root is null) return null;
            var candidate = Path.Combine(root, "dotnet.exe");
            return File.Exists(candidate) ? candidate : null;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunSchtasksAsync(
        string[] args,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "schtasks.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("Não foi possível iniciar schtasks.exe.");

        var outTask = process.StandardOutput.ReadToEndAsync(ct);
        var errTask = process.StandardError.ReadToEndAsync(ct);

        await process.WaitForExitAsync(ct);
        return (process.ExitCode, await outTask, await errTask);
    }
}
