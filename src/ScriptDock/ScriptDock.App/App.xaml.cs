using System.Windows;
using System.Windows.Threading;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ScriptDock.App.Services;
using ScriptDock.App.ViewModels;
using ScriptDock.App.Views;
using ScriptDock.Core.Abstractions;
using ScriptDock.Infrastructure;
using ScriptDock.Infrastructure.Data;
using ScriptDock.Infrastructure.Execution;

namespace ScriptDock.App;

/// <summary>
/// Composition root. Sobe o Generic Host (DI, logging, Quartz como hosted service),
/// migra o banco, agenda os scripts e mostra a janela (ou só o ícone na bandeja).
/// </summary>
public partial class App : Application
{
    private const string MutexName = @"Local\ScriptDock.SingleInstance";

    private Mutex? _singleInstance;
    private IHost? _host;
    private TrayIconService? _tray;
    private bool _shuttingDown;

    public static IServiceProvider Services => ((App)Current)._host!.Services;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstance = new Mutex(initiallyOwned: true, MutexName, out var isFirst);
        if (!isFirst)
        {
            MessageBox.Show("O ScriptDock já está em execução. Verifique o ícone na bandeja do sistema.",
                "ScriptDock", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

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

            var dbFactory = _host.Services.GetRequiredService<IDbContextFactory<ScriptDockDbContext>>();
            await using (var db = await dbFactory.CreateDbContextAsync())
                await DatabaseInitializer.InitializeAsync(db);

            await _host.StartAsync(); // inicia o scheduler Quartz
            await _host.Services.GetRequiredService<ISchedulerService>().ScheduleAllAsync();

            var settings = _host.Services.GetRequiredService<AppSettings>();
            var mainVm = _host.Services.GetRequiredService<MainViewModel>();
            var window = _host.Services.GetRequiredService<MainWindow>();
            MainWindow = window;

            _tray = new TrayIconService(window, mainVm, ExitApplication);
            await mainVm.LoadAsync();

            var startHidden = settings.StartMinimized || e.Args.Contains("--minimized", StringComparer.OrdinalIgnoreCase);
            if (startHidden) _tray.ShowBalloon("ScriptDock", "Rodando na bandeja. Agendamentos ativos.", false);
            else window.Show();
        }
        catch (Exception ex)
        {
            LogFatal(ex, "Falha na inicialização");
            MessageBox.Show($"Falha ao iniciar o ScriptDock:\n\n{ex.Message}\n\nDetalhes em {AppPaths.ErrorLogPath}",
                "ScriptDock", MessageBoxButton.OK, MessageBoxImage.Error);
            await ShutdownHostAsync();
            Shutdown(1);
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

        builder.Services.AddScriptDockInfrastructure(AppPaths.DatabasePath);
        builder.Services.AddSingleton(AppSettings.Load());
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
                "ScriptDock", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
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

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        if (_singleInstance is not null)
        {
            try { _singleInstance.ReleaseMutex(); } catch (ApplicationException) { }
            _singleInstance.Dispose();
        }
        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogFatal(e.Exception, "Exceção não tratada na UI");
        MessageBox.Show($"Erro inesperado: {e.Exception.Message}", "ScriptDock", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true; // mantém o app (e os agendamentos) vivo
    }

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
