using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LightWeb.Data;

public sealed class BookmarkNode
{
    public string Title { get; set; } = "";
    /// <summary>null = cartella.</summary>
    public string? Url { get; set; }
    public List<BookmarkNode>? Children { get; set; }

    [JsonIgnore] public bool IsFolder => Url == null;
}

/// <summary>Una riga della lista appiattita (per la pagina Preferiti nelle impostazioni).</summary>
public sealed record BookmarkRow(BookmarkNode Node, BookmarkNode Parent, string Path)
{
    public string Title => string.IsNullOrWhiteSpace(Node.Title) ? Node.Url ?? "" : Node.Title;
    public string Sub => $"{Path}  ·  {Node.Url}";
}

public sealed class BookmarkStore
{
    public const string BarName = "Barra dei preferiti";
    public const string OtherName = "Altri preferiti";

    static string FilePath => Path.Combine(AppSettings.Dir, "bookmarks.json");

    public BookmarkNode Bar { get; set; } = new() { Title = BarName, Children = new() };
    public BookmarkNode Other { get; set; } = new() { Title = OtherName, Children = new() };

    public event Action? Changed;

    public static BookmarkStore Load()
    {
        try
        {
            if (File.Exists(FilePath) && JsonSerializer.Deserialize<BookmarkStore>(File.ReadAllText(FilePath)) is { } s)
            {
                s.Bar.Children ??= new();
                s.Other.Children ??= new();
                return s;
            }
        }
        catch (Exception ex) { App.Log(ex); }
        return new BookmarkStore();
    }

    public void Save()
    {
        try
        {
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions
            {
                WriteIndented = true,
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            }));
        }
        catch (Exception ex) { App.Log(ex); }
        Changed?.Invoke();
    }

    IEnumerable<(BookmarkNode Node, BookmarkNode Parent, string Path)> Walk(BookmarkNode folder, string path)
    {
        foreach (var c in folder.Children ?? new())
        {
            yield return (c, folder, path);
            if (c.IsFolder)
                foreach (var x in Walk(c, path + " / " + c.Title)) yield return x;
        }
    }

    IEnumerable<(BookmarkNode Node, BookmarkNode Parent, string Path)> All() =>
        Walk(Bar, BarName).Concat(Walk(Other, OtherName));

    public IEnumerable<BookmarkRow> Rows() => All().Where(x => !x.Node.IsFolder).Select(x => new BookmarkRow(x.Node, x.Parent, x.Path));

    public bool Contains(string url) => All().Any(x => x.Node.Url == url);

    public void Add(string title, string url)
    {
        Bar.Children!.Add(new BookmarkNode { Title = title, Url = url });
        Save();
    }

    public void RemoveUrl(string url)
    {
        foreach (var (node, parent, _) in All().Where(x => x.Node.Url == url).ToList())
            parent.Children!.Remove(node);
        Save();
    }

    public void Remove(BookmarkNode node, BookmarkNode parent)
    {
        parent.Children?.Remove(node);
        Save();
    }

    /// <summary>Unisce dei preferiti in una cartella, senza duplicati. Restituisce quanti ne ha aggiunti.</summary>
    public int Merge(BookmarkNode folder, IEnumerable<BookmarkNode>? items)
    {
        int n = 0;
        folder.Children ??= new();
        foreach (var it in items ?? Enumerable.Empty<BookmarkNode>())
        {
            if (it.IsFolder)
            {
                var existing = folder.Children.FirstOrDefault(c => c.IsFolder && c.Title == it.Title);
                if (existing == null)
                {
                    existing = new BookmarkNode { Title = it.Title, Children = new() };
                    folder.Children.Add(existing);
                }
                n += Merge(existing, it.Children);
            }
            else if (!folder.Children.Any(c => c.Url == it.Url))
            {
                folder.Children.Add(new BookmarkNode { Title = it.Title, Url = it.Url });
                n++;
            }
        }
        return n;
    }

    /// <summary>Esporta nel formato HTML standard, leggibile da Brave, Chrome, Firefox ed Edge.</summary>
    public void ExportHtml(string path)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE NETSCAPE-Bookmark-file-1>");
        sb.AppendLine("<META HTTP-EQUIV=\"Content-Type\" CONTENT=\"text/html; charset=UTF-8\">");
        sb.AppendLine("<TITLE>Bookmarks</TITLE>\n<H1>Bookmarks</H1>\n<DL><p>");
        sb.AppendLine($"    <DT><H3 PERSONAL_TOOLBAR_FOLDER=\"true\">{WebUtility.HtmlEncode(BarName)}</H3>");
        WriteFolder(sb, Bar, 1);
        foreach (var c in Other.Children ?? new()) WriteNode(sb, c, 1);
        sb.AppendLine("</DL><p>");
        File.WriteAllText(path, sb.ToString());
    }

    static void WriteFolder(StringBuilder sb, BookmarkNode folder, int depth)
    {
        var pad = new string(' ', depth * 4);
        sb.AppendLine(pad + "<DL><p>");
        foreach (var c in folder.Children ?? new()) WriteNode(sb, c, depth + 1);
        sb.AppendLine(pad + "</DL><p>");
    }

    static void WriteNode(StringBuilder sb, BookmarkNode n, int depth)
    {
        var pad = new string(' ', depth * 4);
        if (n.IsFolder)
        {
            sb.AppendLine($"{pad}<DT><H3>{WebUtility.HtmlEncode(n.Title)}</H3>");
            WriteFolder(sb, n, depth);
        }
        else sb.AppendLine($"{pad}<DT><A HREF=\"{WebUtility.HtmlEncode(n.Url)}\">{WebUtility.HtmlEncode(n.Title)}</A>");
    }
}
