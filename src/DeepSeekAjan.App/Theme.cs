using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace DeepSeekAjan.App;

/// <summary>Two neutrals (Pane, Surface) per Windows light/dark, plus text shades. The accent lives in App.xaml.</summary>
public static class Theme
{
    public static bool IsDark { get; private set; }

    public static bool SystemIsDark()
    {
        using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return k?.GetValue("AppsUseLightTheme") is int v && v == 0;
    }

    public static void Apply()
    {
        IsDark = SystemIsDark();
        var r = Application.Current.Resources;
        void Set(string key, string hex) => r[key] = Freeze(new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)));
        if (IsDark)
        {
            Set("Pane", "#E61C1C1E");        // over Mica
            Set("Surface", "#2C2C2E");
            Set("SurfaceHover", "#1AFFFFFF");
            Set("Text", "#F5F5F7");
            Set("TextSecondary", "#98989D");
            Set("Divider", "#1FFFFFFF");
            Set("DiffAdd", "#3330D158");
            Set("DiffDel", "#33FF453A");
            Set("WindowFallback", "#1C1C1E");
        }
        else
        {
            Set("Pane", "#EBFFFFFF");
            Set("Surface", "#F2F2F7");
            Set("SurfaceHover", "#0F000000");
            Set("Text", "#1D1D1F");
            Set("TextSecondary", "#6E6E73");
            Set("Divider", "#14000000");
            Set("DiffAdd", "#2234C759");
            Set("DiffDel", "#22FF3B30");
            Set("WindowFallback", "#F5F5F7");
        }
    }

    static Brush Freeze(Brush b) { b.Freeze(); return b; }

    // --- DWM: Mica, rounded corners, dark title bar ---
    const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
    const int DWMWA_MICA_EFFECT = 1029;
    const int DWMWCP_ROUND = 2;
    const int DWMSBT_MAINWINDOW = 2;

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>True when Mica is on; otherwise the caller paints a solid background.</summary>
    public static bool ApplyBackdrop(Window w)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        int dark = IsDark ? 1 : 0;
        DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        int corner = DWMWCP_ROUND;
        DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));

        var build = Environment.OSVersion.Version.Build;
        if (build < 22000) return false;
        HwndSource.FromHwnd(hwnd)!.CompositionTarget.BackgroundColor = Colors.Transparent;
        if (build >= 22621)
        {
            int backdrop = DWMSBT_MAINWINDOW;
            return DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int)) == 0;
        }
        int on = 1;
        return DwmSetWindowAttribute(hwnd, DWMWA_MICA_EFFECT, ref on, sizeof(int)) == 0;
    }
}
