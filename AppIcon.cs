using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LightWeb;

/// <summary>
/// Icona dell'app del colore d'accento scelto: l'icona originale (arancione) viene ricolorata,
/// poi usata per le finestre (barra delle applicazioni, Alt+Tab) e per i collegamenti
/// sul desktop, nel menu Start e sulla barra delle applicazioni.
/// </summary>
public static class AppIcon
{
    static string Folder => Path.Combine(AppSettings.Dir, "icons");

    /// <summary>Icona corrente per le finestre (null finché non è pronta: resta quella originale).</summary>
    public static ImageSource? Current { get; private set; }

    static string? _currentPath;

    /// <summary>Crea (se serve) l'icona del colore d'accento e la applica a finestre e collegamenti.</summary>
    public static void Apply(string accentId)
    {
        try
        {
            var accent = Themes.FindAccent(accentId);
            var path = Path.Combine(Folder, $"LightWeb-{accent.Id}.ico");
            if (!File.Exists(path))
            {
                Directory.CreateDirectory(Folder);
                WriteIco(path, (Color)ColorConverter.ConvertFromString(accent.Hex));
            }
            _currentPath = path;
            var decoder = new IconBitmapDecoder(new Uri(path), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            Current = decoder.Frames.OrderByDescending(f => f.PixelWidth).First();
            foreach (Window w in Application.Current.Windows) w.Icon = Current;
            // Una copia con un'altra cartella dati (prova o versione portatile) non tocca i collegamenti installati.
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("LIGHTWEB_DATA")))
            {
                bool original = accent.Id == Themes.Accents[0].Id; // arancione: l'icona del programma stesso
                _ = Task.Run(() => UpdateShortcuts(original ? null : path));
            }
        }
        catch (Exception ex) { App.Log(ex); }
    }

    // ================================================================== Ricolorazione

    static void WriteIco(string path, Color accent)
    {
        var source = new IconBitmapDecoder(new Uri("pack://application:,,,/Assets/LightWeb.ico"),
            BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        // Si porta l'arancione originale verso l'accento: tinta, saturazione e luminosità.
        RgbToHsl((Color)ColorConverter.ConvertFromString(Themes.Accents[0].Hex), out var h0, out var s0, out var l0);
        RgbToHsl(accent, out var targetHue, out var sa, out var la);
        double shift = targetHue - h0, satScale = sa / s0, lumShift = la - l0;

        var images = new List<(int Size, byte[] Png)>();
        foreach (var frame in source.Frames.GroupBy(f => f.PixelWidth).Select(g => g.First()).OrderBy(f => f.PixelWidth))
        {
            var bmp = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
            int w = bmp.PixelWidth, h = bmp.PixelHeight, stride = w * 4;
            var px = new byte[stride * h];
            bmp.CopyPixels(px, stride, 0);
            for (int i = 0; i < px.Length; i += 4)
            {
                if (px[i + 3] == 0) continue;
                var c = Color.FromRgb(px[i + 2], px[i + 1], px[i]);
                RgbToHsl(c, out var hue, out var sat, out var lum);
                if (sat < 0.05) continue; // il fulmine bianco resta bianco
                // sui bordi (pixel misti col bianco) la correzione si attenua, per non sporcare il fulmine
                double k = Math.Min(1, sat / 0.5);
                var n = HslToRgb(hue + shift, Math.Clamp(sat * (1 + (satScale - 1) * k), 0, 1), Math.Clamp(lum + lumShift * k, 0, 1));
                px[i + 2] = n.R; px[i + 1] = n.G; px[i] = n.B;
            }
            var recolored = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, stride);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(recolored));
            using var ms = new MemoryStream();
            enc.Save(ms);
            images.Add((w, ms.ToArray()));
        }

        // File .ico con immagini PNG (supportato da Windows Vista in poi)
        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs);
        bw.Write((ushort)0); bw.Write((ushort)1); bw.Write((ushort)images.Count);
        int offset = 6 + 16 * images.Count;
        foreach (var (size, png) in images)
        {
            bw.Write((byte)(size >= 256 ? 0 : size)); bw.Write((byte)(size >= 256 ? 0 : size));
            bw.Write((byte)0); bw.Write((byte)0);
            bw.Write((ushort)1); bw.Write((ushort)32);
            bw.Write(png.Length); bw.Write(offset);
            offset += png.Length;
        }
        foreach (var (_, png) in images) bw.Write(png);
    }

    static void RgbToHsl(Color c, out double h, out double s, out double l)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        l = (max + min) / 2;
        if (d < 1e-9) { h = 0; s = 0; return; }
        s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
        h = max == r ? (g - b) / d + (g < b ? 6 : 0) : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
        h *= 60;
    }

    static Color HslToRgb(double h, double s, double l)
    {
        h = ((h % 360) + 360) % 360 / 360;
        double q = l < 0.5 ? l * (1 + s) : l + s - l * s, p = 2 * l - q;
        static double Hue(double p, double q, double t)
        {
            if (t < 0) t += 1;
            if (t > 1) t -= 1;
            if (t < 1.0 / 6) return p + (q - p) * 6 * t;
            if (t < 0.5) return q;
            if (t < 2.0 / 3) return p + (q - p) * (2.0 / 3 - t) * 6;
            return p;
        }
        byte B(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);
        return Color.FromRgb(B(Hue(p, q, h + 1.0 / 3)), B(Hue(p, q, h)), B(Hue(p, q, h - 1.0 / 3)));
    }

    // ================================================================== Collegamenti

    [DllImport("shell32.dll")]
    static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

    /// <summary>
    /// Cambia l'icona dei collegamenti a LightWeb (desktop, menu Start, barra delle applicazioni).
    /// L'installer li ricrea a ogni aggiornamento: per questo si controlla a ogni avvio.
    /// </summary>
    /// <param name="icoPath">null = icona originale, quella dentro LightWeb.exe.</param>
    static void UpdateShortcuts(string? icoPath)
    {
        try
        {
            var folders = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar"),
            };
            var type = Type.GetTypeFromProgID("WScript.Shell");
            if (type == null) return;
            dynamic shell = Activator.CreateInstance(type)!;
            bool changed = false;
            foreach (var folder in folders.Where(Directory.Exists))
            {
                foreach (var lnk in Directory.EnumerateFiles(folder, "*.lnk", SearchOption.TopDirectoryOnly)
                             .Concat(Directory.EnumerateDirectories(folder).SelectMany(d => SafeLnks(d))))
                {
                    try
                    {
                        dynamic sc = shell.CreateShortcut(lnk);
                        string target = sc.TargetPath ?? "";
                        if (!target.EndsWith("LightWeb.exe", StringComparison.OrdinalIgnoreCase)) continue;
                        string wanted = (icoPath ?? target) + ",0";
                        if (string.Equals((string)sc.IconLocation, wanted, StringComparison.OrdinalIgnoreCase)) continue;
                        sc.IconLocation = wanted;
                        sc.Save();
                        changed = true;
                    }
                    catch { }
                }
            }
            if (changed) SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); // SHCNE_ASSOCCHANGED: Windows ridisegna le icone
        }
        catch (Exception ex) { App.Log(ex); }
    }

    static IEnumerable<string> SafeLnks(string dir)
    {
        try { return Directory.GetFiles(dir, "*.lnk"); } catch { return Array.Empty<string>(); }
    }
}
