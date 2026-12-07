using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace LightWeb.AdBlock;

/// <summary>Tipo di risorsa richiesta da una pagina (le regole possono limitarsi ad alcuni tipi).</summary>
[Flags]
public enum ResourceType
{
    None = 0, Script = 1, Image = 2, Stylesheet = 4, Xhr = 8, Subdocument = 16, Media = 32,
    Font = 64, Websocket = 128, Ping = 256, Object = 512, Other = 1024, All = 2047,
}

/// <summary>
/// Motore di blocco compatibile con la sintassi Adblock Plus / EasyList.
/// Regole di rete:
///  - "||dominio^" (le più numerose: ricerca per HashSet, costa microsecondi)
///  - indirizzi parziali con * e ^, ancore | e ||, eccezioni "@@"
///  - opzioni $third-party / $first-party, tipi di risorsa ($script, $image, ~xhr...), $domain=, $important
///  - eccezioni di pagina $document, $elemhide, $generichide (le liste le usano per non rompere i siti)
/// Filtri cosmetici "##selettore" generici e per sito, applicati appena nasce la pagina (niente "lampi").
/// Le regole con espressioni regolari o opzioni non supportate vengono saltate.
/// </summary>
public sealed class FilterEngine
{
    static readonly (string Name, string Url)[] Lists =
    {
        ("easylist.txt",        "https://easylist.to/easylist/easylist.txt"),
        ("easyprivacy.txt",     "https://easylist.to/easylist/easyprivacy.txt"),
        ("easylistitaly.txt",   "https://easylist-downloads.adblockplus.org/easylistitaly.txt"),
    };

    static readonly TimeSpan MaxAge = TimeSpan.FromDays(4);
    static string CacheDir => Path.Combine(AppSettings.Dir, "filters");

    volatile RuleSet? _rules;
    int _loading;

    public bool IsReady => _rules != null;
    public int RuleCount => _rules?.Count ?? 0;
    public bool IsLoading => _loading != 0;
    /// <summary>Cambia ogni volta che le regole vengono ricaricate.</summary>
    public int Version { get; private set; }
    public event Action? Updated;

    public async Task LoadAsync(bool forceUpdate)
    {
        if (Interlocked.Exchange(ref _loading, 1) == 1) return;
        try
        {
            Directory.CreateDirectory(CacheDir);
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("LightWeb/1.0");

            var files = new List<string>();
            foreach (var (name, url) in Lists)
            {
                var path = Path.Combine(CacheDir, name);
                bool stale = !File.Exists(path) || DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > MaxAge;
                if (forceUpdate || stale)
                {
                    var tmp = path + ".tmp";
                    try
                    {
                        // Scaricata direttamente su file, senza tenere la lista intera in memoria.
                        using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                        resp.EnsureSuccessStatusCode();
                        await using (var fs = File.Create(tmp))
                            await resp.Content.CopyToAsync(fs).ConfigureAwait(false);
                        if (new FileInfo(tmp).Length > 1000) File.Move(tmp, path, overwrite: true);
                    }
                    catch { /* offline: si usa la copia in cache, se c'è */ }
                    finally { try { File.Delete(tmp); } catch { } }
                }
                if (File.Exists(path)) files.Add(path);
            }

            if (files.Count > 0)
            {
                // Lette riga per riga: in memoria resta solo il risultato, non i testi delle liste.
                _rules = await Task.Run(() => RuleSet.Parse(files.SelectMany(File.ReadLines))).ConfigureAwait(false);
                Version++;
            }
        }
        catch (Exception ex) { App.Log(ex); }
        finally
        {
            Interlocked.Exchange(ref _loading, 0);
            Updated?.Invoke();
        }
    }

    // ================================================================== Rete

    sealed record PageInfo(string Host, string[] Suffixes, string Base);
    volatile PageInfo _pageCache = new("", Array.Empty<string>(), "");

