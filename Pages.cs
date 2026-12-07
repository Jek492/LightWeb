using System.IO;
using System.Text.Json;
using LightWeb.Data;
using Microsoft.Web.WebView2.Core;

namespace LightWeb;

/// <summary>
/// Modalità notturna: chiede ai siti la versione scura (prefers-color-scheme) e,
/// se la pagina resta chiara, la scurisce invertendo i colori (foto e video restano normali).
/// </summary>
public static class NightMode
{
    const string Id = "__lw_night";

    public const string Script = """
        (()=>{if(window!==window.top||location.hostname==='lightweb.newtab')return;
        const ID='__lw_night';
        const CSS='html{filter:invert(.9) hue-rotate(180deg)!important;background:#fff!important}'+
          'img,video,picture,canvas,embed,object,iframe,svg image,[style*="background-image"]{filter:invert(1) hue-rotate(180deg)!important}';
        const lum=el=>{for(;el;el=el.parentElement){const m=getComputedStyle(el).backgroundColor.match(/[\d.]+/g);
          if(m&&m.length>=3&&!(m.length>3&&+m[3]<.1))return .299*m[0]+.587*m[1]+.114*m[2];}return null;};
        const check=()=>{if(!document.documentElement||document.getElementById(ID))return;
          const cs=getComputedStyle(document.documentElement).colorScheme||'';
          let l=lum(document.elementFromPoint(innerWidth/2,Math.min(innerHeight/2,320)));
          if(l===null)l=lum(document.body);
          if(l===null)l=cs.includes('dark')?0:255;
          if(l>140){const s=document.createElement('style');s.id=ID;s.textContent=CSS;document.documentElement.appendChild(s);}};
        if(document.readyState==='loading')document.addEventListener('DOMContentLoaded',check);else check();
        addEventListener('load',()=>setTimeout(check,400));
        })();
        """;

    public const string RemoveScript = "document.getElementById('" + Id + "')?.remove();";

    public static void ApplyToProfile(CoreWebView2 core, bool on)
    {
        try { core.Profile.PreferredColorScheme = on ? CoreWebView2PreferredColorScheme.Dark : CoreWebView2PreferredColorScheme.Auto; }
        catch { }
    }
}

/// <summary>Pagina "Nuova scheda" con la ricerca e le scorciatoie rapide ai siti preferiti.</summary>
public static class NewTabPage
{
    public const string Host = "lightweb.newtab";
    // La mappatura su cartella non serve index.html da sola: il file va indicato.
    public const string Url = "https://lightweb.newtab/index.html";
    const string Origin = "https://lightweb.newtab/";
    static string Folder => Path.Combine(AppSettings.Dir, "newtab");

    /// <summary>Le scorciatoie sono cambiate: le pagine Nuova scheda aperte si aggiornano.</summary>
    public static event Action? Changed;

    static NewTabPage() => SiteIcons.Updated += () => Changed?.Invoke();

    /// <summary>Scorciatoie cambiate da fuori (sincronizzazione con un altro PC).</summary>
    public static void NotifyChanged() => Changed?.Invoke();

    public static bool Is(string? url) => url != null && url.StartsWith(Origin, StringComparison.OrdinalIgnoreCase);

