using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace LightWeb;

public enum StartupMode { HomePage, Restore }

public sealed class AppSettings
{
    /// <summary>Cartella dei dati. LIGHTWEB_DATA permette di usarne un'altra (utile per prove o versione portatile).</summary>
    public static string Dir { get; } =
        Environment.GetEnvironmentVariable("LIGHTWEB_DATA") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LightWeb");

    static string FilePath => Path.Combine(Dir, "settings.json");

    // --- Generale
    public string HomePage { get; set; } = "https://www.google.com";
    public StartupMode Startup { get; set; } = StartupMode.HomePage;
    public List<string> LastSession { get; set; } = new();
    public bool ShowBookmarksBar { get; set; } = true;
    /// <summary>Dopo quanti minuti in background una scheda va a riposo (0 = mai).</summary>
    public int SleepTabsAfterMinutes { get; set; } = 0;
    /// <summary>Versione del file delle impostazioni (per cambiare i default di chi aggiorna).</summary>
    public int SettingsVersion { get; set; }
    const int CurrentSettingsVersion = 2;
    /// <summary>La nuova scheda mostra le scorciatoie rapide (altrimenti apre la pagina iniziale).</summary>
    public bool NewTabShortcuts { get; set; } = true;
    /// <summary>Scorciatoie della pagina Nuova scheda (null = non ancora create: si parte dai siti più visitati).</summary>
    public List<QuickLink>? QuickLinks { get; set; }

    // --- Aspetto
    public string Theme { get; set; } = "dark";
    /// <summary>Id di un colore predefinito oppure "#RRGGBB" per un colore scelto liberamente.</summary>
    public string Accent { get; set; } = "orange";
    public List<CustomTheme> CustomThemes { get; set; } = new();
    /// <summary>Modalità notturna: pagine web scure (quelle chiare vengono scurite).</summary>
    public bool NightMode { get; set; }

    // --- Ricerca
    public string SearchEngine { get; set; } = "google";
    /// <summary>Indirizzo del motore personalizzato, con %s al posto della ricerca.</summary>
    public string CustomSearchUrl { get; set; } = "";

    // --- Download
    public string DownloadDir { get; set; } = KnownFolders.Downloads;
    public bool AskDownloadLocation { get; set; }

    // --- Protezione
    public bool AdblockEnabled { get; set; } = true;
    public bool CosmeticFiltering { get; set; } = true;
    public bool StrictTracking { get; set; } = true;
    /// <summary>Clicca da solo "Rifiuta" sui banner dei cookie.</summary>
    public bool AutoRejectCookies { get; set; } = true;
    public HashSet<string> ShieldsDownSites { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    // --- Sincronizzazione (queste tre restano di questo PC: non vengono sincronizzate)
    /// <summary>Cartella condivisa (Google Drive, Syncthing, Dropbox…). Vuota = sincronizzazione spenta.</summary>
    public string SyncFolder { get; set; } = "";
    public string DeviceId { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string DeviceName { get; set; } = Environment.MachineName;

    public static string SiteKey(string host) =>
        host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host;

    public bool IsShieldDown(string host) => host.Length > 0 && ShieldsDownSites.Contains(SiteKey(host));

    public void SetShield(string host, bool up)
    {
        if (host.Length == 0) return;
        if (up) ShieldsDownSites.Remove(SiteKey(host)); else ShieldsDownSites.Add(SiteKey(host));
    }

    public string SearchUrlFor(string query) =>
        SearchEngines.Template(this).Replace("%s", Uri.EscapeDataString(query));

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath) && JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) is { } s)
            {
                s.ShieldsDownSites = new HashSet<string>(s.ShieldsDownSites, StringComparer.OrdinalIgnoreCase);
                if (string.IsNullOrWhiteSpace(s.DownloadDir)) s.DownloadDir = KnownFolders.Downloads;
                if (s.SettingsVersion < 2)
                {
                    // Versione 2: le schede restano sempre attive (prima andavano a riposo dopo 30 minuti).
                    s.SleepTabsAfterMinutes = 0;
                    s.AutoRejectCookies = true;
                }
                s.SettingsVersion = CurrentSettingsVersion;
                return s;
            }
        }
        catch { /* file corrotto: si riparte dai default */ }
        return new AppSettings { SettingsVersion = CurrentSettingsVersion };
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}

public sealed class QuickLink
{
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
}

/// <summary>Tema creato dall'utente: il resto della tavolozza si ricava dallo sfondo.</summary>
public sealed class CustomTheme
{
    public string Id { get; set; } = "custom-" + Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "Il mio tema";
    public string Background { get; set; } = "#1F2023";
    public string Accent { get; set; } = "#4C8DF6";
}

public sealed record SearchEngine(string Id, string Name, string Url);

public static class SearchEngines
{
    public static readonly SearchEngine[] All =
    {
        new("google", "Google", "https://www.google.com/search?q=%s"),
        new("bing", "Bing", "https://www.bing.com/search?q=%s"),
        new("duckduckgo", "DuckDuckGo", "https://duckduckgo.com/?q=%s"),
        new("brave", "Brave Search", "https://search.brave.com/search?q=%s"),
        new("ecosia", "Ecosia", "https://www.ecosia.org/search?q=%s"),
        new("startpage", "Startpage", "https://www.startpage.com/do/search?q=%s"),
        new("qwant", "Qwant", "https://www.qwant.com/?q=%s"),
    };

    static bool UseCustom(AppSettings s) => s.SearchEngine == "custom" && s.CustomSearchUrl.Contains("%s");

    public static string Template(AppSettings s) =>
        UseCustom(s) ? s.CustomSearchUrl : (All.FirstOrDefault(e => e.Id == s.SearchEngine) ?? All[0]).Url;

    public static string Name(AppSettings s)
    {
        if (UseCustom(s))
            return Uri.TryCreate(s.CustomSearchUrl.Replace("%s", "x"), UriKind.Absolute, out var u) ? AppSettings.SiteKey(u.Host) : "motore personalizzato";
        return (All.FirstOrDefault(e => e.Id == s.SearchEngine) ?? All[0]).Name;
    }
}

public static class KnownFolders
{
    [DllImport("shell32.dll")]
    static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);

    /// <summary>La vera cartella Download dell'utente (anche se spostata, per esempio su un altro disco).</summary>
    public static string Downloads
    {
        get
        {
            try
            {
                if (SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out var p) == 0)
                {
                    var s = Marshal.PtrToStringUni(p);
                    Marshal.FreeCoTaskMem(p);
                    if (!string.IsNullOrEmpty(s)) return s;
                }
            }
            catch { }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }
    }
}