    public bool ShouldBlock(string url, string pageHost, ResourceType type)
    {
        var r = _rules;
        if (r == null) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return false;
        if (u.Scheme is not ("http" or "https" or "ws" or "wss")) return false;

        var host = u.Host.ToLowerInvariant();
        // Le richieste di una pagina arrivano a raffica dallo stesso sito: i suoi dati si calcolano una volta.
        var pc = _pageCache;
        if (pc.Host != pageHost)
        {
            var page = pageHost.ToLowerInvariant();
            _pageCache = pc = new PageInfo(pageHost, page.Length > 0 ? Suffixes(page).ToArray() : Array.Empty<string>(),
                                           page.Length > 0 ? BaseDomain(page) : "");
        }
        var pageSuffixes = pc.Suffixes;
        foreach (var s in pageSuffixes)
            if (r.AllowPages.Contains(s)) return false; // pagina in lista bianca ($document)

        bool thirdParty = pc.Base.Length > 0 && BaseDomain(host) != pc.Base;
        var req = new Request(url.ToLowerInvariant(), host, type, thirdParty, pageSuffixes);

        if (r.Important.Match(req)) return true;

        bool blocked = false;
        foreach (var h in req.HostSuffixes)
            if (r.Block.Contains(h) || (thirdParty && r.Block3p.Contains(h))) { blocked = true; break; }
        if (!blocked) blocked = r.BlockRules.Match(req);
        if (!blocked) return false;

        foreach (var h in req.HostSuffixes)
            if (r.Allow.Contains(h)) return false;
        return !r.AllowRules.Match(req);
    }

    // ================================================================== Cosmetici

    string? _cosmeticData;
    int _cosmeticVersion = -1;

    /// <summary>
    /// Script da eseguire alla nascita di ogni pagina: aggiunge subito il foglio di stile che nasconde
    /// gli spazi pubblicitari (generici e del sito). <paramref name="disabledSites"/>: siti con la protezione spenta.
    /// </summary>
    public string BuildCosmeticScript(IEnumerable<string> disabledSites)
    {
        var r = _rules;
        if (r == null) return "";
        if (_cosmeticVersion != Version || _cosmeticData == null)
        {
            // Velocità: lo script viene letto dal motore in OGNI pagina e in ogni riquadro (iframe).
            // I fogli di stile viaggiano come semplici stringhe (lettura quasi gratuita), non come un oggetto
            // con migliaia di proprietà; i CSS per sito stanno in un'unica stringa "\u0002sito\u0001css…"
            // in cui si cerca solo il sito aperto, senza decodificare tutto il resto.
            var sites = new StringBuilder();
            foreach (var (host, css) in r.SiteCss) sites.Append('\u0002').Append(host).Append('\u0001').Append(css);
            _cosmeticData = $"const G={JsonSerializer.Serialize(r.GenericCss, Json)},S={JsonSerializer.Serialize(sites.ToString(), Json)}," +
                            $"X={JsonSerializer.Serialize(r.NoCosmetic, Json)},XG={JsonSerializer.Serialize(r.NoGenericCosmetic, Json)};";
            _cosmeticVersion = Version;
        }
        var user = JsonSerializer.Serialize(disabledSites.Select(s => s.ToLowerInvariant()), Json);
        return CosmeticTemplate.Replace("__DATA__", _cosmeticData).Replace("__USER__", user);
    }

