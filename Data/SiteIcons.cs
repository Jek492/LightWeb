using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LightWeb.Data;

/// <summary>
/// Icone dei siti ad alta risoluzione per la pagina Nuova scheda. WebView2 dà solo la favicon da 16 px,
/// che ingrandita appare sfocata: qui si scaricano le icone grandi dichiarate dal sito
/// (apple-touch-icon, icone con "sizes", SVG) e si salvano in favicons\hd.
/// </summary>
public static partial class SiteIcons
{
    static readonly string Dir = Path.Combine(AppSettings.Dir, "favicons", "hd");
    const int MinGood = 48;   // da qui in su l'icona è nitida a 28 px anche su schermi ad alta densità
    const int MaxSize = 192;  // più grande non serve: si riduce per non gonfiare i dati

    static readonly HttpClient Http = CreateClient();
    static readonly ConcurrentDictionary<string, byte> Tried = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>È arrivata una nuova icona: le pagine Nuova scheda aperte si aggiornano.</summary>
    public static event Action? Updated;

    static HttpClient CreateClient()
    {
        var c = new HttpClient(new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            AllowAutoRedirect = true,
            UseCookies = false,
        }) { Timeout = TimeSpan.FromSeconds(10) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        c.DefaultRequestHeaders.AcceptLanguage.ParseAdd("it-IT,it;q=0.9,en;q=0.8");
        return c;
    }

    static string Key(string host) => AppSettings.SiteKey(host.ToLowerInvariant());

    /// <summary>L'icona grande del sito come data URI, se è già stata scaricata.</summary>
    public static string? DataUri(string host)
    {
        if (host.Length == 0) return null;
        try
        {
            var png = Path.Combine(Dir, Key(host) + ".png");
            if (File.Exists(png)) return "data:image/png;base64," + Convert.ToBase64String(File.ReadAllBytes(png));
            var svg = Path.Combine(Dir, Key(host) + ".svg");
            if (File.Exists(svg)) return "data:image/svg+xml;base64," + Convert.ToBase64String(File.ReadAllBytes(svg));
        }
        catch { }
        return null;
    }

