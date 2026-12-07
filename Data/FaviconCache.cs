using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LightWeb.Data;

/// <summary>Salva su disco l'icona di ogni sito visitato, per mostrarla nella barra dei preferiti.</summary>
public static class FaviconCache
{
    static readonly string Dir = Path.Combine(AppSettings.Dir, "favicons");
    static readonly Dictionary<string, ImageSource?> Memory = new();

    static string Key(string host) => AppSettings.SiteKey(host.ToLowerInvariant());

    public static void Save(string host, byte[] png)
    {
        if (host.Length == 0 || png.Length == 0) return;
        var key = Key(host);
        Memory.Remove(key);
        _ = Task.Run(() =>
        {
            try { Directory.CreateDirectory(Dir); File.WriteAllBytes(Path.Combine(Dir, key + ".png"), png); } catch { }
        });
    }

    public static ImageSource? Get(string host)
    {
        if (host.Length == 0) return null;
        var key = Key(host);
        if (Memory.TryGetValue(key, out var img)) return img;
        img = null;
        try
        {
            var path = Path.Combine(Dir, key + ".png");
            if (File.Exists(path)) img = FromBytes(File.ReadAllBytes(path));
        }
        catch { }
        Memory[key] = img;
        return img;
    }

    public static ImageSource? FromBytes(byte[] data)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = new MemoryStream(data);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }
}