    static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    const string CosmeticTemplate = """
        (()=>{if(window!==window.top)return;
        const h=location.hostname.toLowerCase();if(!h)return;
        __DATA__const U=__USER__;
        const suf=[];for(let p=h;;){suf.push(p);const i=p.indexOf('.');if(i<0)break;p=p.slice(i+1);}
        const has=a=>suf.some(s=>a.includes(s));
        if(has(X)||has(U))return;
        let css=has(XG)?'':G;
        for(const s of suf){const k='\u0002'+s+'\u0001',i=S.indexOf(k);if(i<0)continue;
          const b=i+k.length,e=S.indexOf('\u0002',b);css+=e<0?S.slice(b):S.slice(b,e);}
        if(!css)return;
        const st=document.createElement('style');st.textContent=css;
        const add=()=>{(document.head||document.documentElement).appendChild(st);};
        if(document.documentElement)add();
        else new MutationObserver((m,o)=>{if(document.documentElement){o.disconnect();add();}}).observe(document,{childList:true});
        })();
        """;

    /// <summary>
    /// YouTube: gli spot arrivano dallo stesso server dei video, quindi non si possono bloccare come richieste.
    /// Si tolgono le informazioni sugli annunci dalle risposte del lettore prima che le legga.
    /// </summary>
    public const string YouTubeScript = """
        (()=>{if(!/(^|\.)youtube\.com$/.test(location.hostname))return;
        const K=['adPlacements','playerAds','adSlots','adBreakHeartbeatParams'];
        const prune=o=>{try{if(o&&typeof o==='object'){for(const k of K)if(k in o)delete o[k];
          if(o.playerResponse&&typeof o.playerResponse==='object')for(const k of K)delete o.playerResponse[k];}}catch(e){}return o;};
        const jp=JSON.parse;JSON.parse=function(){return prune(jp.apply(this,arguments));};
        const rj=Response.prototype.json;Response.prototype.json=function(){return rj.apply(this,arguments).then(prune);};
        let v;try{Object.defineProperty(window,'ytInitialPlayerResponse',{configurable:true,get(){return v},set(x){v=prune(x)}});}catch(e){}
        })();
        """;

    // ================================================================== Utilità

    internal static IEnumerable<string> Suffixes(string host)
    {
        var h = host;
        while (true)
        {
            yield return h;
            int dot = h.IndexOf('.');
            if (dot < 0 || dot == h.Length - 1) yield break;
            h = h[(dot + 1)..];
        }
    }

    /// <summary>Approssimazione del dominio registrabile (es. ads.example.co.uk -> example.co.uk).</summary>
    static string BaseDomain(string host)
    {
        var parts = host.Split('.');
        if (parts.Length <= 2) return host;
        int take = 2;
        var sld = parts[^2];
        if (parts[^1].Length == 2 && sld.Length <= 3 && parts.Length >= 3) take = 3; // co.uk, com.au, gov.it...
        return string.Join('.', parts[^take..]);
    }

    static bool IsTokenChar(char c) => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '%';

    /// <summary>Una richiesta da controllare, con i dati calcolati una volta sola.</summary>
    sealed class Request
    {
        public readonly string Url;
        public readonly int HostStart, HostEnd;
        public readonly ResourceType Type;
        public readonly bool ThirdParty;
        public readonly string[] PageSuffixes;
        public readonly string[] HostSuffixes;
        List<string>? _tokens;

        public Request(string url, string host, ResourceType type, bool thirdParty, string[] pageSuffixes)
        {
            Url = url;
            Type = type;
            ThirdParty = thirdParty;
            PageSuffixes = pageSuffixes;
            HostSuffixes = Suffixes(host).ToArray();
            int scheme = url.IndexOf("://", StringComparison.Ordinal);
            HostStart = scheme < 0 ? 0 : url.IndexOf(host, scheme + 3, StringComparison.Ordinal);
            if (HostStart < 0) HostStart = scheme + 3;
            HostEnd = HostStart + host.Length;
        }

        public List<string> Tokens
        {
            get
            {
                if (_tokens != null) return _tokens;
                _tokens = new List<string>();
                int i = 0, n = Url.Length;
                while (i < n)
                {
                    while (i < n && !IsTokenChar(Url[i])) i++;
                    int s = i;
                    while (i < n && IsTokenChar(Url[i])) i++;
                    if (i - s >= 2) _tokens.Add(Url[s..i]);
                }
                return _tokens;
            }
        }
    }