    /// <summary>Se manca l'icona grande del sito, la cerca in background (una volta per sessione).</summary>
    public static void Ensure(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) return;
        var key = Key(u.Host);
        if (key.Length == 0 || !Tried.TryAdd(key, 0)) return;
        if (File.Exists(Path.Combine(Dir, key + ".png")) || File.Exists(Path.Combine(Dir, key + ".svg"))) return;
        _ = Task.Run(() => FetchAsync(u, key));
    }

    sealed record Candidate(Uri Url, int Score);

    static async Task FetchAsync(Uri page, string key)
    {
        try
        {
            var candidates = new List<Candidate>();
            var baseUri = page;
            try
            {
                using var resp = await Http.GetAsync(page, HttpCompletionOption.ResponseHeadersRead);
                baseUri = resp.RequestMessage?.RequestUri ?? page;
                if (resp.IsSuccessStatusCode && (resp.Content.Headers.ContentType?.MediaType ?? "").Contains("html"))
                {
                    var html = await ReadLimited(resp, 768 * 1024);
                    candidates.AddRange(ParseLinks(System.Text.Encoding.UTF8.GetString(html), baseUri));
                }
            }
            catch { /* sito irraggiungibile o pagina strana: si provano gli indirizzi classici */ }

            foreach (var origin in new[] { baseUri, page }.Select(u => new Uri(u.GetLeftPart(UriPartial.Authority) + "/")).Distinct())
            {
                candidates.Add(new Candidate(new Uri(origin, "apple-touch-icon.png"), 170));
                candidates.Add(new Candidate(new Uri(origin, "favicon.ico"), 20));
            }

            byte[]? fallback = null;
            int fallbackSize = 16;
            var seen = new HashSet<string>();
            foreach (var c in candidates.OrderByDescending(c => c.Score))
            {
                if (!seen.Add(c.Url.AbsoluteUri)) continue;
                var data = await Download(c.Url);
                if (data == null) continue;

                if (LooksLikeSvg(data))
                {
                    Save(key, ".svg", data);
                    return;
                }
                var (png, size) = ToPng(data);
                if (png == null) continue;
                if (size >= MinGood) { Save(key, ".png", png); return; }
                if (size > fallbackSize) { fallback = png; fallbackSize = size; }
            }
            // Niente di grande: meglio un'icona da 32 px che quella da 16.
            if (fallback != null && fallbackSize >= 32) Save(key, ".png", fallback);
        }
        catch (Exception ex) { App.Log(ex); }
    }

    [GeneratedRegex(@"<link\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex LinkTag();

    [GeneratedRegex(@"\b(rel|href|sizes|type)\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+))", RegexOptions.IgnoreCase)]
    private static partial Regex Attr();

    static IEnumerable<Candidate> ParseLinks(string html, Uri baseUri)
    {
        var head = html.IndexOf("</head>", StringComparison.OrdinalIgnoreCase) is var end and > 0 ? html[..end] : html;
        var b = Regex.Match(head, @"<base\b[^>]*href\s*=\s*[""']([^""']+)", RegexOptions.IgnoreCase);
        if (b.Success && Uri.TryCreate(baseUri, WebUtility.HtmlDecode(b.Groups[1].Value), out var bu)) baseUri = bu;

        foreach (Match tag in LinkTag().Matches(head))
        {
            string rel = "", href = "", sizes = "", type = "";
            foreach (Match a in Attr().Matches(tag.Value))
            {
                var v = WebUtility.HtmlDecode(a.Groups[2].Success ? a.Groups[2].Value : a.Groups[3].Success ? a.Groups[3].Value : a.Groups[4].Value);
                switch (a.Groups[1].Value.ToLowerInvariant())
                {
                    case "rel": rel = v.ToLowerInvariant(); break;
                    case "href": href = v.Trim(); break;
                    case "sizes": sizes = v.ToLowerInvariant(); break;
                    case "type": type = v.ToLowerInvariant(); break;
                }
            }
            if (href.Length == 0 || href.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;
            var rels = rel.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            bool touch = rels.Any(r => r.StartsWith("apple-touch-icon"));
            bool icon = rels.Contains("icon");
            if (!touch && !icon) continue; // mask-icon è monocromatica: non va bene
            if (!Uri.TryCreate(baseUri, href, out var url) || url.Scheme is not ("http" or "https")) continue;

            int size = 0;
            foreach (var s in sizes.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (s == "any") size = Math.Max(size, 512);
                else if (s.Split('x') is [var w, _] && int.TryParse(w, out var n)) size = Math.Max(size, n);
            }
            bool svg = type.Contains("svg") || url.AbsolutePath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase);
            if (size == 0) size = svg ? 512 : touch ? 180 : 32;
            // Le icone enormi si scaricano lo stesso, ma quelle vicine a 128-192 px sono preferite.
            int score = size > 256 && !svg ? 256 : size;
            if (svg) score = 300;
            yield return new Candidate(url, score);
        }
    }

    static async Task<byte[]?> Download(Uri url)
    {
        try
        {
            using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
            if (!resp.IsSuccessStatusCode) return null;
            var type = resp.Content.Headers.ContentType?.MediaType ?? "";
            if (type.Contains("html")) return null; // pagina d'errore travestita
            var data = await ReadLimited(resp, 2 * 1024 * 1024);
            return data.Length > 0 ? data : null;
        }
        catch { return null; }
    }

    static async Task<byte[]> ReadLimited(HttpResponseMessage resp, int max)
    {
        await using var s = await resp.Content.ReadAsStreamAsync();
        using var mem = new MemoryStream();
        var buf = new byte[16384];
        int n;
        while ((n = await s.ReadAsync(buf)) > 0)
        {
            mem.Write(buf, 0, n);
            if (mem.Length > max) break;
        }
        return mem.ToArray();
    }

    static bool LooksLikeSvg(byte[] data)
    {
        var head = System.Text.Encoding.UTF8.GetString(data, 0, Math.Min(data.Length, 1024)).TrimStart('﻿', ' ', '\r', '\n', '\t');
        return head.StartsWith("<svg", StringComparison.OrdinalIgnoreCase) ||
               (head.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase) && head.Contains("<svg", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Decodifica PNG, ICO (prende l'immagine più grande), JPEG, WebP… e la riscrive in PNG.</summary>
    static (byte[]? png, int size) ToPng(byte[] data)
    {
        try
        {
            var decoder = BitmapDecoder.Create(new MemoryStream(data), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            BitmapSource frame = decoder.Frames.OrderByDescending(f => f.PixelWidth * f.PixelHeight).First();
            int size = Math.Min(frame.PixelWidth, frame.PixelHeight);
            if (size <= 0) return (null, 0);
            if (frame.PixelWidth > MaxSize || frame.PixelHeight > MaxSize)
            {
                double k = (double)MaxSize / Math.Max(frame.PixelWidth, frame.PixelHeight);
                frame = new TransformedBitmap(frame, new ScaleTransform(k, k));
            }
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(frame));
            using var outStream = new MemoryStream();
            enc.Save(outStream);
            return (outStream.ToArray(), size);
        }
        catch { return (null, 0); }
    }

    static void Save(string key, string ext, byte[] data)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllBytes(Path.Combine(Dir, key + ext), data);
            var other = Path.Combine(Dir, key + (ext == ".png" ? ".svg" : ".png"));
            if (File.Exists(other)) File.Delete(other);
        }
        catch { return; }
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => Updated?.Invoke());
    }
}
