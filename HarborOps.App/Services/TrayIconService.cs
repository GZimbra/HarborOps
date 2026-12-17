using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Hardcodet.Wpf.TaskbarNotification;
using HarborOps.App.ViewModels;

namespace HarborOps.App.Services;

/// <summary>
/// Ícone na bandeja. Criado em código (não no XAML da janela) para existir mesmo quando
/// o app inicia escondido. Fechar/minimizar a janela apenas a esconde se MinimizeToTray estiver ativo.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private readonly Window _window;
    private readonly MainViewModel _vm;
    private readonly Action _exit;
    private readonly TaskbarIcon _icon;
    private bool _hintShown;
    private int? _lastNotifiedScriptId;

    public TrayIconService(Window window, MainViewModel vm, Action exit)
    {
        _window = window;
        _vm = vm;
        _exit = exit;

        _icon = new TaskbarIcon
        {
            IconSource = new BitmapImage(new Uri("pack://application:,,,/Assets/harborops.ico")),
            ToolTipText = "HarborOps",
            ContextMenu = BuildMenu(),
            NoLeftClickDelay = true,
        };
        _icon.TrayMouseDoubleClick += (_, _) => ShowWindow();
        _icon.TrayLeftMouseUp += (_, _) => ShowWindow();
        _icon.TrayBalloonTipClicked += (_, _) =>
        {
            ShowWindow();
            if (_lastNotifiedScriptId is { } id)
                _vm.OpenLogById(id);
        };

        _window.Closing += OnWindowClosing;
        _window.StateChanged += OnWindowStateChanged;
        _vm.Notify += (title, msg, isError, scriptId) =>
        {
            _lastNotifiedScriptId = scriptId;
            ShowBalloon(title, msg, isError);
            if (isError) WindowsNotificationHelper.TryPlayAlertSound();
        };
    }

    public void ShowBalloon(string title, string message, bool isError) =>
        _icon.ShowBalloonTip(title, message, isError ? BalloonIcon.Error : BalloonIcon.Info);

    private ContextMenu BuildMenu()
    {
        var menu = new ContextMenu();
        var open = new MenuItem { Header = "Abrir HarborOps", FontWeight = FontWeights.SemiBold };
        open.Click += (_, _) => ShowWindow();
        var exit = new MenuItem { Header = "Sair" };
        exit.Click += (_, _) => _exit();
        menu.Items.Add(open);
        menu.Items.Add(new Separator());
        menu.Items.Add(exit);
        return menu;
    }

    public void ShowWindow()
    {
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
        _window.Topmost = true;  // traz para frente mesmo com foco em outro app
        _window.Topmost = false;
        _window.Focus();
    }

    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_vm.MinimizeToTray)
        {
            e.Cancel = true;
            HideToTray();
        }
        else
        {
            e.Cancel = true;
            _exit();
        }
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        if (_window.WindowState == WindowState.Minimized && _vm.MinimizeToTray) HideToTray();
    }

    private void HideToTray()
    {
        _window.Hide();
        if (_hintShown) return;
        _hintShown = true;
        ShowBalloon("HarborOps continua rodando", "Agendamentos seguem ativos. Clique no ícone para abrir.", false);
    }

    public void Dispose()
    {
        _window.Closing -= OnWindowClosing;
        _window.StateChanged -= OnWindowStateChanged;
        _icon.Dispose();
    }
}
