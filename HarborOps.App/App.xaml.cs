using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using HarborOps.App.Services;
using HarborOps.App.ViewModels;
using HarborOps.App.Views;
using HarborOps.Core.Abstractions;
using HarborOps.Core.Models;
using HarborOps.Infrastructure;
using HarborOps.Infrastructure.Data;
using HarborOps.Infrastructure.Execution;
using HarborOps.Infrastructure.Scheduling;

namespace HarborOps.App;

/// <summary>
/// Composition root. Sobe o Generic Host (DI, logging, Quartz como hosted service),
/// migra o banco, agenda os scripts e mostra a janela (ou só o ícone na bandeja).
/// Também suporta modo headless (--run-task &lt;id&gt;) disparado pelo Agendador de Tarefas do Windows.
/// </summary>
public partial class App : Application
{
    private const string MutexName = @"Local\HarborOps.SingleInstance";
    private const string ActivateEventName = @"Local\HarborOps.ActivateInstance";

    private Mutex? _singleInstance;
    private EventWaitHandle? _activateEvent;
    private ManualResetEvent? _shutdownEvent;
    private Thread? _activateListenerThread;
    private IHost? _host;
    private TrayIconService? _tray;
    private bool _shuttingDown;
    private bool _showingErrorDialog;
    private string? _lastUiErrorSignature;
    private DateTime _lastUiErrorShownAtUtc;

    public static IServiceProvider Services => ((App)Current)._host!.Services;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (TryGetHeadlessTaskId(e.Args, out var headlessTaskId))
        {
            await RunHeadlessTaskAsync(headlessTaskId);
            return;
        }

