using System.Windows;
using System.Windows.Media;

namespace XtreamLive.Services;

/// <summary>
/// Dark color themes + accent colors. Brushes are swapped in the application resources;
/// every XAML reference uses DynamicResource, so changes apply instantly.
/// </summary>
public static class ThemeService
{
    public sealed record Theme(string Name, string Bg, string Panel, string Panel2, string Border, string Hover, string Selected, string Menu);
    public sealed record Accent(string Name, string Color, string Hover, string Soft);

    public static readonly Theme[] Themes =
    {
        new("Graphite", "#121418", "#181B20", "#1F232A", "#2A2F37", "#242932", "#2B3340", "#20252D"),
        new("Midnight blue", "#0B1220", "#0F1A2E", "#15223A", "#22314D", "#1A2843", "#22365A", "#14203A"),
        new("Pure black (OLED)", "#000000", "#0A0A0A", "#141414", "#232323", "#1A1A1A", "#262626", "#121212"),
        new("Slate", "#1A1D23", "#21252C", "#282D35", "#363C46", "#2D323B", "#343B47", "#262A31"),
    };

    public static readonly Accent[] Accents =
    {
        new("Blue", "#3B82F6", "#2F6FE0", "#1B2A44"),
        new("Purple", "#8B5CF6", "#7C4DEB", "#2A2044"),
        new("Green", "#22C55E", "#1EAE53", "#163020"),
        new("Orange", "#F97316", "#E5640C", "#3A2414"),
        new("Red", "#EF4444", "#DC3535", "#3A1A1C"),
        new("Teal", "#14B8A6", "#0FA192", "#123330"),
    };

    public static Theme CurrentTheme => Themes.FirstOrDefault(t => t.Name == SettingsStore.Current.Theme) ?? Themes[0];
    public static Accent CurrentAccent => Accents.FirstOrDefault(a => a.Name == SettingsStore.Current.Accent) ?? Accents[0];

    public static void Apply()
    {
        var t = CurrentTheme;
        var a = CurrentAccent;
        Set("BgBrush", t.Bg);
        Set("PanelBrush", t.Panel);
        Set("Panel2Brush", t.Panel2);
        Set("BorderBrush", t.Border);
        Set("HoverBrush", t.Hover);
        Set("SelectedBrush", t.Selected);
        Set("MenuBrush", t.Menu);
        Set("AccentBrush", a.Color);
        Set("AccentHoverBrush", a.Hover);
        Set("AccentSoftBrush", a.Soft);
    }

    public static void SetTheme(string name) { SettingsStore.Current.Theme = name; SettingsStore.Save(); Apply(); }
    public static void SetAccent(string name) { SettingsStore.Current.Accent = name; SettingsStore.Save(); Apply(); }

    private static void Set(string key, string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        Application.Current.Resources[key] = b;
    }
}
