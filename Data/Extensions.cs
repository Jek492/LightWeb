using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Web.WebView2.Core;

namespace LightWeb.Data;

/// <summary>Estensione installata in LightWeb (cartella spacchettata dentro Dati\Extensions).</summary>
public sealed class InstalledExtension
{
    /// <summary>Id dato dal motore (cambia con la cartella, non è quello del Web Store).</summary>
    public string Id { get; set; } = "";
    public string Folder { get; set; } = "";
    /// <summary>Id del Chrome Web Store (vuoto per quelle caricate da una cartella).</summary>
    public string StoreId { get; set; } = "";
}

/// <summary>
/// Estensioni di Chrome: si installano dal Chrome Web Store (indirizzo o id) o da una cartella spacchettata.
/// Il motore (WebView2) le carica nel profilo; LightWeb mostra l'elenco, i pulsanti e le finestrelle (popup).
/// </summary>
public static class Extensions
{
    public static string Dir => Path.Combine(AppSettings.Dir, "Extensions");

    static readonly HttpClient Http = CreateClient();
    static HttpClient CreateClient()
    {
        var h = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true }) { Timeout = TimeSpan.FromSeconds(60) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36");
        return h;
    }

    static readonly Regex StoreIdRe = new(@"(?:^|/)([a-p]{32})(?:[/?#]|$)", RegexOptions.Compiled);

    /// <summary>Id del Web Store da un indirizzo (chromewebstore.google.com/detail/nome/ID) o dall'id stesso.</summary>
    public static string? StoreIdOf(string input)
    {
        input = input.Trim();
        if (Regex.IsMatch(input, "^[a-p]{32}$")) return input;
        if (!input.Contains("chromewebstore.google.com") && !input.Contains("chrome.google.com/webstore")) return null;
        var m = StoreIdRe.Match(input);
        return m.Success ? m.Groups[1].Value : null;
    }

    public static bool IsStorePage(string url) =>
        StoreIdOf(url) != null && (url.Contains("chromewebstore.google.com/detail/") || url.Contains("chrome.google.com/webstore/detail/"));

    /// <summary>Scarica l'estensione dal Web Store e la spacchetta. Restituisce la cartella.</summary>
    public static async Task<string> DownloadFromStoreAsync(string storeId)
    {
        var url = "https://clients2.google.com/service/update2/crx?response=redirect&prodversion=130.0.0.0&acceptformat=crx2,crx3" +
                  "&x=id%3D" + storeId + "%26uc";
        var bytes = await Http.GetByteArrayAsync(url);
        var zipStart = ZipOffset(bytes);
        var folder = Path.Combine(Dir, storeId);
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Directory.CreateDirectory(folder);
        using (var ms = new MemoryStream(bytes, zipStart, bytes.Length - zipStart))
        using (var zip = new ZipArchive(ms))
            ExtractSafely(zip, folder);
        Clean(folder);
        return folder;
    }

    /// <summary>CRX2/CRX3: un'intestazione ("Cr24") e poi un normale archivio ZIP.</summary>
    static int ZipOffset(byte[] b)
    {
        if (b.Length < 16) throw new InvalidDataException("Download vuoto: l'estensione non esiste o non è disponibile.");
        if (b[0] == 'P' && b[1] == 'K') return 0;
        if (b[0] != 'C' || b[1] != 'r' || b[2] != '2' || b[3] != '4') throw new InvalidDataException("Il file scaricato non è un'estensione.");
        int version = BitConverter.ToInt32(b, 4);
        if (version == 3) return 12 + BitConverter.ToInt32(b, 8);
        if (version == 2) return 16 + BitConverter.ToInt32(b, 8) + BitConverter.ToInt32(b, 12);
        throw new InvalidDataException("Formato dell'estensione non riconosciuto.");
    }

    static void ExtractSafely(ZipArchive zip, string folder)
    {
        var root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
        foreach (var e in zip.Entries)
        {
            var dest = Path.GetFullPath(Path.Combine(folder, e.FullName));
            if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue; // percorsi che escono dalla cartella
            if (e.FullName.EndsWith('/')) { Directory.CreateDirectory(dest); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            e.ExtractToFile(dest, true);
        }
    }

    /// <summary>Le cartelle che iniziano con "_" (tranne _locales) impediscono di caricare un'estensione spacchettata.</summary>
    static void Clean(string folder)
    {
        foreach (var d in Directory.GetDirectories(folder))
        {
            var n = Path.GetFileName(d);
            if (n.StartsWith('_') && n != "_locales") Directory.Delete(d, true);
        }
    }

    /// <summary>Copia una cartella spacchettata (deve contenere manifest.json) dentro Dati\Extensions.</summary>
    public static string CopyUnpacked(string source)
    {
        if (!File.Exists(Path.Combine(source, "manifest.json"))) throw new InvalidDataException("Nella cartella non c'è manifest.json: scegli la cartella dell'estensione spacchettata.");
        var folder = Path.Combine(Dir, "local-" + Regex.Replace(Path.GetFileName(source.TrimEnd('\\', '/')), @"[^\w.-]", "_") + "-" + Guid.NewGuid().ToString("N")[..6]);
        foreach (var f in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            var dest = Path.Combine(folder, Path.GetRelativePath(source, f));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(f, dest, true);
        }
        Clean(folder);
        return folder;
    }

    public static async Task<CoreWebView2BrowserExtension> InstallAsync(CoreWebView2Profile profile, string folder, string storeId)
    {
        var ext = await profile.AddBrowserExtensionAsync(folder);
        App.Settings.Extensions.RemoveAll(x => x.Id == ext.Id || (storeId.Length > 0 && x.StoreId == storeId));
        App.Settings.Extensions.Add(new InstalledExtension { Id = ext.Id, Folder = folder, StoreId = storeId });
        App.NotifySettingsChanged();
        return ext;
    }

    public static async Task RemoveAsync(CoreWebView2BrowserExtension ext)
    {
        await ext.RemoveAsync();
        var info = App.Settings.Extensions.FirstOrDefault(x => x.Id == ext.Id);
        if (info == null) return;
        App.Settings.Extensions.Remove(info);
        App.NotifySettingsChanged();
        try { if (info.Folder.StartsWith(Dir, StringComparison.OrdinalIgnoreCase)) Directory.Delete(info.Folder, true); } catch { }
    }

    // ------------------------------------------------------------------ Manifest

    public sealed record Manifest(string Name, string? Popup, string? Icon, string? OptionsPage, string Version);

    public static Manifest? ReadManifest(string folder)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "manifest.json")));
            var r = doc.RootElement;
            string? Str(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var name = Localize(folder, r, Str(r, "name") ?? "");
            string? popup = null, icon = null;
            foreach (var key in new[] { "action", "browser_action", "page_action" })
                if (r.TryGetProperty(key, out var a))
                {
                    popup ??= Str(a, "default_popup");
                    if (a.ValueKind == JsonValueKind.Object && a.TryGetProperty("default_icon", out var di))
                        icon ??= di.ValueKind == JsonValueKind.String ? di.GetString() : BestIcon(di);
                }
            if (icon == null && r.TryGetProperty("icons", out var icons)) icon = BestIcon(icons);
            var options = Str(r, "options_page") ?? (r.TryGetProperty("options_ui", out var ou) ? Str(ou, "page") : null);
            return new Manifest(name, popup?.TrimStart('/'), icon == null ? null : Path.Combine(folder, icon.TrimStart('/')), options?.TrimStart('/'), Str(r, "version") ?? "");
        }
        catch { return null; }
    }

    static string? BestIcon(JsonElement icons)
    {
        if (icons.ValueKind != JsonValueKind.Object) return null;
        return icons.EnumerateObject()
            .Select(p => (Size: int.TryParse(p.Name, out var s) ? s : 0, Path: p.Value.GetString()))
            .Where(x => x.Path != null).OrderBy(x => Math.Abs(x.Size - 32)).Select(x => x.Path).FirstOrDefault();
    }

    /// <summary>Nomi come "__MSG_appName__": il testo sta in _locales/&lt;lingua&gt;/messages.json.</summary>
    static string Localize(string folder, JsonElement manifest, string text)
    {
        var m = Regex.Match(text, "^__MSG_(\\w+)__$");
        if (!m.Success) return text;
        var def = manifest.TryGetProperty("default_locale", out var dl) ? dl.GetString() ?? "en" : "en";
        foreach (var loc in new[] { "it", def, "en" })
        {
            try
            {
                var f = Path.Combine(folder, "_locales", loc, "messages.json");
                if (!File.Exists(f)) continue;
                using var doc = JsonDocument.Parse(File.ReadAllText(f));
                foreach (var p in doc.RootElement.EnumerateObject())
                    if (p.Name.Equals(m.Groups[1].Value, StringComparison.OrdinalIgnoreCase) && p.Value.TryGetProperty("message", out var msg))
                        return msg.GetString() ?? text;
            }
            catch { }
        }
        return text;
    }

    /// <summary>Solo le estensioni installate dall'utente (il motore ne ha di sue, come il lettore PDF di Edge).</summary>
    public static IReadOnlyList<CoreWebView2BrowserExtension> Mine(IReadOnlyList<CoreWebView2BrowserExtension> all) =>
        all.Where(x => Info(x.Id) != null).ToList();

    public static InstalledExtension? Info(string id) => App.Settings.Extensions.FirstOrDefault(x => x.Id == id);
}