        _singleInstance = new Mutex(initiallyOwned: true, MutexName, out var isFirst);
        if (!isFirst)
        {
            if (!e.Args.Contains("--minimized", StringComparer.OrdinalIgnoreCase))
                SignalExistingInstance();
            Shutdown();
            return;
        }

        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            LogFatal(args.Exception, "Task não observada");
            args.SetObserved();
        };

        try
        {
            AppPaths.EnsureCreated();
            _host = BuildHost();
            PreloadWpfDependencies();

            var dbFactory = _host.Services.GetRequiredService<IDbContextFactory<HarborOpsDbContext>>();
            await using (var db = await dbFactory.CreateDbContextAsync())
                await DatabaseInitializer.InitializeAsync(db);

            await _host.StartAsync(); // inicia o scheduler Quartz
            await _host.Services.GetRequiredService<ISchedulerService>().ScheduleAllAsync();

            var settings = _host.Services.GetRequiredService<AppSettings>();
            var mainVm = _host.Services.GetRequiredService<MainViewModel>();
            var window = _host.Services.GetRequiredService<MainWindow>();
            MainWindow = window;

            _tray = new TrayIconService(window, mainVm, ExitApplication);
            StartActivationListener();
            await mainVm.LoadAsync();

            var startHidden = settings.StartMinimized || e.Args.Contains("--minimized", StringComparer.OrdinalIgnoreCase);
            if (startHidden) _tray.ShowBalloon("HarborOps", "Rodando na bandeja. Agendamentos ativos.", false);
            else window.Show();
        }
        catch (Exception ex)
        {
            LogFatal(ex, "Falha na inicialização");
            MessageBox.Show($"Falha ao iniciar o HarborOps:\n\n{ex.Message}\n\nDetalhes em {AppPaths.ErrorLogPath}",
                "HarborOps", MessageBoxButton.OK, MessageBoxImage.Error);
            await ShutdownHostAsync();
            Shutdown(1);
        }
    }

    private static bool TryGetHeadlessTaskId(string[] args, out int taskId)
    {
        taskId = 0;
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "--run-task", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(args[i + 1], out taskId)
                && taskId > 0)
                return true;
        }
        return false;
    }

    private async Task RunHeadlessTaskAsync(int taskId)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var exitCode = 1;
        try
        {
            AppPaths.EnsureCreated();

            var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
            {
                ContentRootPath = AppContext.BaseDirectory,
            });
            builder.Logging.ClearProviders();
            builder.Logging.AddDebug();
            builder.Logging.AddProvider(new FileLoggerProvider(AppPaths.ErrorLogPath));
            builder.Logging.SetMinimumLevel(LogLevel.Information);
            builder.Services.AddHarborOpsHeadlessRunner(AppPaths.DatabasePath);

            _host = builder.Build();

            var dbFactory = _host.Services.GetRequiredService<IDbContextFactory<HarborOpsDbContext>>();
            await using (var db = await dbFactory.CreateDbContextAsync())
                await DatabaseInitializer.InitializeAsync(db, cleanupOrphans: false);

            var repository = _host.Services.GetRequiredService<IScriptTaskRepository>();
            var task = await repository.GetAsync(taskId);
            if (task is null)
            {
                _host.Services.GetRequiredService<ILogger<App>>()
                    .LogWarning("Execução agendada pelo Windows ignorada: script {Id} não encontrado.", taskId);
                return;
            }

            if (!task.IsEnabled)
            {
                _host.Services.GetRequiredService<ILogger<App>>()
                    .LogInformation("Execução agendada pelo Windows ignorada: script {Id} está pausado.", taskId);
                exitCode = 0;
                return;
            }

            var runner = _host.Services.GetRequiredService<IScriptRunner>();
            var log = await runner.RunAsync(taskId, ExecutionTrigger.Scheduled);

            if (log is not null && log.Status is ExecutionStatus.Error or ExecutionStatus.Timeout)
            {
                var settings = AppSettings.Load();
                Task? emailTask = null;
                if (settings.EmailNotifyOnError && task.NotifyByEmailOnError)
                {
                    var emailLogger = _host.Services.GetRequiredService<ILogger<EmailNotificationService>>();
                    var emailService = new EmailNotificationService(emailLogger);
                    emailTask = emailService.SendFailureAlertAsync(task, log, settings);
                }

                if (settings.NotifyOnError)
                {
                    var summary = WindowsNotificationHelper.BuildErrorSummary(task.Name, log);
                    await WindowsNotificationHelper.ShowStandaloneBalloonAsync("HarborOps — falha na execução", summary, true);
                }

                if (emailTask is not null)
                    await emailTask;
            }

            // Atualiza a próxima execução prevista no banco para manter a grade sincronizada.
            var refreshed = await repository.GetAsync(taskId);
            if (refreshed is not null && refreshed.IsEnabled && refreshed.ScheduleType != ScheduleType.None)
            {
                var next = TriggerFactory.PreviewNextRuns(refreshed, 1);
                await repository.SetNextRunAsync(taskId, next.Count > 0 ? next[0].UtcDateTime : null);
            }
            else
            {
                await repository.SetNextRunAsync(taskId, null);
            }

            exitCode = log is null || log.Status == ExecutionStatus.Success ? 0 : 1;
        }
        catch (Exception ex)
        {
            LogFatal(ex, $"Falha na execução headless do script {taskId}");
            exitCode = 1;
        }
        finally
        {
            await ShutdownHostAsync();
            Shutdown(exitCode);
        }
    }

    private static IHost BuildHost()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            ContentRootPath = AppContext.BaseDirectory,
        });

        builder.Logging.ClearProviders();
        builder.Logging.AddDebug();
        builder.Logging.AddProvider(new FileLoggerProvider(AppPaths.ErrorLogPath));
        builder.Logging.SetMinimumLevel(LogLevel.Information);

        builder.Services.AddHarborOpsInfrastructure(AppPaths.DatabasePath);
        builder.Services.AddSingleton(AppSettings.Load());
        builder.Services.AddSingleton<EmailNotificationService>();
        builder.Services.AddSingleton<IDialogService, DialogService>();
        builder.Services.AddSingleton<MainViewModel>();
        builder.Services.AddSingleton<MainWindow>();

        return builder.Build();
    }

    /// <summary>Saída real (menu da bandeja ou fechar sem minimizar para a bandeja).</summary>
    public async void ExitApplication()
    {
        if (_shuttingDown) return;
        _shuttingDown = true;

        var runner = _host?.Services.GetService<IScriptRunner>();
        var running = runner?.RunningTaskIds.Count ?? 0;
        if (running > 0 && MessageBox.Show(
                $"{running} script(s) em execução serão encerrados (árvore de processos). Sair mesmo assim?",
                "HarborOps", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            _shuttingDown = false;
            return;
        }

        _tray?.Dispose();
        await ShutdownHostAsync();
        Shutdown();
    }

    private async Task ShutdownHostAsync()
    {
        if (_host is null) return;
        try
        {
            // Cancela execuções (mata processos) e para o Quartz.
            _host.Services.GetService<ScriptRunnerService>()?.Dispose();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await _host.StopAsync(cts.Token);
        }
        catch (Exception ex)
        {
            LogFatal(ex, "Falha ao encerrar host");
        }
        finally
        {
            _host.Dispose();
            _host = null;
        }
    }

    private static void SignalExistingInstance()
    {
        try
        {
            using var activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
            activateEvent.Set();
        }
        catch
        {
            // Se não for possível sinalizar, encerra silenciosamente sem bloquear o usuário.
        }
    }

    private void StartActivationListener()
    {
        if (_activateEvent is null) return;
        _shutdownEvent = new ManualResetEvent(false);
        _activateListenerThread = new Thread(ListenForActivation)
        {
            Name = "HarborOps.ActivateListener",
            IsBackground = true,
        };
        _activateListenerThread.Start();
    }

    private void ListenForActivation()
    {
        var handles = new WaitHandle[] { _activateEvent!, _shutdownEvent! };
        while (true)
        {
            int signaled;
            try
            {
                signaled = WaitHandle.WaitAny(handles);
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            if (signaled != 0)
                break;

            Dispatcher.BeginInvoke(BringMainWindowToFront);
        }
    }

    private void BringMainWindowToFront()
    {
        if (_shuttingDown) return;

        if (_tray is not null)
        {
            _tray.ShowWindow();
            return;
        }

        if (MainWindow is { } window)
        {
            window.Show();
            if (window.WindowState == WindowState.Minimized)
                window.WindowState = WindowState.Normal;
            window.Activate();
            window.Topmost = true;
            window.Topmost = false;
            window.Focus();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _shutdownEvent?.Set();
        _activateListenerThread?.Join(TimeSpan.FromSeconds(1));
        _shutdownEvent?.Dispose();
        _activateEvent?.Dispose();

        _tray?.Dispose();
        if (_singleInstance is not null)
        {
            try { _singleInstance.ReleaseMutex(); } catch (ApplicationException) { }
            _singleInstance.Dispose();
        }
        base.OnExit(e);
    }

    /// <summary>
    /// Pré-carrega o assembly Accessibility usado internamente pelo WPF em ToolTips/Popups
    /// (PopupSecurityHelper.ForceMsaaToUiaBridge). Em executáveis single-file (especialmente no OneDrive
    /// ou após longos períodos na bandeja), o carregamento tardio pode falhar com FileNotFoundException.
    /// </summary>
    private void PreloadWpfDependencies()
    {
        try
        {
            Assembly.Load("Accessibility, Version=4.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35");
        }
        catch (Exception ex)
        {
            _host?.Services.GetService<ILogger<App>>()
                ?.LogWarning(ex, "Não foi possível pré-carregar o assembly Accessibility.");
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true; // mantém o app (e os agendamentos) vivo
        LogFatal(e.Exception, "Exceção não tratada na UI");

        // Bug conhecido do WPF (dotnet/wpf#7751): ForceMsaaToUiaBridge ao abrir ToolTip/Popup
        // pode lançar FileNotFoundException para Accessibility.dll. Registra no log sem travar o usuário.
        if (IsWpfAccessibilityBridgeError(e.Exception))
            return;

        // Evita reentrância e enxurrada de popups repetidos (ex.: disparados por DispatcherTimer).
        var signature = $"{e.Exception.GetType().FullName}:{e.Exception.Message}";
        var now = DateTime.UtcNow;
        if (_showingErrorDialog ||
            (signature == _lastUiErrorSignature && now - _lastUiErrorShownAtUtc < TimeSpan.FromSeconds(10)))
        {
            return;
        }

        _showingErrorDialog = true;
        _lastUiErrorSignature = signature;
        _lastUiErrorShownAtUtc = now;
        try
        {
            MessageBox.Show(
                $"Erro inesperado: {e.Exception.Message}\n\nDetalhes registrados em:\n{AppPaths.ErrorLogPath}",
                "HarborOps",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            _showingErrorDialog = false;
        }
    }

    private static bool IsWpfAccessibilityBridgeError(Exception ex) =>
        ex is System.IO.FileNotFoundException fnf
        && (fnf.FileName?.StartsWith("Accessibility", StringComparison.OrdinalIgnoreCase) == true
            || ex.StackTrace?.Contains("ForceMsaaToUiaBridge", StringComparison.Ordinal) == true);

    private void LogFatal(Exception ex, string context)
    {
        try
        {
            var logger = _host?.Services.GetService<ILogger<App>>();
            if (logger is not null) logger.LogError(ex, "{Context}", context);
            else System.IO.File.AppendAllText(AppPaths.ErrorLogPath, $"{DateTime.Now:O} [Fatal] {context}: {ex}{Environment.NewLine}");
        }
        catch
        {
            // último recurso: nada a fazer
        }
    }
}