    public static void EnsureFiles()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            // I colori del tema vanno nel file: la pagina nasce già dei colori giusti, senza cambi di colore.
            var root = $":root{{--bg:{Themes.Css("WindowBg")};--panel:{Themes.Css("PanelBg")};--hover:{Themes.Css("Hover")};" +
                       $"--line:{Themes.Css("Line")};--text:{Themes.Css("TextMain")};--dim:{Themes.Css("TextDim")};" +
                       $"--accent:{Themes.Css("Accent")};--onaccent:{Themes.Css("OnAccent")}}}";
            File.WriteAllText(Path.Combine(Folder, "index.html"), Html.Replace(DefaultRoot, root));
        }
        catch (Exception ex) { App.Log(ex); }
    }

    /// <summary>La pagina è servita dalla cartella locale; nessun altro sito può leggerla.</summary>
    public static void Attach(CoreWebView2 core)
    {
        try { core.SetVirtualHostNameToFolderMapping(Host, Folder, CoreWebView2HostResourceAccessKind.Deny); }
        catch (Exception ex) { App.Log(ex); }
    }

    static List<QuickLink> Links
    {
        get
        {
            var s = App.Settings;
            if (s.QuickLinks == null)
            {
                s.QuickLinks = SeedLinks();
                s.Save();
            }
            return s.QuickLinks;
        }
    }

    /// <summary>Prima volta: i siti più visitati, completati con qualche sito comune.</summary>
    static List<QuickLink> SeedLinks()
    {
        var list = new List<QuickLink>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in App.History.Search("", 400))
        {
            if (!Uri.TryCreate(e.Url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) continue;
            var key = AppSettings.SiteKey(u.Host);
            if (!seen.Add(key)) continue;
            list.Add(new QuickLink { Title = NiceName(key), Url = $"{u.Scheme}://{u.Host}/" });
            if (list.Count == 8) break;
        }
        foreach (var (title, url) in new[]
                 {
                     ("YouTube", "https://www.youtube.com/"), ("Wikipedia", "https://it.wikipedia.org/"),
                     ("Gmail", "https://mail.google.com/"), ("Maps", "https://maps.google.com/"),
                 })
        {
            if (list.Count >= 6) break;
            if (Uri.TryCreate(url, UriKind.Absolute, out var u) && seen.Add(AppSettings.SiteKey(u.Host)))
                list.Add(new QuickLink { Title = title, Url = url });
        }
        return list;
    }

    /// <summary>Nome leggibile dal dominio principale: it.wikipedia.org -> Wikipedia, bbc.co.uk -> Bbc.</summary>
    static string NiceName(string siteKey)
    {
        var parts = siteKey.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return siteKey;
        int i = parts.Length >= 2 ? parts.Length - 2 : 0;
        if (parts.Length >= 3 && parts[^1].Length == 2 && parts[^2].Length <= 3) i = parts.Length - 3; // co.uk, com.au
        var name = parts[i];
        return char.ToUpperInvariant(name[0]) + name[1..];
    }

    static string? IconFor(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return null;
        // Prima l'icona grande (nitida); intanto, se manca, la si cerca in background.
        if (SiteIcons.DataUri(u.Host) is { } hd) return hd;
        SiteIcons.Ensure(url);
        try
        {
            var path = Path.Combine(AppSettings.Dir, "favicons", AppSettings.SiteKey(u.Host.ToLowerInvariant()) + ".png");
            return File.Exists(path) ? "data:image/png;base64," + Convert.ToBase64String(File.ReadAllBytes(path)) : null;
        }
        catch { return null; }
    }

    /// <summary>Dati per la pagina: scorciatoie, motore di ricerca e colori del tema.</summary>
    public static string StateJson() => JsonSerializer.Serialize(new
    {
        engine = SearchEngines.Name(App.Settings),
        links = Links.Select(l => new { title = l.Title, url = l.Url, icon = IconFor(l.Url) }),
        colors = new Dictionary<string, string>
        {
            ["bg"] = Themes.Css("WindowBg"), ["panel"] = Themes.Css("PanelBg"), ["hover"] = Themes.Css("Hover"),
            ["line"] = Themes.Css("Line"), ["text"] = Themes.Css("TextMain"), ["dim"] = Themes.Css("TextDim"),
            ["accent"] = Themes.Css("Accent"), ["onaccent"] = Themes.Css("OnAccent"),
        },
    });

    /// <summary>
    /// Messaggio dalla pagina. Ritorna il testo da cercare/aprire se l'utente ha usato la casella di ricerca.
    /// </summary>
    public static string? Handle(string json, Action<string> reply)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var m = doc.RootElement;
            var type = m.GetProperty("type").GetString();
            int Index() => m.TryGetProperty("index", out var i) ? i.GetInt32() : -1;
            string Str(string name) => m.TryGetProperty(name, out var v) ? (v.GetString() ?? "").Trim() : "";
            var links = Links;
            switch (type)
            {
                case "ready":
                    reply(StateJson());
                    return null;
                case "search":
                    return Str("q");
                case "add":
                    if (Uri.TryCreate(Str("url"), UriKind.Absolute, out var nu))
                        links.Add(new QuickLink { Title = Str("title") is { Length: > 0 } t ? t : NiceName(AppSettings.SiteKey(nu.Host)), Url = nu.ToString() });
                    break;
                case "edit" when Index() is var ei && ei >= 0 && ei < links.Count:
                    if (Uri.TryCreate(Str("url"), UriKind.Absolute, out var eu))
                    {
                        links[ei].Url = eu.ToString();
                        links[ei].Title = Str("title") is { Length: > 0 } et ? et : NiceName(AppSettings.SiteKey(eu.Host));
                    }
                    break;
                case "remove" when Index() is var ri && ri >= 0 && ri < links.Count:
                    links.RemoveAt(ri);
                    break;
                case "move":
                    int from = m.GetProperty("from").GetInt32(), to = m.GetProperty("to").GetInt32();
                    if (from < 0 || from >= links.Count || to < 0 || to >= links.Count) return null;
                    var item = links[from];
                    links.RemoveAt(from);
                    links.Insert(to, item);
                    break;
                default:
                    return null;
            }
            App.Settings.Save();
            Changed?.Invoke();
        }
        catch (Exception ex) { App.Log(ex); }
        return null;
    }

    const string DefaultRoot = ":root{--bg:#1F2023;--panel:#2A2B30;--hover:#3A3B41;--line:#3A3B41;--text:#E8EAED;--dim:#9AA0A6;--accent:#F28C38;--onaccent:#1B1C1F}";

    const string Html = """
        <!DOCTYPE html>
        <html lang="it"><head><meta charset="utf-8"><title>Nuova scheda</title>
        <style>
        :root{--bg:#1F2023;--panel:#2A2B30;--hover:#3A3B41;--line:#3A3B41;--text:#E8EAED;--dim:#9AA0A6;--accent:#F28C38;--onaccent:#1B1C1F}
        *{box-sizing:border-box}
        html,body{margin:0;min-height:100%;background:var(--bg);color:var(--text);font-family:"Segoe UI Variable Text","Segoe UI",sans-serif}
        main{max-width:780px;margin:0 auto;padding:15vh 24px 40px;display:flex;flex-direction:column;align-items:center}
        h1{font-weight:600;font-size:36px;margin:0 0 28px;letter-spacing:-.5px}
        h1 span{color:var(--accent)}
        form.search{width:100%;max-width:600px;position:relative}
        form.search input{width:100%;height:50px;border-radius:25px;border:1.5px solid transparent;background:var(--panel);color:var(--text);font-size:16px;padding:0 22px 0 50px;outline:none;font-family:inherit}
        form.search input:focus{border-color:var(--accent)}
        form.search svg{position:absolute;left:18px;top:15px;width:20px;height:20px;fill:var(--dim)}
        .grid{display:grid;grid-template-columns:repeat(auto-fill,112px);justify-content:center;gap:8px;width:100%;margin-top:44px}
        .tile{position:relative;height:112px;border-radius:14px;display:flex;flex-direction:column;align-items:center;justify-content:center;gap:10px;text-decoration:none;color:var(--text);cursor:pointer;user-select:none}
        .tile:hover{background:var(--panel)}
        .ico{width:50px;height:50px;border-radius:50%;background:var(--panel);display:flex;align-items:center;justify-content:center;font-weight:600;font-size:20px;color:var(--accent)}
        .tile:hover .ico{background:var(--hover)}
        .ico img{width:28px;height:28px;object-fit:contain;border-radius:6px}
        .ico img.lo{width:20px;height:20px;border-radius:0}
        .name{font-size:12.5px;max-width:98px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
        .tools{position:absolute;top:4px;right:4px;display:none;gap:2px}
        .tile:hover .tools{display:flex}
        .tools button{width:24px;height:24px;border-radius:12px;border:0;background:transparent;color:var(--dim);cursor:pointer;font-size:12px}
        .tools button:hover{background:var(--hover);color:var(--text)}
        .tile.add .ico{color:var(--dim);font-size:26px;font-weight:300}
        .tile.drag{opacity:.35}
        dialog{border:0;border-radius:14px;background:var(--panel);color:var(--text);padding:22px;width:360px;box-shadow:0 10px 40px rgba(0,0,0,.45)}
        dialog::backdrop{background:rgba(0,0,0,.35)}
        dialog h2{margin:0 0 12px;font-size:17px;font-weight:600}
        dialog label{display:block;font-size:12px;color:var(--dim);margin:12px 0 5px}
        dialog input{width:100%;height:36px;border-radius:8px;border:1px solid var(--line);background:var(--bg);color:var(--text);padding:0 10px;font-size:14px;outline:none;font-family:inherit}
        dialog input:focus{border-color:var(--accent)}
        .row{display:flex;justify-content:flex-end;gap:8px;margin-top:20px}
        .row button{height:34px;padding:0 16px;border-radius:8px;border:0;font-weight:600;cursor:pointer;background:var(--hover);color:var(--text);font-family:inherit}
        .row button.primary{background:var(--accent);color:var(--onaccent)}
        </style></head><body>
        <main>
          <h1>Light<span>Web</span></h1>
          <form class="search" id="f">
            <svg viewBox="0 0 24 24"><path d="M15.5 14h-.8l-.3-.3A6.5 6.5 0 1 0 9.5 16a6.5 6.5 0 0 0 4.2-1.6l.3.3v.8l5 5 1.5-1.5-5-5zm-6 0A4.5 4.5 0 1 1 14 9.5 4.5 4.5 0 0 1 9.5 14z"/></svg>
            <input id="q" autocomplete="off" placeholder="Cerca o inserisci un indirizzo">
          </form>
          <div class="grid" id="g"></div>
        </main>
        <dialog id="d"><form method="dialog">
          <h2 id="dt">Aggiungi scorciatoia</h2>
          <label for="dn">Nome</label><input id="dn" maxlength="60" placeholder="Facoltativo">
          <label for="du">Indirizzo</label><input id="du" required placeholder="es. youtube.com">
          <div class="row"><button value="cancel" formnovalidate>Annulla</button><button class="primary" value="ok">Salva</button></div>
        </form></dialog>
        <script>
        const post=m=>chrome.webview.postMessage(m);
        const $=id=>document.getElementById(id);
        let links=[],editing=-1,dragFrom=-1;
        chrome.webview.addEventListener('message',e=>{
          const s=e.data;
          for(const[k,v]of Object.entries(s.colors||{}))document.documentElement.style.setProperty('--'+k,v);
          $('q').placeholder='Cerca con '+s.engine+' o inserisci un indirizzo';
          links=s.links||[];render();
        });
        const host=u=>{try{return new URL(u).hostname.replace(/^www\./,'')}catch{return u}};
        function render(){
          const g=$('g');g.textContent='';
          links.forEach((l,i)=>{
            const a=document.createElement('a');a.className='tile';a.href=l.url;a.title=(l.title||'')+'\n'+l.url;a.draggable=true;
            const ico=document.createElement('div');ico.className='ico';
            if(l.icon){const im=document.createElement('img');im.onload=()=>{if(!l.icon.startsWith('data:image/svg')&&im.naturalWidth&&im.naturalWidth<32)im.className='lo';};im.src=l.icon;im.alt='';im.decoding='async';ico.append(im);}
            else ico.textContent=((l.title||host(l.url)||'?')[0]||'?').toUpperCase();
            const n=document.createElement('div');n.className='name';n.textContent=l.title||host(l.url);
            const t=document.createElement('div');t.className='tools';
            const be=document.createElement('button');be.title='Modifica';be.textContent='✎';
            be.onclick=ev=>{ev.preventDefault();ev.stopPropagation();openDialog(i);};
            const br=document.createElement('button');br.title='Rimuovi';br.textContent='✕';
            br.onclick=ev=>{ev.preventDefault();ev.stopPropagation();post({type:'remove',index:i});};
            t.append(be,br);a.append(ico,n,t);
            a.addEventListener('dragstart',()=>{dragFrom=i;a.classList.add('drag');});
            a.addEventListener('dragend',()=>a.classList.remove('drag'));
            a.addEventListener('dragover',ev=>ev.preventDefault());
            a.addEventListener('drop',ev=>{ev.preventDefault();if(dragFrom>=0&&dragFrom!==i)post({type:'move',from:dragFrom,to:i});dragFrom=-1;});
            g.append(a);
          });
          if(links.length<24){
            const a=document.createElement('div');a.className='tile add';a.title='Aggiungi scorciatoia';
            a.innerHTML='<div class="ico">+</div><div class="name">Aggiungi</div>';a.onclick=()=>openDialog(-1);g.append(a);
          }
        }
        function openDialog(i){
          editing=i;const l=links[i]||{title:'',url:''};
          $('dt').textContent=i<0?'Aggiungi scorciatoia':'Modifica scorciatoia';
          $('dn').value=l.title;$('du').value=l.url;$('d').showModal();$(i<0?'du':'dn').focus();
        }
        $('d').addEventListener('close',()=>{
          if($('d').returnValue!=='ok')return;
          let u=$('du').value.trim();if(!u)return;
          if(!/^[a-z]+:\/\//i.test(u))u='https://'+u;
          post({type:editing<0?'add':'edit',index:editing,title:$('dn').value.trim(),url:u});
        });
        $('f').addEventListener('submit',e=>{e.preventDefault();const q=$('q').value.trim();if(q)post({type:'search',q});});
        post({type:'ready'});
        </script></body></html>
        """;
}