    /// <summary>Una regola di rete "complessa" (non un semplice ||dominio^).</summary>
    sealed class NetRule
    {
        public string Body = "";
        public bool HostAnchor, StartAnchor, EndAnchor;
        public ResourceType Types = ResourceType.All;
        public sbyte Party; // 0 = sempre, 1 = solo terze parti, -1 = solo stesso sito
        public string[]? IncludeDomains, ExcludeDomains;

        public bool Matches(Request r)
        {
            if ((Types & r.Type) == 0) return false;
            if (Party == 1 && !r.ThirdParty) return false;
            if (Party == -1 && r.ThirdParty) return false;
            if (ExcludeDomains != null && r.PageSuffixes.Any(ExcludeDomains.Contains)) return false;
            if (IncludeDomains != null && !r.PageSuffixes.Any(IncludeDomains.Contains)) return false;
            return MatchUrl(r);
        }

        bool MatchUrl(Request r)
        {
            var u = r.Url;
            if (HostAnchor)
            {
                if (At(Body, 0, u, r.HostStart)) return true;
                for (int i = r.HostStart; i < r.HostEnd; i++)
                    if (u[i] == '.' && At(Body, 0, u, i + 1)) return true;
                return false;
            }
            if (StartAnchor) return At(Body, 0, u, 0);
            if (Body.Length == 0) return true;
            char c0 = Body[0];
            if (c0 == '^')
            {
                for (int i = 0; i <= u.Length; i++) if (At(Body, 0, u, i)) return true;
                return false;
            }
            for (int i = u.IndexOf(c0); i >= 0; i = u.IndexOf(c0, i + 1))
                if (At(Body, 0, u, i)) return true;
            return false;
        }

        /// <summary>Confronto con * (qualsiasi testo) e ^ (separatore o fine indirizzo).</summary>
        bool At(string p, int pi, string u, int ui)
        {
            while (pi < p.Length)
            {
                char c = p[pi];
                if (c == '*')
                {
                    while (pi < p.Length && p[pi] == '*') pi++;
                    if (pi == p.Length) return true;
                    char next = p[pi];
                    if (next == '^')
                    {
                        for (int k = ui; k <= u.Length; k++) if (At(p, pi, u, k)) return true;
                        return false;
                    }
                    for (int k = u.IndexOf(next, ui); k >= 0; k = u.IndexOf(next, k + 1))
                        if (At(p, pi, u, k)) return true;
                    return false;
                }
                if (c == '^')
                {
                    if (ui == u.Length) { pi++; continue; }
                    if (!IsSeparator(u[ui])) return false;
                    pi++; ui++;
                    continue;
                }
                if (ui >= u.Length || u[ui] != c) return false;
                pi++; ui++;
            }
            return !EndAnchor || ui == u.Length;
        }

        static bool IsSeparator(char c) => !(char.IsLetterOrDigit(c) || c is '_' or '-' or '.' or '%');
    }

    /// <summary>Regole indicizzate per dominio o per "parola" dell'indirizzo: se ne controllano poche per richiesta.</summary>
    sealed class RuleIndex
    {
        readonly Dictionary<string, List<NetRule>> _byHost = new(StringComparer.Ordinal);
        readonly Dictionary<string, List<NetRule>> _byToken = new(StringComparer.Ordinal);
        readonly List<NetRule> _rest = new();

        static readonly HashSet<string> CommonTokens = new(StringComparer.Ordinal)
        { "http", "https", "www", "com", "net", "org", "js", "html", "php", "png", "jpg", "gif", "it", "co" };

