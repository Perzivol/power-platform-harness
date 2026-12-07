using System.Windows;
using System.Windows.Media;

namespace Harness.Shell;

/// <summary>
/// Title-bar palette. Mirrors the CSS variables in wwwroot/shared/shell.css so the WPF
/// chrome and the HTML content look like one surface.
/// </summary>
public static class ShellTheme
{
    public static void Apply(ResourceDictionary r, bool dark)
    {
        Set(r, "Shell.Background", dark ? "#141519" : "#F3F4F7");
        Set(r, "Shell.TitleBar", dark ? "#141519" : "#F3F4F7");
        Set(r, "Shell.Foreground", dark ? "#ECEDF0" : "#1B1E24");
        Set(r, "Shell.Subtle", dark ? "#9097A3" : "#5E6572");
        Set(r, "Shell.Hover", dark ? "#1FFFFFFF" : "#12000000");
        Set(r, "Shell.Pressed", dark ? "#2EFFFFFF" : "#1F000000");
        Set(r, "Shell.Border", dark ? "#2A2D35" : "#E1E3E8");
        Set(r, "Shell.Pill", dark ? "#1E2026" : "#FFFFFF");
        Set(r, "Shell.PillHover", dark ? "#262930" : "#F7F8FA");
        r["Shell.BackgroundColor"] = (Color)ColorConverter.ConvertFromString(dark ? "#141519" : "#F3F4F7");
        r["Shell.BorderColor"] = (Color)ColorConverter.ConvertFromString(dark ? "#2A2D35" : "#D9DCE2");
        r["Shell.IsDark"] = dark;
    }

    public static bool IsDark(ResourceDictionary r) => r["Shell.IsDark"] is true;

    public static Color Parse(string? hex, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(hex)) return fallback;
        try { return (Color)ColorConverter.ConvertFromString(hex); }
        catch (FormatException) { return fallback; }
    }

    private static void Set(ResourceDictionary r, string key, string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        r[key] = brush;
    }
}
