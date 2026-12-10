using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace LightWeb;

/// <summary>
/// Temi dell'interfaccia: ogni colore è una risorsa (DynamicResource) che viene sostituita al volo,
/// così il cambio di tema si vede subito in tutte le finestre aperte.
/// </summary>
public static class Themes
{
    public sealed record Palette(
        string Id, string Name, bool Dark,
        string TitleBg, string ToolbarBg, string PanelBg, string WindowBg,
        string Line, string Hover, string Pressed, string Subtle, string TabHover,
        string FieldBg, string FieldHover, string FieldFocus, string Track,
        string TextStrong, string TextMain, string TextDim, string TextFaint, string Link,
        string CaptionHover, string PrivateBg);

    public static readonly Palette[] All =
    {
        new("dark", "Scuro", true,
            "#1B1C1F", "#2A2B30", "#2A2B30", "#1F2023",
            "#3A3B41", "#3A3B41", "#45464D", "#34353B", "#24252A",
            "#1B1C1F", "#202125", "#151619", "#4A4B52",
            "#FFFFFF", "#E8EAED", "#9AA0A6", "#6B6F75", "#8AB4F8",
            "#33FFFFFF", "#221B30"),
        new("light", "Chiaro", false,
            "#DEE1E6", "#FFFFFF", "#FFFFFF", "#F3F4F6",
            "#DADCE0", "#E8EAED", "#DADCE0", "#F1F3F4", "#E9EBEE",
            "#F1F3F4", "#E8EAED", "#FFFFFF", "#C4C7CC",
            "#000000", "#202124", "#5F6368", "#80868B", "#1A73E8",
            "#1A000000", "#E6DDF7"),
        new("midnight", "Mezzanotte", true,
            "#0F1724", "#1A2333", "#1A2333", "#131B29",
            "#2A3548", "#2A3548", "#34405A", "#222C3F", "#182131",
            "#0F1724", "#151E2D", "#0B111B", "#3A465C",
            "#FFFFFF", "#E3E8F0", "#93A0B4", "#64718A", "#8AB4F8",
            "#33FFFFFF", "#1D1730"),
        new("black", "Nero (OLED)", true,
            "#000000", "#0E0E10", "#141416", "#0A0A0B",
            "#26262A", "#26262A", "#323238", "#1C1C1F", "#121214",
            "#000000", "#0A0A0B", "#000000", "#3A3A40",
            "#FFFFFF", "#E8EAED", "#9AA0A6", "#6B6F75", "#8AB4F8",
            "#33FFFFFF", "#160F22"),
        Derive("graphite", "Grafite", "#26282C"),
        Derive("forest", "Foresta", "#16211B"),
        Derive("ocean", "Oceano", "#0E2127"),
        Derive("wine", "Vinaccia", "#24151B"),
        Derive("coffee", "Caffè", "#221B16"),
        Derive("plum", "Prugna", "#1E1726"),
        Derive("sand", "Sabbia", "#F3ECE0"),
        Derive("mint", "Menta", "#E6F2EC"),
        Derive("lavender", "Lavanda", "#EDE9F6"),
        Derive("sky", "Cielo", "#E7EFF8"),
    };

    /// <summary>Temi creati dall'utente (Impostazioni → Aspetto), generati dal colore di sfondo.</summary>
    public static IEnumerable<Palette> Custom =>
        App.Settings.CustomThemes.Select(c => Derive(c.Id, c.Name, c.Background));

    public static Palette Find(string id) =>
        All.FirstOrDefault(t => t.Id == id) ?? Custom.FirstOrDefault(t => t.Id == id) ?? All[0];