        public void Add(NetRule n)
        {
            var p = n.Body;
            if (n.HostAnchor)
            {
                int end = p.IndexOfAny(HostTerminators);
                var host = end < 0 ? p : p[..end];
                if (host.Contains('.') && (end < 0 || p[end] != '*'))
                {
                    AddTo(_byHost, host, n);
                    return;
                }
            }

            string? best = null;
            bool bestCommon = true;
            for (int i = 0; i < p.Length;)
            {
                if (!IsTokenChar(p[i])) { i++; continue; }
                int s = i;
                while (i < p.Length && IsTokenChar(p[i])) i++;
                bool leftOk = s > 0 ? p[s - 1] != '*' : n.StartAnchor || n.HostAnchor;
                bool rightOk = i < p.Length ? p[i] != '*' : n.EndAnchor;
                if (!leftOk || !rightOk || i - s < 2) continue;
                var tok = p[s..i];
                bool common = CommonTokens.Contains(tok);
                if (best == null || (bestCommon && !common) || (common == bestCommon && tok.Length > best.Length))
                {
                    best = tok;
                    bestCommon = common;
                }
            }
            if (best != null) AddTo(_byToken, best, n);
            else _rest.Add(n);
        }

        static readonly char[] HostTerminators = { '^', '/', '*', '|', ':', '?' };

        static void AddTo(Dictionary<string, List<NetRule>> d, string key, NetRule n)
        {
            if (!d.TryGetValue(key, out var list)) d[key] = list = new List<NetRule>(1);
            list.Add(n);
        }

        public bool Match(Request r)
        {
            foreach (var h in r.HostSuffixes)
                if (_byHost.TryGetValue(h, out var list) && Any(list, r)) return true;
            if (_byToken.Count > 0)
                foreach (var t in r.Tokens)
                    if (_byToken.TryGetValue(t, out var list) && Any(list, r)) return true;
            return Any(_rest, r);
        }

        static bool Any(List<NetRule> list, Request r)
        {
            foreach (var n in list) if (n.Matches(r)) return true;
            return false;
        }

        public void Trim()
        {
            _byHost.TrimExcess();
            _byToken.TrimExcess();
            _rest.TrimExcess();
        }
    }

    // ================================================================== Lettura delle liste

    sealed class RuleSet
    {
        // "||dominio^" senza opzioni (o solo $third-party): la grande maggioranza
        public readonly HashSet<string> Block = new(StringComparer.Ordinal);
        public readonly HashSet<string> Block3p = new(StringComparer.Ordinal);
        public readonly HashSet<string> Allow = new(StringComparer.Ordinal);
        // tutte le altre
        public readonly RuleIndex BlockRules = new(), AllowRules = new(), Important = new();
        // eccezioni di pagina
        public readonly HashSet<string> AllowPages = new(StringComparer.Ordinal);
        public readonly List<string> NoCosmetic = new(), NoGenericCosmetic = new();
        // cosmetici
        public string GenericCss = "";
        public readonly Dictionary<string, string> SiteCss = new(StringComparer.Ordinal);
        public int Count;

        static readonly string[] BadSelectorParts =
        {
            "{", "}", ":-abp-", ":has-text", ":xpath", ":matches-", ":upward", ":remove", ":style",
            ":contains", ":min-text-length", ":watch-attr", ":others", ":if(", ":matches-path", ":matches-css",
        };

        static readonly Dictionary<string, ResourceType> TypeNames = new(StringComparer.Ordinal)
        {
            ["script"] = ResourceType.Script, ["image"] = ResourceType.Image,
            ["stylesheet"] = ResourceType.Stylesheet, ["css"] = ResourceType.Stylesheet,
            ["xmlhttprequest"] = ResourceType.Xhr, ["xhr"] = ResourceType.Xhr,
            ["subdocument"] = ResourceType.Subdocument, ["frame"] = ResourceType.Subdocument,
            ["media"] = ResourceType.Media, ["font"] = ResourceType.Font, ["websocket"] = ResourceType.Websocket,
            ["ping"] = ResourceType.Ping, ["beacon"] = ResourceType.Ping, ["object"] = ResourceType.Object,
            ["other"] = ResourceType.Other, ["all"] = ResourceType.All,
        };

