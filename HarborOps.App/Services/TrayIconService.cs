using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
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
        var bg = new SolidColorBrush(Color.FromRgb(0x1E, 0x22, 0x2A));
        var hoverBg = new SolidColorBrush(Color.FromRgb(0x2D, 0x33, 0x3F));
        var border = new SolidColorBrush(Color.FromRgb(0x3A, 0x41, 0x4F));
        var fg = new SolidColorBrush(Color.FromRgb(0xF1, 0xF5, 0xF9));
        var sepBrush = new SolidColorBrush(Color.FromRgb(0x33, 0x3B, 0x48));

        var menuTemplate = new ControlTemplate(typeof(ContextMenu));
        var menuBorder = new FrameworkElementFactory(typeof(Border));
        menuBorder.SetValue(Border.BackgroundProperty, bg);
        menuBorder.SetValue(Border.BorderBrushProperty, border);
        menuBorder.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        menuBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        menuBorder.SetValue(Border.PaddingProperty, new Thickness(4));
        var itemsPresenter = new FrameworkElementFactory(typeof(ItemsPresenter));
        menuBorder.AppendChild(itemsPresenter);
        menuTemplate.VisualTree = menuBorder;

        var itemTemplate = new ControlTemplate(typeof(MenuItem));
        var itemBorder = new FrameworkElementFactory(typeof(Border));
        itemBorder.Name = "Bd";
        itemBorder.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        itemBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
        itemBorder.SetValue(Border.PaddingProperty, new Thickness(12, 7, 16, 7));
        var contentPresenter = new FrameworkElementFactory(typeof(ContentPresenter));
        contentPresenter.SetValue(ContentPresenter.ContentSourceProperty, "Header");
        contentPresenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        itemBorder.AppendChild(contentPresenter);
        itemTemplate.VisualTree = itemBorder;

        var hoverTrigger = new Trigger { Property = MenuItem.IsHighlightedProperty, Value = true };
        hoverTrigger.Setters.Add(new Setter(Border.BackgroundProperty, hoverBg, "Bd"));
        itemTemplate.Triggers.Add(hoverTrigger);

        var sepTemplate = new ControlTemplate(typeof(Separator));
        var sepLine = new FrameworkElementFactory(typeof(Border));
        sepLine.SetValue(Border.BackgroundProperty, sepBrush);
        sepLine.SetValue(FrameworkElement.HeightProperty, 1.0);
        sepLine.SetValue(FrameworkElement.MarginProperty, new Thickness(8, 4, 8, 4));
        sepLine.SetValue(UIElement.SnapsToDevicePixelsProperty, true);
        sepTemplate.VisualTree = sepLine;

        var menu = new ContextMenu
        {
            Template = menuTemplate,
            Foreground = fg,
            HasDropShadow = true,
        };

        var open = new MenuItem
        {
            Header = "Abrir HarborOps",
            FontWeight = FontWeights.SemiBold,
            Foreground = fg,
            Template = itemTemplate,
        };
        open.Click += (_, _) => ShowWindow();

        var sep = new Separator { Template = sepTemplate };

        var exit = new MenuItem
        {
            Header = "Sair",
            Foreground = fg,
            Template = itemTemplate,
        };
        exit.Click += (_, _) => _exit();

        menu.Items.Add(open);
        menu.Items.Add(sep);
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
