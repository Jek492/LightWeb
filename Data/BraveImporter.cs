using System.IO;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace LightWeb.Data;

public sealed record BraveProfile(string Name, string Path);

/// <summary>
/// Importa preferiti e cronologia da Brave: dal profilo installato, da una copia di backup della
/// cartella del profilo, o da un file HTML di preferiti esportato da Brave.
/// </summary>
public static class BraveImporter
{
    public static string UserDataDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BraveSoftware", "Brave-Browser", "User Data");

    public static bool IsProfileFolder(string dir) =>
        File.Exists(Path.Combine(dir, "Bookmarks")) || File.Exists(Path.Combine(dir, "History"));

    public static List<BraveProfile> FindProfiles() => FindProfiles(UserDataDir);

    /// <summary>Trova i profili dentro una cartella "User Data" (quella di Brave o una sua copia di backup).</summary>
    public static List<BraveProfile> FindProfiles(string userDataDir)
    {
        var list = new List<BraveProfile>();
        if (!Directory.Exists(userDataDir)) return list;

        var names = new Dictionary<string, string>();
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(userDataDir, "Local State")));
            foreach (var p in doc.RootElement.GetProperty("profile").GetProperty("info_cache").EnumerateObject())
                if (p.Value.TryGetProperty("name", out var n)) names[p.Name] = n.GetString() ?? p.Name;
        }
        catch { }

        foreach (var dir in Directory.GetDirectories(userDataDir))
        {
            if (!IsProfileFolder(dir)) continue;
            var key = Path.GetFileName(dir);
            list.Add(new BraveProfile(names.TryGetValue(key, out var n) ? $"{n}  ({key})" : key, dir));
        }
        return list;
    }

    // ------------------------------------------------------------------ Preferiti (JSON del profilo)

    public static int ImportBookmarks(string profileDir, BookmarkStore store)
    {
        var path = Path.Combine(profileDir, "Bookmarks");
        if (!File.Exists(path)) return 0;

        using var doc = JsonDocument.Parse(ReadShared(path));
        var roots = doc.RootElement.GetProperty("roots");
        int n = 0;
        if (roots.TryGetProperty("bookmark_bar", out var bar)) n += store.Merge(store.Bar, Convert(bar).Children);
        foreach (var key in new[] { "other", "synced" })
            if (roots.TryGetProperty(key, out var el)) n += store.Merge(store.Other, Convert(el).Children);
        store.Save();
        return n;
    }

    static BookmarkNode Convert(JsonElement e)
    {
        var name = e.TryGetProperty("name", out var nm) ? nm.GetString() ?? "" : "";
        var type = e.TryGetProperty("type", out var t) ? t.GetString() : "folder";
        if (type == "url")
            return new BookmarkNode { Title = name, Url = e.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "" };

        var node = new BookmarkNode { Title = name, Children = new() };
        if (e.TryGetProperty("children", out var ch))
            foreach (var c in ch.EnumerateArray()) node.Children.Add(Convert(c));
        return node;
    }

    // ------------------------------------------------------------------ Cronologia (SQLite del profilo)

    public static int ImportHistory(string profileDir, HistoryStore history)
    {
        var src = Path.Combine(profileDir, "History");
        if (!File.Exists(src)) return 0;

        // Si lavora su una copia: l'originale può essere aperto da Brave.
        var tmp = Path.Combine(Path.GetTempPath(), $"lightweb-import-{Guid.NewGuid():N}.db");
        CopyShared(src, tmp);
        var items = new List<HistoryEntry>();
        try
        {
            using (var c = new SqliteConnection($"Data Source={tmp};Mode=ReadOnly;Pooling=False"))
            {
                c.Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = "SELECT url, title, visit_count, last_visit_time FROM urls WHERE hidden = 0 ORDER BY last_visit_time DESC LIMIT 200000";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var url = r.GetString(0);
                    if (!url.StartsWith("http://") && !url.StartsWith("https://")) continue;
                    var title = r.IsDBNull(1) ? "" : r.GetString(1);
                    items.Add(new HistoryEntry(url, title, r.GetInt64(2), FromChromeTime(r.GetInt64(3))));
                }
            }
        }
        finally
        {
            try { File.Delete(tmp); } catch { }
        }
        return history.Import(items);
    }

    /// <summary>Chromium salva le date in microsecondi dal 1/1/1601.</summary>
    static DateTime FromChromeTime(long micro)
    {
        if (micro <= 0) return DateTime.Now;
        try { return new DateTime(1601, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddTicks(micro * 10).ToLocalTime(); }
        catch { return DateTime.Now; }
    }

    // ------------------------------------------------------------------ File HTML di preferiti

    static readonly Regex HtmlToken = new(
        @"<(?<tag>H3|A)\b(?<attrs>[^>]*)>(?<text>.*?)</\k<tag>\s*>|<(?<close>/?)DL\b[^>]*>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    public static int ImportHtml(string file, BookmarkStore store)
    {
        var html = File.ReadAllText(file);
        var root = new BookmarkNode { Children = new() };
        var barItems = new BookmarkNode { Children = new() };
        var stack = new Stack<BookmarkNode>();
        BookmarkNode? pending = null;
        bool pendingIsBar = false;

        foreach (Match m in HtmlToken.Matches(html))
        {
            if (m.Groups["tag"].Success)
            {
                var title = WebUtility.HtmlDecode(Regex.Replace(m.Groups["text"].Value, "<.*?>", "")).Trim();
                var attrs = m.Groups["attrs"].Value;
                if (m.Groups["tag"].Value.Equals("H3", StringComparison.OrdinalIgnoreCase))
                {
                    pending = new BookmarkNode { Title = title, Children = new() };
                    pendingIsBar = attrs.Contains("PERSONAL_TOOLBAR_FOLDER", StringComparison.OrdinalIgnoreCase);
                }
                else
                {
                    var href = Regex.Match(attrs, "HREF\\s*=\\s*\"([^\"]*)\"", RegexOptions.IgnoreCase);
                    var url = href.Success ? WebUtility.HtmlDecode(href.Groups[1].Value) : "";
                    if (url.StartsWith("http://") || url.StartsWith("https://"))
                        (stack.Count > 0 ? stack.Peek() : root).Children!.Add(new BookmarkNode { Title = title, Url = url });
                }
            }
            else if (m.Groups["close"].Value == "")
            {
                if (stack.Count == 0) stack.Push(root);
                else if (pendingIsBar && stack.Count == 1) stack.Push(barItems);
                else
                {
                    var f = pending ?? new BookmarkNode { Title = "Cartella", Children = new() };
                    stack.Peek().Children!.Add(f);
                    stack.Push(f);
                }
                pending = null;
                pendingIsBar = false;
            }
            else if (stack.Count > 0) stack.Pop();
        }

        int n = store.Merge(store.Bar, barItems.Children) + store.Merge(store.Other, root.Children);
        store.Save();
        return n;
    }

    // ------------------------------------------------------------------ Lettura file aperti da Brave

    static string ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sr = new StreamReader(fs);
        return sr.ReadToEnd();
    }

    static void CopyShared(string src, string dst)
    {
        using var input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var output = File.Create(dst);
        input.CopyTo(output);
    }
}