        public static RuleSet Parse(IEnumerable<string> lines)
        {
            var rs = new RuleSet();
            var generic = new HashSet<string>(StringComparer.Ordinal);
            var cosmeticExceptions = new HashSet<string>(StringComparer.Ordinal);
            var site = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var noCosmetic = new HashSet<string>(StringComparer.Ordinal);
            var noGeneric = new HashSet<string>(StringComparer.Ordinal);

            foreach (var raw in lines)
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] == '!' || line[0] == '[') continue;

                // --- Filtri cosmetici ---
                int ce = line.IndexOf("#@#", StringComparison.Ordinal);
                if (ce >= 0) { cosmeticExceptions.Add(line[(ce + 3)..]); continue; }
                if (line.Contains("#?#") || line.Contains("#$#") || line.Contains("#%#")) continue;
                int ci = line.IndexOf("##", StringComparison.Ordinal);
                if (ci >= 0)
                {
                    var domains = line[..ci];
                    var sel = line[(ci + 2)..];
                    if (sel.Length == 0 || sel.StartsWith("+js") || BadSelectorParts.Any(sel.Contains)) continue;
                    if (domains.Length == 0) { if (generic.Add(sel)) rs.Count++; continue; }
                    foreach (var d in domains.Split(','))
                    {
                        if (d.Length == 0 || d[0] == '~' || d.Contains('*')) continue;
                        var key = d.ToLowerInvariant();
                        if (!site.TryGetValue(key, out var list)) site[key] = list = new();
                        list.Add(sel);
                        rs.Count++;
                    }
                    continue;
                }