    /// <summary>Tavolozza completa a partire da un solo colore di sfondo: chiara o scura secondo la luminosità.</summary>
    public static Palette Derive(string id, string name, string backgroundHex)
    {
        Color bg;
        try { bg = Parse(backgroundHex); } catch { bg = Parse("#1F2023"); }
        bool dark = Luma(bg) < 0.5;
        Color W = Colors.White, B = Colors.Black;
        string H(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        if (dark)
            return new(id, name, true,
                H(Mix(bg, B, 0.22)), H(Mix(bg, W, 0.06)), H(Mix(bg, W, 0.06)), H(bg),
                H(Mix(bg, W, 0.13)), H(Mix(bg, W, 0.13)), H(Mix(bg, W, 0.19)), H(Mix(bg, W, 0.09)), H(Mix(bg, W, 0.03)),
                H(Mix(bg, B, 0.22)), H(Mix(bg, B, 0.08)), H(Mix(bg, B, 0.4)), H(Mix(bg, W, 0.22)),
                "#FFFFFF", H(Mix(Parse("#E8EAED"), bg, 0.04)), H(Mix(Parse("#9AA0A6"), bg, 0.1)), H(Mix(Parse("#6B6F75"), bg, 0.15)), "#8AB4F8",
                "#33FFFFFF", H(Mix(bg, Parse("#4A2C80"), 0.3)));
        return new(id, name, false,
            H(Mix(bg, B, 0.09)), H(Mix(bg, W, 0.7)), H(Mix(bg, W, 0.7)), H(bg),
            H(Mix(bg, B, 0.12)), H(Mix(bg, B, 0.06)), H(Mix(bg, B, 0.12)), H(Mix(bg, B, 0.03)), H(Mix(bg, B, 0.05)),
            H(Mix(bg, B, 0.03)), H(Mix(bg, B, 0.07)), H(Mix(bg, W, 0.7)), H(Mix(bg, B, 0.2)),
            "#000000", H(Mix(Parse("#202124"), bg, 0.05)), H(Mix(Parse("#5F6368"), bg, 0.1)), H(Mix(Parse("#80868B"), bg, 0.1)), "#1A73E8",
            "#1A000000", H(Mix(bg, Parse("#7B4FD0"), 0.2)));
    }

    public sealed record AccentColor(string Id, string Name, string Hex);

    public static readonly AccentColor[] Accents =
    {
        new("orange", "Arancione", "#F28C38"),
        new("blue", "Blu", "#4C8DF6"),
        new("green", "Verde", "#3DBE7A"),
        new("purple", "Viola", "#A57CF5"),
        new("pink", "Rosa", "#EC6A9C"),
        new("teal", "Turchese", "#2BB5B8"),
        new("red", "Rosso", "#E5534B"),
        new("yellow", "Giallo", "#E8B931"),
        new("lime", "Lime", "#9BCB3C"),
        new("indigo", "Indaco", "#6C7BF2"),
    };

    /// <summary>Un colore d'accento libero si salva come "#RRGGBB".</summary>
    public static bool IsCustomAccent(string id) => id.StartsWith('#');

    public static AccentColor FindAccent(string id)
    {
        if (IsCustomAccent(id))
        {
            try { var c = Parse(id); return new($"custom-{c.R:X2}{c.G:X2}{c.B:X2}", "Personalizzato", $"#{c.R:X2}{c.G:X2}{c.B:X2}"); }
            catch { }
        }
        return Accents.FirstOrDefault(x => x.Id == id) ?? Accents[0];
    }

    public static Palette Current { get; private set; } = All[0];

    public static void Apply(string themeId, string accentId)
    {
        var p = Find(themeId);
        var a = FindAccent(accentId);
        Current = p;

        Set("TitleBg", p.TitleBg); Set("ToolbarBg", p.ToolbarBg); Set("PanelBg", p.PanelBg); Set("WindowBg", p.WindowBg);
        Set("Line", p.Line); Set("Hover", p.Hover); Set("Pressed", p.Pressed); Set("Subtle", p.Subtle); Set("TabHover", p.TabHover);
        Set("FieldBg", p.FieldBg); Set("FieldHover", p.FieldHover); Set("FieldFocus", p.FieldFocus); Set("Track", p.Track);
        Set("TextStrong", p.TextStrong); Set("TextMain", p.TextMain); Set("TextDim", p.TextDim); Set("TextFaint", p.TextFaint);
        Set("Link", p.Link); Set("CaptionHover", p.CaptionHover); Set("PrivateBg", p.PrivateBg);

        var accent = Parse(a.Hex);
        Set("Accent", accent);
        Set("AccentHover", Mix(accent, Colors.White, 0.18));
        Set("AccentSoft", Mix(Parse(p.TitleBg), accent, 0.18));
        Set("OnAccent", Luma(accent) > 0.42 ? Parse("#1B1C1F") : Colors.White); // testo leggibile anche su accenti scuri

        foreach (Window w in Application.Current.Windows) ApplyTitleBar(w);
    }

    /// <summary>Bordo e barra del titolo di Windows chiari o scuri come il tema.</summary>
    public static void ApplyTitleBar(Window w)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        if (hwnd == IntPtr.Zero) return;
        int dark = Current.Dark ? 1 : 0;
        DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>
    /// Colore di fondo delle pagine mentre si caricano: quello del tema (scuro con i temi scuri),
    /// così aprire una scheda o cambiare pagina non fa lampi bianchi.
    /// </summary>
    public static Color PageLoadingColor =>
        App.Settings.NightMode ? Color.FromRgb(0x1B, 0x1C, 0x1F) : Parse(Current.WindowBg);

    public static Brush Brush(string key) => (Brush)Application.Current.Resources[key];

    /// <summary>Colore come stringa CSS (per la pagina Nuova scheda).</summary>
    public static string Css(string key) =>
        Brush(key) is SolidColorBrush b ? $"#{b.Color.R:X2}{b.Color.G:X2}{b.Color.B:X2}" : "#000000";

    static void Set(string key, string hex) => Set(key, Parse(hex));

    static void Set(string key, Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        Application.Current.Resources[key] = b;
    }

    public static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    public static double Luma(Color c) => (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255;

    public static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
}
