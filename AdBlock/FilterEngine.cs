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
    const string UboBase = "https://ublockorigin.github.io/uAssets/filters/";

    /// <summary>Le liste predefinite di uBlock Origin / Brave: EasyList e le liste "uBlock filters".</summary>
    static readonly (string Name, string Url)[] Lists =
    {
        ("easylist.txt",        "https://easylist.to/easylist/easylist.txt"),
        ("easyprivacy.txt",     "https://easylist.to/easylist/easyprivacy.txt"),
        ("easylistitaly.txt",   "https://easylist-downloads.adblockplus.org/easylistitaly.txt"),
        ("ubo-filters.txt",     UboBase + "filters.txt"),
        ("ubo-badware.txt",     UboBase + "badware.txt"),
        ("ubo-privacy.txt",     UboBase + "privacy.txt"),
        ("ubo-quick-fixes.txt", UboBase + "quick-fixes.txt"),
        ("ubo-unbreak.txt",     UboBase + "unbreak.txt"),
    };

    /// <summary>File inclusi con !#include (solo dalla cartella delle liste di uBlock): nome in cache.</summary>
    static string IncludeCacheName(string name) => "ubo-inc-" + name;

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

            async Task Fetch(string path, string url, int minSize)
            {
                bool stale = !File.Exists(path) || DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > MaxAge;
                if (!forceUpdate && !stale) return;
                var tmp = path + ".tmp";
                try
                {
                    // Scaricata direttamente su file, senza tenere la lista intera in memoria.
                    using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                    resp.EnsureSuccessStatusCode();
                    await using (var fs = File.Create(tmp))
                        await resp.Content.CopyToAsync(fs).ConfigureAwait(false);
                    if (new FileInfo(tmp).Length > minSize) File.Move(tmp, path, overwrite: true);
                }
                catch { /* offline: si usa la copia in cache, se c'è */ }
                finally { try { File.Delete(tmp); } catch { } }
            }

            var files = new List<string>();
            foreach (var (name, url) in Lists)
            {
                var path = Path.Combine(CacheDir, name);
                await Fetch(path, url, 1000).ConfigureAwait(false);
                if (!File.Exists(path)) continue;
                files.Add(path);
                // Le liste di uBlock sono divise in più file (!#include): si scaricano anche quelli.
                if (url.StartsWith(UboBase, StringComparison.Ordinal))
                    foreach (var inc in IncludesOf(path).Distinct().ToList())
                        await Fetch(Path.Combine(CacheDir, IncludeCacheName(inc)), UboBase + inc, 0).ConfigureAwait(false);
            }

            if (files.Count > 0)
            {
                string? Inc(string n) => n.Contains('/') || n.Contains('\\') || n.Contains("..") ? null : Path.Combine(CacheDir, IncludeCacheName(n));
                // Lette riga per riga: in memoria resta solo il risultato, non i testi delle liste.
                _rules = await Task.Run(() => RuleSet.Parse(files.SelectMany(f => ReadList(f, Inc)))).ConfigureAwait(false);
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
    /// gli spazi pubblicitari generici. I CSS dei singoli siti NON stanno qui (vedi BuildSiteScript):
    /// questo script viene letto in ogni pagina e in ogni riquadro, e con i dati di tutti i siti pesava
    /// ~1,6 MB di memoria per riquadro. <paramref name="disabledSites"/>: siti con la protezione spenta.
    /// </summary>
    public string BuildCosmeticScript(IEnumerable<string> disabledSites)
    {
        var r = _rules;
        if (r == null) return "";
        if (_cosmeticVersion != Version || _cosmeticData == null)
        {
            _cosmeticData = $"const G={JsonSerializer.Serialize(r.GenericCss, Json)},S=\"\"," +
                            $"X={JsonSerializer.Serialize(r.NoCosmetic, Json)},XG={JsonSerializer.Serialize(r.NoGenericCosmetic, Json)};";
            _cosmeticVersion = Version;
        }
        var user = JsonSerializer.Serialize(disabledSites.Select(s => s.ToLowerInvariant()), Json);
        return CosmeticTemplate.Replace("__DATA__", _cosmeticData).Replace("__USER__", user);
    }

    /// <summary>
    /// Script con le regole di UN sito (CSS per sito e scriptlet), registrato sulla scheda quando ci si naviga
    /// (pagina principale o riquadro). Usa gli stessi modelli dello script completo, con i dati ridotti alle
    /// chiavi di quell'host: nelle pagine di altri host non trova nulla e non fa niente.
    /// Vuoto se il sito non ha regole proprie (la grande maggioranza).
    /// </summary>
    public string BuildSiteScript(string host, IEnumerable<string> disabledSites, bool cosmetic)
    {
        var r = _rules;
        if (r == null || host.Length == 0) return "";
        var keys = Keys(host.ToLowerInvariant());
        var sb = new StringBuilder();
        var user = JsonSerializer.Serialize(disabledSites.Select(s => s.ToLowerInvariant()), Json);

        // Scriptlet: stessa tabella compatta di prima, con le sole chiamate di queste chiavi.
        if (keys.Any(r.Scriptlets.ContainsKey))
        {
            var table = new StringBuilder("\n");
            var offsets = new Dictionary<string, int>(StringComparer.Ordinal);
            string Pack(Dictionary<string, List<string>> d)
            {
                var p = new StringBuilder("\n");
                foreach (var k in keys)
                {
                    if (!d.TryGetValue(k, out var calls)) continue;
                    p.Append(k).Append('\t');
                    bool first = true;
                    foreach (var call in calls.Distinct())
                    {
                        if (!offsets.TryGetValue(call, out var off))
                        {
                            offsets[call] = off = table.Length;
                            table.Append(call).Append('\n');
                        }
                        if (!first) p.Append(',');
                        p.Append(ToBase36(off));
                        first = false;
                    }
                    p.Append('\n');
                }
                return p.ToString();
            }
            var s = Pack(r.Scriptlets);
            var e = Pack(r.ScriptletExceptions);
            var data = $"const T={JsonSerializer.Serialize(table.ToString(), Json)},S={JsonSerializer.Serialize(s, Json)},E={JsonSerializer.Serialize(e, Json)};";
            sb.Append(ScriptletTemplate.Replace("__USER__", user).Replace("__DATA__", data));
        }

        // CSS del sito (nessun CSS generico: quello è nello script di tutte le pagine).
        if (cosmetic)
        {
            var sites = new StringBuilder();
            foreach (var k in keys)
                if (r.SiteCss.TryGetValue(k, out var css)) sites.Append('\u0002').Append(k).Append('\u0001').Append(css);
            if (sites.Length > 0)
            {
                var data = $"const G=\"\",S={JsonSerializer.Serialize(sites.ToString(), Json)}," +
                           $"X={JsonSerializer.Serialize(r.NoCosmetic.Where(keys.Contains), Json)},XG=[];";
                sb.Append(CosmeticTemplate.Replace("__DATA__", data).Replace("__USER__", user));
            }
        }
        return sb.ToString();
    }

    /// <summary>Le chiavi con cui gli script cercano le regole di un host (stesso calcolo del JavaScript).</summary>
    internal static List<string> Keys(string host)
    {
        var keys = new List<string>();
        for (var p = host; ;)
        {
            keys.Add(p);
            int j = p.LastIndexOf('.');
            if (j > 0) keys.Add(p[..j] + ".*");
            int i = p.IndexOf('.');
            if (i < 0) break;
            p = p[(i + 1)..];
        }
        return keys;
    }

    static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    const string CosmeticTemplate = """
        (()=>{if(window!==window.top)return;
        const h=location.hostname.toLowerCase();if(!h)return;
        __DATA__const U=__USER__;
        const suf=[];for(let p=h;;){suf.push(p);const j=p.lastIndexOf('.');if(j>0)suf.push(p.slice(0,j)+'.*');const i=p.indexOf('.');if(i<0)break;p=p.slice(i+1);}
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

    // ================================================================== Scriptlet (+js)

    string? _scriptletData;
    int _scriptletVersion = -1;

    /// <summary>
    /// Versione con i dati di TUTTI i siti: LightWeb non la usa più (vedi BuildSiteScript), resta per le prove.
    /// Script degli "scriptlet" delle liste di uBlock (regole sito##+js(nome, argomenti)): piccoli interventi
    /// nella pagina per gli annunci che non si possono bloccare come richieste (es. Netflix, siti di streaming).
    /// Gira in ogni riquadro, prima degli script della pagina.
    /// </summary>
    public string BuildScriptletScript(IEnumerable<string> disabledSites)
    {
        var r = _rules;
        if (r == null || r.Scriptlets.Count == 0) return "";
        if (_scriptletVersion != Version || _scriptletData == null)
        {
            // Formato compatto (lo script viene letto in ogni pagina e riquadro): T = chiamate distinte,
            // una per riga, argomenti separati da tab; S/E = "\nsito\tposizioni in T (base 36)".
            var table = new StringBuilder("\n");
            var offsets = new Dictionary<string, int>(StringComparer.Ordinal);
            string Pack(Dictionary<string, List<string>> d)
            {
                var sb = new StringBuilder("\n");
                foreach (var (host, calls) in d)
                {
                    sb.Append(host).Append('\t');
                    bool first = true;
                    foreach (var call in calls.Distinct())
                    {
                        if (!offsets.TryGetValue(call, out var off))
                        {
                            offsets[call] = off = table.Length;
                            table.Append(call).Append('\n');
                        }
                        if (!first) sb.Append(',');
                        sb.Append(ToBase36(off));
                        first = false;
                    }
                    sb.Append('\n');
                }
                return sb.ToString();
            }
            var s = Pack(r.Scriptlets);
            var e = Pack(r.ScriptletExceptions);
            _scriptletData = $"const T={JsonSerializer.Serialize(table.ToString(), Json)},S={JsonSerializer.Serialize(s, Json)},E={JsonSerializer.Serialize(e, Json)};";
            _scriptletVersion = Version;
        }
        var user = JsonSerializer.Serialize(disabledSites.Select(s => s.ToLowerInvariant()), Json);
        return ScriptletTemplate.Replace("__USER__", user).Replace("__DATA__", _scriptletData);
    }

    /// <summary>
    /// Motore degli scriptlet: scelta delle regole del sito aperto e implementazione degli scriptlet più usati
    /// nelle liste di uBlock (compatibili per nome e argomenti). Condiviso con la versione Linux
    /// (linux/update-shared.ps1 lo copia in scriptlets.js). __DATA__ = S ed E, __USER__ = siti con lo scudo spento.
    /// </summary>
    const string ScriptletTemplate = """
        (()=>{const h=location.hostname.toLowerCase();if(!h)return;
        __DATA__const U=__USER__;
        const keys=[];for(let p=h;;){keys.push(p);const j=p.lastIndexOf('.');if(j>0)keys.push(p.slice(0,j)+'.*');const i=p.indexOf('.');if(i<0)break;p=p.slice(i+1);}
        if(keys.some(k=>U.includes(k)))return;
        const get=(D,k)=>{const m='\n'+k+'\t',i=D.indexOf(m);if(i<0)return[];const b=i+m.length;return D.slice(b,D.indexOf('\n',b)).split(',').map(x=>parseInt(x,36));};
        const call=o=>T.slice(o,T.indexOf('\n',o)).split('\t');
        let C=[],X=[];for(const k of keys){C=C.concat(get(S,k));X=X.concat(get(E,k));}
        if(!C.length||X.some(o=>!call(o)[0]))return;
        const JP=JSON.parse,JS=JSON.stringify,W=window;
        const M='lw'+Math.random().toString(36).slice(2);
        W.addEventListener('error',e=>{if(String(e.message||'').includes(M)){e.preventDefault();e.stopImmediatePropagation();}},true);
        const R=s=>{if(s==null||s==='')return/^/;const m=/^\/(.+)\/([dimsuvy]*)$/.exec(s);if(m){try{return new RegExp(m[1],m[2]);}catch(e){return/(?!)/;}}return new RegExp(String(s).replace(/[.*+?^${}()|[\]\\]/g,'\\$&'));};
        const P=s=>{s=s==null?'':String(s);const n=s.startsWith('!');const r=R(n?s.slice(1):s);return x=>r.test(String(x))!==n;};
        const own=(o,k)=>Object.prototype.hasOwnProperty.call(o,k);
        const trap=(chain,mk)=>{const go=(o,path)=>{const i=path.indexOf('.'),p=i<0?path:path.slice(0,i);
            const d=Object.getOwnPropertyDescriptor(o,p);if(d&&!d.configurable)return;let v;try{v=o[p];}catch(e){}
            if(i<0){try{Object.defineProperty(o,p,Object.assign({configurable:true,enumerable:true},mk(v)));}catch(e){}return;}
            const rest=path.slice(i+1);if(v instanceof Object||(typeof v==='object'&&v!==null)){go(v,rest);return;}
            let cur=v;try{Object.defineProperty(o,p,{configurable:true,enumerable:true,get(){return cur;},set(x){cur=x;if(x instanceof Object)go(x,rest);}});}catch(e){}};
          go(W,String(chain).replace(/^window\./,''));};
        const K=raw=>{const t={undefined:[undefined],false:[false],true:[true],null:[null],'':[''],"''":[''],'""':[''],emptyStr:[''],
            noopFunc:[function(){}],trueFunc:[function(){return true;}],falseFunc:[function(){return false;}],throwFunc:[function(){throw new Error(M);}],
            noopCallbackFunc:[function(){return function(){};}],emptyObj:[{}],emptyArr:[[]],yes:['yes'],no:['no'],NaN:[NaN],Infinity:[Infinity],'-Infinity':[-Infinity]};
          raw=raw==null?'':String(raw);if(own(t,raw))return t[raw];if(/^-?\d+(\.\d+)?$/.test(raw))return[Number(raw)];return null;};
        const KNOWN=new Set(['url','method','headers','body','credentials','cache','mode','redirect','referrer','referrerPolicy','integrity','keepalive','signal','duplex']);
        const props=s=>{const out=[];for(const part of String(s||'').split(/\s+/)){if(!part)continue;if(part==='*'){out.push(['url',/^/]);continue;}
            const i=part.indexOf(':');if(i>0&&KNOWN.has(part.slice(0,i)))out.push([part.slice(0,i),R(part.slice(i+1))]);else out.push(['url',R(part)]);}return out;};
        const mt=(pp,d)=>pp.every(([k,r])=>d[k]!==undefined&&r.test(String(d[k])));
        const freq=a=>{let d={};try{const i=a[0];d=i instanceof Request?{url:i.url,method:i.method,mode:i.mode,credentials:i.credentials,cache:i.cache,redirect:i.redirect,referrer:i.referrer}:{url:String(i)};
            if(a[1]&&typeof a[1]==='object')for(const k in a[1])d[k]=a[1][k];}catch(e){}return d;};
        const kv=ex=>{const o={};for(let i=0;i+1<ex.length;i+=2)o[ex[i]]=ex[i+1];return o;};
        const jw=(o,parts,i,cb)=>{if(o===null||typeof o!=='object')return;const k=parts[i],last=i===parts.length-1;
            const ks=(k==='[]'||k==='*')?Object.keys(o):own(o,k)?[k]:[];for(const x of ks){if(last)cb(o,x);else jw(o[x],parts,i+1,cb);}};
        const prune=(o,pp,np)=>{if(!o||typeof o!=='object')return o;const A=String(pp||'').split(/ +/).filter(Boolean),N=String(np||'').split(/ +/).filter(Boolean);if(!A.length)return o;
            for(const n of N){let f=false;jw(o,n.split('.'),0,()=>{f=true;});if(!f)return o;}
            for(const p of A)jw(o,p.split('.'),0,(w,k)=>{try{delete w[k];}catch(e){}});return o;};
        const ready=(beh,run)=>{beh=String(beh||'');const go=()=>{run();if(beh.includes('stay')&&document.documentElement){let q=0;new MutationObserver(()=>{if(q)return;q=1;requestAnimationFrame(()=>{q=0;run();});}).observe(document.documentElement,{childList:true,subtree:true,attributes:true});}};
            if(beh.includes('asap')&&document.documentElement)return go();
            if(beh.includes('complete')){if(document.readyState==='complete')go();else W.addEventListener('load',go,{once:true});return;}
            if(document.readyState==='loading')document.addEventListener('DOMContentLoaded',go,{once:true});else go();};
        const wrap=(o,k,h)=>{try{const f=o[k];if(typeof f!=='function')return;o[k]=new Proxy(f,{apply:(t,th,a)=>h(t,th,a)});}catch(e){}};
        const timer=(name,needle,delay)=>{if(!needle&&!delay)return;const t=P(needle);let dn=false,dv=null;if(delay){dn=String(delay).startsWith('!');dv=Number(dn?String(delay).slice(1):delay);}
            wrap(W,name,(f,th,a)=>{let s='';try{s=String(a[0]);}catch(e){}if(t(s)&&(dv===null||(Number(a[1]||0)===dv)!==dn))return Reflect.apply(f,th,[function(){},a[1]]);return Reflect.apply(f,th,a);});};
        const boost=(name,needle,delay,b)=>{const t=P(needle),d=delay==null||delay===''?1000:delay,k=Math.max(0.001,Math.min(50,Number(b)||0.05));
            wrap(W,name,(f,th,a)=>{let s='';try{s=String(a[0]);}catch(e){}if(t(s)&&(d==='*'||Number(a[1])===Number(d)))a[1]=Number(a[1])*k;return Reflect.apply(f,th,a);});};
        const store=(which,key,val)=>{if(!key)return;try{const st=W[which];if(val==='$remove$'){const r=R(key);for(const k of Object.keys(st))if(k===key||(String(key).startsWith('/')&&r.test(k)))st.removeItem(k);return;}
            const ok={undefined:1,false:1,true:1,null:1,'':1,emptyArr:1,emptyObj:1,yes:1,no:1,on:1,off:1,accept:1,accepted:1,reject:1,rejected:1,allowed:1,denied:1};
            if(val==null||val==='undefined'){st.removeItem(key);return;}let v=String(val);if(!own(ok,v)&&!/^-?\d+$/.test(v))return;if(v==='emptyArr')v='[]';else if(v==='emptyObj')v='{}';st.setItem(key,v);}catch(e){}};
        const L={
          'set'(chain,raw,how){const k=K(raw);if(!k||!chain)return;let v=k[0];const c=v;
            if(how==='asFunction')v=function(){return c;};else if(how==='asCallback')v=function(){return function(){return c;};};
            else if(how==='asResolved')v=Promise.resolve(c);else if(how==='asRejected'){v=Promise.reject(c);v.catch(()=>{});}
            trap(chain,()=>({get(){return v;},set(){}}));},
          aopr(chain){if(chain)trap(chain,()=>({get(){throw new ReferenceError(M);},set(){}}));},
          aopw(chain){if(chain)trap(chain,cur=>{const v=cur;return{get(){return v;},set(){throw new ReferenceError(M);}};});},
          acs(chain,needle,ctx){if(!chain)return;const rn=R(needle),rc=ctx?R(ctx):null,me=document.currentScript;
            const chk=()=>{const s=document.currentScript;if(!(s instanceof HTMLScriptElement)||s===me)return;if(rc&&!rc.test(s.src))return;if(rn.test(s.textContent||''))throw new ReferenceError(M);};
            trap(chain,cur=>{let v=cur;return{get(){chk();return v;},set(x){chk();v=x;}};});},
          aost(chain,needle){if(!chain)return;const t=P(needle);const chk=()=>{if(t(new Error().stack||''))throw new ReferenceError(M);};
            trap(chain,cur=>{let v=cur;return{get(){chk();return v;},set(x){chk();v=x;}};});},
          nowoif(needle){const t=P(needle);wrap(W,'open',(f,th,a)=>{if(t(String(a[0]==null?'':a[0])))return{closed:false,close(){this.closed=true;},focus(){},blur(){},postMessage(){},location:{href:''}};return Reflect.apply(f,th,a);});},
          rmnt(nn,needle){if(!nn)return;const rx=/^\/.+\/[a-z]*$/.test(nn)?R(nn):null,want=String(nn).toLowerCase(),rt=R(needle);
            const zap=n=>{if(!n||!n.nodeName)return;const name=n.nodeName.toLowerCase();if(!(rx?rx.test(name):name===want))return;if(!rt.test(n.textContent||''))return;
              if(n.nodeType===3||name==='script')n.textContent='';else if(n.remove)n.remove();};
            const scan=()=>{if(!document.documentElement)return;const it=document.createTreeWalker(document.documentElement,5);let n;while((n=it.nextNode()))zap(n);};
            scan();new MutationObserver(ms=>{for(const m of ms)for(const n of m.addedNodes){zap(n);if(n.nodeType===3)zap(n.parentNode);}}).observe(document,{childList:true,subtree:true});},
          nostif(n,d){timer('setTimeout',n,d);},
          nosiif(n,d){timer('setInterval',n,d);},
          'nano-stb'(n,d,b){boost('setTimeout',n,d,b);},
          'nano-sib'(n,d,b){boost('setInterval',n,d,b);},
          aeld(type,pat){if(!type&&!pat)return;const tt=P(type),tp=P(pat);
            wrap(EventTarget.prototype,'addEventListener',(f,th,a)=>{let s='';try{const h=a[1];s=typeof h==='function'?String(h):h&&typeof h.handleEvent==='function'?String(h.handleEvent):String(h);}catch(e){}
              if(tt(String(a[0]))&&tp(s))return;return Reflect.apply(f,th,a);});},
          'no-fetch-if'(p,body){if(!p)return;const pp=props(p);
            wrap(W,'fetch',(f,th,a)=>{if(!mt(pp,freq(a)))return Reflect.apply(f,th,a);const txt=body==='emptyObj'?'{}':body==='emptyArr'?'[]':'';
              return Promise.resolve(new Response(txt,{status:200,statusText:'OK',headers:{'Content-Type':txt?'application/json':'text/plain'}}));});},
          'no-xhr-if'(p,dir){if(!p)return;const pp=props(p),X=XMLHttpRequest.prototype,oo=X.open,os=X.send;
            X.open=function(m,u){try{this.__lwBlock=mt(pp,{method:String(m),url:String(u)});this.__lwUrl=String(u);}catch(e){}return oo.apply(this,arguments);};
            X.send=function(){if(!this.__lwBlock)return os.apply(this,arguments);const x=this,txt=dir==='true'?'true':'';
              const def=(k,v)=>{try{Object.defineProperty(x,k,{configurable:true,get:()=>v});}catch(e){}};
              setTimeout(()=>{def('readyState',4);def('status',200);def('statusText','OK');def('responseURL',x.__lwUrl||'');def('responseText',txt);def('response',x.responseType==='json'?null:txt);
                for(const ev of['readystatechange','load','loadend'])x.dispatchEvent(ev==='readystatechange'?new Event(ev):new ProgressEvent(ev));},1);};},
          'json-prune'(pp,np){if(!pp)return;wrap(JSON,'parse',(f,th,a)=>prune(Reflect.apply(f,th,a),pp,np));
            wrap(Response.prototype,'json',(f,th,a)=>Reflect.apply(f,th,a).then(o=>prune(o,pp,np)));},
          'json-prune-fetch-response'(pp,np,...ex){if(!pp)return;const o=kv(ex),pm=o.propsToMatch?props(o.propsToMatch):null;
            wrap(W,'fetch',(f,th,a)=>{const pr=Reflect.apply(f,th,a);if(pm&&!mt(pm,freq(a)))return pr;
              return pr.then(r=>r.clone().text().then(t=>{let j;try{j=JP(t);}catch(e){return r;}prune(j,pp,np);
                const n=new Response(JS(j),{status:r.status,statusText:r.statusText,headers:r.headers});
                try{Object.defineProperties(n,{url:{value:r.url},type:{value:r.type},redirected:{value:r.redirected}});}catch(e){}return n;}).catch(()=>r));});},
          'json-prune-xhr-response'(pp,np,...ex){if(!pp)return;const o=kv(ex),pm=o.propsToMatch?props(o.propsToMatch):null,X=XMLHttpRequest.prototype,oo=X.open;
            const gR=Object.getOwnPropertyDescriptor(X,'response').get,gT=Object.getOwnPropertyDescriptor(X,'responseText').get;
            X.open=function(m,u){try{if(!pm||mt(pm,{method:String(m),url:String(u)})){const x=this;let done=false,val;
              const fix=()=>{if(x.readyState!==4)return undefined;if(done)return val;done=true;val=gR.call(x);
                if(typeof val==='string'){try{val=JS(prune(JP(val),pp,np));}catch(e){}}else if(val&&typeof val==='object')prune(val,pp,np);return val;};
              Object.defineProperty(x,'response',{configurable:true,get(){const v=fix();return v===undefined?gR.call(x):v;}});
              Object.defineProperty(x,'responseText',{configurable:true,get(){const v=fix();return typeof v==='string'?v:gT.call(x);}});}}catch(e){}
              return oo.apply(this,arguments);};},
          'noeval-if'(n){const t=P(n);wrap(W,'eval',(f,th,a)=>{if(t(String(a[0])))return;return Reflect.apply(f,th,a);});},
          noeval(){wrap(W,'eval',()=>undefined);},
          ra(at,sel,beh){if(!at)return;const A=String(at).split(/\s*\|\s*/).filter(Boolean);const s=sel||A.map(a=>'['+CSS.escape(a)+']').join(',');
            ready(beh,()=>{try{for(const e of document.querySelectorAll(s))for(const a of A)if(e.hasAttribute(a))e.removeAttribute(a);}catch(e){}});},
          rc(cl,sel,beh){if(!cl)return;const A=String(cl).split(/\s*\|\s*/).filter(Boolean);const s=sel||A.map(c=>'.'+CSS.escape(c)).join(',');
            ready(beh,()=>{try{for(const e of document.querySelectorAll(s))for(const c of A)e.classList.remove(c);}catch(e){}});},
          'set-local-storage-item'(k,v){store('localStorage',k,v);},
          'set-session-storage-item'(k,v){store('sessionStorage',k,v);},
          'remove-cookie'(n){const t=P(n);const run=()=>{try{for(const c of document.cookie.split(';')){const k=c.split('=')[0].trim();if(!k||!t(k))continue;
              const ex='=;expires=Thu, 01 Jan 1970 00:00:00 GMT;path=/',hs=location.hostname;document.cookie=k+ex;document.cookie=k+ex+';domain='+hs;document.cookie=k+ex+';domain=.'+hs.split('.').slice(-2).join('.');}}catch(e){}};
            run();W.addEventListener('beforeunload',run);document.addEventListener('visibilitychange',run);},
        };
        const A={'set-constant':'set','abort-on-property-read':'aopr','abort-on-property-write':'aopw','abort-current-script':'acs','abort-current-inline-script':'acs',acis:'acs',
          'abort-on-stack-trace':'aost','no-window-open-if':'nowoif','window.open-defuser':'nowoif','prevent-window-open':'nowoif','remove-node-text':'rmnt',
          'no-setTimeout-if':'nostif','setTimeout-defuser':'nostif','prevent-setTimeout':'nostif','no-setInterval-if':'nosiif','setInterval-defuser':'nosiif','prevent-setInterval':'nosiif',
          'adjust-setTimeout':'nano-stb','nano-setTimeout-booster':'nano-stb','adjust-setInterval':'nano-sib','nano-setInterval-booster':'nano-sib',
          'addEventListener-defuser':'aeld','prevent-addEventListener':'aeld','prevent-fetch':'no-fetch-if','prevent-xhr':'no-xhr-if',
          'prevent-eval-if':'noeval-if','silent-noeval':'noeval','remove-attr':'ra','remove-class':'rc','cookie-remover':'remove-cookie'};
        const xs=new Set(X),seen=new Set();
        for(const o of C){if(xs.has(o)||seen.has(o))continue;seen.add(o);const a=call(o),f=L[A[a[0]]||a[0]];if(f)try{f(...a.slice(1));}catch(e){}}
        })();
        """;

    static string ToBase36(int n)
    {
        const string digits = "0123456789abcdefghijklmnopqrstuvwxyz";
        if (n == 0) return "0";
        var c = new Stack<char>();
        while (n > 0) { c.Push(digits[n % 36]); n /= 36; }
        return new string(c.ToArray());
    }

    /// <summary>Argomenti di +js(...): separati da virgole ("\," è una virgola vera), virgolette esterne tolte.</summary>
    internal static List<string> SplitScriptletArgs(string body)
    {
        var args = new List<string>();
        var cur = new StringBuilder();
        for (int i = 0; i < body.Length; i++)
        {
            char c = body[i];
            if (c == '\\' && i + 1 < body.Length && body[i + 1] == ',') { cur.Append(','); i++; }
            else if (c == ',') { args.Add(cur.ToString()); cur.Clear(); }
            else cur.Append(c);
        }
        args.Add(cur.ToString());
        for (int i = 0; i < args.Count; i++)
        {
            var a = args[i].Trim();
            if (a.Length >= 2 && (a[0] is '\'' or '"' or '`') && a[^1] == a[0]) a = a[1..^1];
            args[i] = a;
        }
        if (args.Count > 0 && args[0].EndsWith(".js", StringComparison.Ordinal)) args[0] = args[0][..^3];
        while (args.Count > 1 && args[^1].Length == 0) args.RemoveAt(args.Count - 1);
        return args;
    }

    // ================================================================== Liste: direttive !#if / !#include

    /// <summary>Ambiente per le direttive !#if delle liste di uBlock: LightWeb per Windows usa Chromium.</summary>
    static readonly HashSet<string> EnvTrue = new(StringComparer.Ordinal) { "env_chromium", "env_edge" };

    internal static bool EvalCondition(string expr)
    {
        expr = expr.Replace("(", "").Replace(")", "");
        return expr.Split("||").Any(or => or.Split("&&").All(t =>
        {
            t = t.Trim();
            bool neg = t.StartsWith('!');
            if (neg) t = t[1..].Trim();
            return EnvTrue.Contains(t) != neg;
        }));
    }

    /// <summary>Righe di una lista con le direttive applicate (blocchi !#if, file !#include della stessa cartella).</summary>
    static IEnumerable<string> ReadList(string path, Func<string, string?> includePath, int depth = 0)
    {
        var stack = new Stack<bool>();
        foreach (var raw in File.ReadLines(path))
        {
            if (raw.StartsWith("!#", StringComparison.Ordinal))
            {
                var l = raw.Trim();
                if (l.StartsWith("!#if ", StringComparison.Ordinal)) { stack.Push(EvalCondition(l[5..])); continue; }
                if (l == "!#else") { if (stack.Count > 0) stack.Push(!stack.Pop()); continue; }
                if (l == "!#endif") { if (stack.Count > 0) stack.Pop(); continue; }
                if (l.StartsWith("!#include ", StringComparison.Ordinal))
                {
                    if (stack.All(b => b) && depth < 3 && includePath(l[10..].Trim()) is { } inc && File.Exists(inc))
                        foreach (var x in ReadList(inc, includePath, depth + 1)) yield return x;
                    continue;
                }
            }
            if (stack.Count == 0 || stack.All(b => b)) yield return raw;
        }
    }

    static IEnumerable<string> IncludesOf(string path) =>
        File.ReadLines(path).Where(l => l.StartsWith("!#include ", StringComparison.Ordinal))
            .Select(l => l[10..].Trim()).Where(n => n.Length > 0 && !n.Contains('/') && !n.Contains('\\') && !n.Contains(".."));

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
        // scriptlet: sito -> chiamate in JSON (["nome", "arg1", ...]); eccezioni (#@#+js e ~sito)
        public readonly Dictionary<string, List<string>> Scriptlets = new(StringComparer.Ordinal);
        public readonly Dictionary<string, List<string>> ScriptletExceptions = new(StringComparer.Ordinal);
        public int Count;

        static readonly string[] BadSelectorParts =
        {
            "{", "}", ":-abp-", ":has-text", ":xpath", ":matches-", ":upward", ":remove", ":style",
            ":contains", ":min-text-length", ":watch-attr", ":others", ":if(", ":if-not(", ":matches-path", ":matches-css", ":spath",
        };

        static void AddTo(Dictionary<string, List<string>> d, string key, string value)
        {
            if (!d.TryGetValue(key, out var list)) d[key] = list = new();
            list.Add(value);
        }

        /// <summary>sito##+js(nome, argomenti) e le eccezioni sito#@#+js(...) / #@#+js() (tutti spenti).</summary>
        static void ParseScriptlet(string line, int at, bool exception, RuleSet rs)
        {
            var domains = line[..at];
            var body = line[(at + (exception ? 7 : 6))..];
            if (!body.EndsWith(')')) return;
            var args = SplitScriptletArgs(body[..^1]);
            if (args[0].StartsWith("trusted-", StringComparison.Ordinal)) return;
            if (domains.Length == 0) return; // scriptlet generici: uBlock stesso non li applica ovunque
            if (args.Any(a => a.Contains('\n') || a.Contains('\t'))) return;
            var json = string.Join('\t', args); // formato della tabella dello script (vedi BuildScriptletScript)
            foreach (var d0 in domains.Split(','))
            {
                var d = d0.Trim().ToLowerInvariant();
                bool neg = d.StartsWith('~');
                if (neg) d = d[1..];
                if (d.Length == 0 || (d.Contains('*') && !(d.EndsWith(".*") && d.IndexOf('*') == d.Length - 1)) || d.Contains('/')) continue;
                AddTo(exception || neg ? rs.ScriptletExceptions : rs.Scriptlets, d, json);
                if (!exception && !neg) rs.Count++;
            }
        }

        /// <summary>La regola che una riga "...$badfilter" annulla (stessa riga senza quell'opzione).</summary>
        static string? BadFilterTarget(string line)
        {
            int di = line.LastIndexOf('$');
            if (di < 0) return null;
            var opts = line[(di + 1)..].Split(',').Select(o => o.Trim()).ToList();
            if (opts.RemoveAll(o => o == "badfilter") == 0) return null;
            return opts.Count == 0 ? line[..di] : line[..di] + "$" + string.Join(',', opts);
        }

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

            // Prima passata: le regole annullate con $badfilter (le liste di uBlock correggono così EasyList).
            var all = new List<string>();
            var bad = new HashSet<string>(StringComparer.Ordinal);
            foreach (var raw in lines)
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] == '!' || line[0] == '[') continue;
                if (line.Contains("badfilter") && BadFilterTarget(line) is { } target) { bad.Add(target); continue; }
                all.Add(line);
            }

            foreach (var line in all)
            {
                if (bad.Contains(line)) continue;

                // --- Scriptlet ---
                int si = line.IndexOf("#@#+js(", StringComparison.Ordinal);
                if (si >= 0) { ParseScriptlet(line, si, true, rs); continue; }
                si = line.IndexOf("##+js(", StringComparison.Ordinal);
                if (si >= 0) { ParseScriptlet(line, si, false, rs); continue; }

                // --- Filtri cosmetici ---
                int ce = line.IndexOf("#@#", StringComparison.Ordinal);
                if (ce >= 0) { cosmeticExceptions.Add(line[(ce + 3)..]); continue; }
                if (line.Contains("#?#") || line.Contains("#$#") || line.Contains("#%#")) continue;
                int ci = line.IndexOf("##", StringComparison.Ordinal);
                if (ci >= 0)
                {
                    var domains = line[..ci];
                    var sel = line[(ci + 2)..];
                    // "##^..." sono filtri sull'HTML grezzo (non supportati)
                    if (sel.Length == 0 || sel[0] == '^' || sel.StartsWith("+js") || BadSelectorParts.Any(sel.Contains)) continue;
                    if (domains.Length == 0) { if (generic.Add(sel)) rs.Count++; continue; }
                    foreach (var d in domains.Split(','))
                    {
                        // "sito.*" (tutti i domini di primo livello) è ammesso: lo script lo cerca anche così
                        if (d.Length == 0 || d[0] == '~' || (d.Contains('*') && !(d.EndsWith(".*") && d.IndexOf('*') == d.Length - 1))) continue;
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
                    if (name.StartsWith("domain=", StringComparison.Ordinal) || name.StartsWith("from=", StringComparison.Ordinal))
                    {
                        var inc = new List<string>(); var exc = new List<string>();
                        foreach (var d in name[(name.IndexOf('=') + 1)..].Split('|'))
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