                // --- Filtri di rete ---
                if (ParseNetwork(line, rs, noCosmetic, noGeneric)) rs.Count++;
            }

            generic.ExceptWith(cosmeticExceptions);
            var sb = new StringBuilder();
            AppendCss(sb, generic.ToList());
            rs.GenericCss = sb.ToString();
            foreach (var (host, sels) in site)
            {
                var list = sels.Where(s => !cosmeticExceptions.Contains(s)).Distinct().ToList();
                if (list.Count == 0) continue;
                sb.Clear();
                AppendCss(sb, list);
                rs.SiteCss[host] = sb.ToString();
            }
            rs.NoCosmetic.AddRange(noCosmetic);
            rs.NoGenericCosmetic.AddRange(noGeneric);

            rs.BlockRules.Trim(); rs.AllowRules.Trim(); rs.Important.Trim();
            rs.SiteCss.TrimExcess();
            return rs;
        }

        static bool ParseNetwork(string line, RuleSet rs, HashSet<string> noCosmetic, HashSet<string> noGeneric)
        {
            bool exception = line.StartsWith("@@");
            if (exception) line = line[2..];

            // Espressione regolare /.../: non supportata (sono poche e costose)
            int d0 = line.LastIndexOf('$');
            var pattern = d0 >= 0 ? line[..d0] : line;
            if (pattern.Length > 2 && pattern[0] == '/' && pattern[^1] == '/') return false;

            var n = new NetRule();
            bool important = false, docEx = false, elemHide = false, genericHide = false;
            ResourceType include = 0, exclude = 0;

            int di = line.LastIndexOf('$');
            if (di >= 0 && di < line.Length - 1)
            {
                foreach (var opt0 in line[(di + 1)..].Split(','))
                {
                    var opt = opt0.Trim().ToLowerInvariant();
                    bool neg = opt.StartsWith('~');
                    var name = neg ? opt[1..] : opt;
                    if (name.StartsWith("domain=", StringComparison.Ordinal))
                    {
                        var inc = new List<string>(); var exc = new List<string>();
                        foreach (var d in name[7..].Split('|'))
                        {
                            if (d.Length == 0 || d.Contains('*')) continue;
                            if (d[0] == '~') exc.Add(d[1..]); else inc.Add(d);
                        }
                        if (inc.Count > 0) n.IncludeDomains = inc.ToArray();
                        if (exc.Count > 0) n.ExcludeDomains = exc.ToArray();
                        if (inc.Count == 0 && exc.Count == 0) return false;
                        continue;
                    }
                    switch (name)
                    {
                        case "third-party" or "3p": n.Party = (sbyte)(neg ? -1 : 1); break;
                        case "first-party" or "1p": n.Party = (sbyte)(neg ? 1 : -1); break;
                        case "important": important = true; break;
                        case "match-case": break;
                        case "document" or "doc" when exception: docEx = true; break;
                        case "elemhide" or "ehide" when exception: elemHide = true; break;
                        case "generichide" or "ghide" when exception: genericHide = true; break;
                        default:
                            if (TypeNames.TryGetValue(name, out var t)) { if (neg) exclude |= t; else include |= t; break; }
                            return false; // popup, csp, redirect, removeparam, ...: non supportate
                    }
                }
                line = line[..di];
            }

            n.Types = (include != 0 ? include : ResourceType.All) & ~exclude;
            if (n.Types == 0 && !(docEx || elemHide || genericHide)) return false;

            if (line.StartsWith("||")) { n.HostAnchor = true; line = line[2..]; }
            else if (line.StartsWith('|')) { n.StartAnchor = true; line = line[1..]; }
            if (line.EndsWith('|')) { n.EndAnchor = true; line = line[..^1]; }
            if (!n.HostAnchor && !n.StartAnchor) line = line.TrimStart('*');
            if (!n.EndAnchor) line = line.TrimEnd('*');
            n.Body = line.ToLowerInvariant();

            // Eccezioni di pagina: valgono per il sito indicato
            if (docEx || elemHide || genericHide)
            {
                if (!n.HostAnchor) return false;
                int end = n.Body.IndexOfAny(new[] { '^', '/', '*', '|', ':', '?' });
                var host = end < 0 ? n.Body : n.Body[..end];
                if (!host.Contains('.') || (end >= 0 && n.Body[end..] is not ("^" or "/"))) return false;
                if (docEx) rs.AllowPages.Add(host);
                if (docEx || elemHide) noCosmetic.Add(host);
                if (genericHide) noGeneric.Add(host);
                return true;
            }

            // Troppo generica: bloccherebbe mezzo web
            if (n.Body.Length < 3 && !n.HostAnchor && n.IncludeDomains == null) return false;

            // Il caso più comune: ||dominio^ senza altre condizioni
            bool simpleHost = n.HostAnchor && !n.EndAnchor && n.Types == ResourceType.All && n.Party >= 0
                              && n.IncludeDomains == null && n.ExcludeDomains == null && !important
                              && n.Body.EndsWith('^') && n.Body.IndexOfAny(new[] { '^', '/', '*', '|', ':', '?' }) == n.Body.Length - 1
                              && n.Body.Contains('.');
            if (simpleHost)
            {
                var host = n.Body[..^1];
                if (exception) { if (n.Party == 0) rs.Allow.Add(host); else rs.AllowRules.Add(n); }
                else (n.Party == 1 ? rs.Block3p : rs.Block).Add(host);
                return true;
            }

            (exception ? rs.AllowRules : important ? rs.Important : rs.BlockRules).Add(n);
            return true;
        }

        /// <summary>
        /// Raggruppa i selettori a blocchi: un selettore non valido invalida solo il suo blocco,
        /// non tutto il foglio di stile.
        /// </summary>
        public static void AppendCss(StringBuilder sb, List<string> selectors)
        {
            const int chunk = 40;
            for (int i = 0; i < selectors.Count; i += chunk)
            {
                sb.AppendJoin(',', selectors.Skip(i).Take(chunk));
                sb.Append("{display:none!important}\n");
            }
        }
    }
}
