// =============================================================================
//  DarkTitleBar.cs — Pinta a barra de título do Windows (minimizar/fechar)
//  com a cor do app em todas as janelas, em vez do branco padrão.
// =============================================================================

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace D365Assistant.Views.Theme;

public static class DarkTitleBar
{
    private const int UseImmersiveDarkMode = 20; // Windows 10 20H1+ e 11
    private const int CaptionColor = 35;         // Windows 11
    private const int TextColor = 36;            // Windows 11

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>Vale para toda janela que abrir (principal, diálogos, cofre...).</summary>
    public static void Register() =>
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((s, _) => Apply((Window)s)));

    public static void Apply(Window w)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        if (hwnd == IntPtr.Zero) return;
        var on = 1;
        DwmSetWindowAttribute(hwnd, UseImmersiveDarkMode, ref on, sizeof(int));
        // No Windows 10 as duas abaixo são ignoradas: fica só o modo escuro padrão.
        var caption = ColorRef(AppTheme.Sidebar);
        DwmSetWindowAttribute(hwnd, CaptionColor, ref caption, sizeof(int));
        var text = ColorRef(AppTheme.Text);
        DwmSetWindowAttribute(hwnd, TextColor, ref text, sizeof(int));
    }

    private static int ColorRef(System.Windows.Media.Color c) => c.R | (c.G << 8) | (c.B << 16); // COLORREF = 0x00BBGGRR
}
