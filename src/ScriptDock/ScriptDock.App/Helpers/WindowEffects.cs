using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace ScriptDock.App.Helpers;

/// <summary>Barra de título escura nativa (Windows 10 20H1+ / Windows 11) via DWM.</summary>
public static class WindowEffects
{
    private const int DwmwaUseImmersiveDarkMode = 20;       // Win10 20H1+ / Win11
    private const int DwmwaUseImmersiveDarkModeOld = 19;    // Win10 1809–1909
    private const int DwmwaWindowCornerPreference = 33;     // Win11: cantos arredondados
    private const int DwmwcpRound = 2;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    /// <summary>Chamar em SourceInitialized (HWND já existe).</summary>
    public static void ApplyDarkTitleBar(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        var on = 1;
        if (DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref on, sizeof(int)) != 0)
            DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkModeOld, ref on, sizeof(int));

        var corner = DwmwcpRound;
        DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref corner, sizeof(int)); // ignorado no Win10
    }

    /// <summary>Aplica tema escuro na barra de título de qualquer janela criada pelo app.</summary>
    public static void Register(Window window) =>
        window.SourceInitialized += (_, _) => ApplyDarkTitleBar(window);
}
