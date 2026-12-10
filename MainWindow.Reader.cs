using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;

namespace LightWeb;

/// <summary>Modalità lettura e traduzione della pagina.</summary>
public partial class MainWindow
{
    // ================================================================== Modalità lettura

    /// <summary>
    /// Mostra l'articolo della pagina pulito (solo titolo, testo e immagini) sopra la pagina stessa;
    /// un secondo comando o Esc la chiude. La pagina sotto resta com'è: accessi e moduli non si perdono.
    /// </summary>
    async void ToggleReader()
    {
        if (_active?.View.CoreWebView2 is not { } core) return;
        var opts = JsonSerializer.Serialize(new
        {
            bg = Hex("WindowBg", "#1f2023"), panel = Hex("PanelBg", "#2a2b2f"), text = Hex("TextMain", "#e6e6e6"),
            dim = Hex("TextDim", "#9a9a9a"), accent = Hex("Accent", "#f08a24"), line = Hex("Line", "#3a3b40"),
        });
        try
        {
            var r = await core.ExecuteScriptAsync($"({ReaderScript})({opts})");
            if (r == "\"none\"") ShowToast("Non ho trovato un articolo da leggere in questa pagina", "");
        }
        catch (Exception ex) { App.Log(ex); }
    }

    static string Hex(string key, string fallback) =>
        Application.Current.TryFindResource(key) is SolidColorBrush b
            ? $"#{b.Color.R:x2}{b.Color.G:x2}{b.Color.B:x2}" : fallback;

    /// <summary>
    /// Estrae l'articolo: il blocco con più testo nei paragrafi (come fanno Firefox e Safari, in piccolo),
    /// senza menu, barre laterali, commenti e pubblicità. Restituisce 'on', 'off' o 'none'.
    /// </summary>
    const string ReaderScript = """
        (o) => {
          const old = document.getElementById('__lw_reader');
          if (old) { old.remove(); document.documentElement.style.overflow = old.dataset.ov || ''; return 'off'; }

          const bad = /comment|share|social|related|promo|sponsor|advert|banner|cookie|newsletter|sidebar|footer|nav|menu|breadcrumb|popup|modal|subscribe|widget|outbrain|taboola/i;
          const scores = new Map();
          const add = (el, n) => { if (el && el !== document.body) scores.set(el, (scores.get(el) || 0) + n); };
          for (const p of document.querySelectorAll('p, pre, blockquote')) {
            const t = p.innerText.trim();
            if (t.length < 40) continue;
            const s = 1 + (t.split(/[,،，]/).length) + Math.min(Math.floor(t.length / 100), 3);
            add(p.parentElement, s);
            add(p.parentElement && p.parentElement.parentElement, s / 2);
          }
          let best = null, top = 0;
          for (const [el, s] of scores) {
            const id = (el.className + ' ' + el.id);
            const links = [...el.querySelectorAll('a')].reduce((n, a) => n + a.innerText.length, 0);
            const dens = links / Math.max(1, el.innerText.length);
            const sc = s * (1 - dens) * (bad.test(id) ? 0.3 : 1) * (/article|content|post|entry|story|text|body/i.test(id) ? 1.25 : 1);
            if (sc > top) { top = sc; best = el; }
          }
          const art = document.querySelector('article');
          if (art && art.innerText.length > 600 && (!best || art.contains(best))) best = art.innerText.length < (best ? best.innerText.length * 3 : 1e9) ? art : best;
          if (!best || best.innerText.trim().length < 400) return 'none';

          const c = best.cloneNode(true);
          c.querySelectorAll('script,style,noscript,iframe:not([src*="youtube"]):not([src*="vimeo"]),form,button,input,select,textarea,nav,aside,footer,header,svg,canvas,[role=navigation],[role=complementary],[aria-hidden=true],.mw-editsection,sup.reference').forEach(e => e.remove());
          // Riquadri di servizio (schede riassuntive, avvisi, sommari, barre di navigazione) via in ogni caso
          const noise = /infobox|navbox|vertical-navbox|hatnote|shortdescription|ambox|metadata|noprint|sistersitebox|\btoc\b|mw-empty-elt/i;
          c.querySelectorAll('*').forEach(e => {
            const id = (typeof e.className === 'string' ? e.className : '') + ' ' + e.id;
            if (noise.test(id)) { e.remove(); return; }
            if (bad.test(id) && e.innerText.length < 300 && !e.querySelector('img')) { e.remove(); return; }
            for (const a of [...e.attributes]) if (!['href','src','srcset','alt','title','colspan','rowspan'].includes(a.name)) e.removeAttribute(a.name);
          });
          // Indirizzi assoluti e immagini caricate in ritardo (data-src)
          best.querySelectorAll('img').forEach((src, i) => {
            const dst = c.querySelectorAll('img')[i]; if (!dst) return;
            const lazy = src.getAttribute('data-src') || src.getAttribute('data-lazy-src') || src.getAttribute('data-original');
            dst.src = lazy ? new URL(lazy, location.href).href : src.currentSrc || src.src;
            dst.removeAttribute('srcset');
          });
          c.querySelectorAll('a[href]').forEach(a => { a.href = new URL(a.getAttribute('href'), location.href).href; a.target = '_top'; });

          const meta = n => (document.querySelector(`meta[property="${n}"],meta[name="${n}"]`) || {}).content || '';
          const h1 = best.querySelector('h1') || document.querySelector('h1');
          // Il titolo vero è l'h1; og:title e il titolo della scheda hanno spesso " - Nome del sito" in coda
          const h1t = h1 && h1.innerText.trim();
          const title = (h1t && h1t.length > 3 ? h1t : '') || (meta('og:title') || document.title).replace(/\s+[-|–—·]\s+[^-|–—·]+$/, '');
          c.querySelectorAll('h1').forEach(h => { if (h.innerText.trim() === title.trim()) h.remove(); });
          const words = (c.innerText.match(/\S+/g) || []).length;
          const site = meta('og:site_name') || location.hostname.replace(/^www\./, '');
          const author = meta('author');

          const host = document.createElement('div');
          host.id = '__lw_reader';
          host.dataset.ov = document.documentElement.style.overflow;
          host.style.cssText = 'position:fixed;inset:0;z-index:2147483647;';
          const sh = host.attachShadow({ mode: 'open' });
          let size = +(localStorage.getItem('__lw_reader_size') || 20);
          sh.innerHTML = `
            <style>
              :host { all: initial; }
              .wrap { position:absolute; inset:0; overflow:auto; background:${o.bg}; color:${o.text};
                      font: ${size}px/1.7 Georgia, 'Iowan Old Style', 'Palatino Linotype', serif; }
              .bar { position:sticky; top:0; display:flex; gap:6px; justify-content:flex-end; padding:10px 16px;
                     background:${o.bg}; border-bottom:1px solid ${o.line}; font:13px 'Segoe UI', sans-serif; z-index:1; }
              .bar button { background:${o.panel}; color:${o.text}; border:1px solid ${o.line}; border-radius:8px;
                            padding:6px 12px; cursor:pointer; font:inherit; }
              .bar button:hover { border-color:${o.accent}; }
              article { max-width: 42em; margin: 0 auto; padding: 32px 24px 120px; }
              .site { color:${o.accent}; font:600 13px 'Segoe UI', sans-serif; text-transform:uppercase; letter-spacing:.06em; }
              h1.t { font-size:1.9em; line-height:1.25; margin:.35em 0 .3em; }
              .info { color:${o.dim}; font:14px 'Segoe UI', sans-serif; margin-bottom:2em; }
              img, video, figure, iframe { max-width:100%; height:auto; border-radius:6px; }
              figure { margin:1.5em 0; } figcaption { color:${o.dim}; font-size:.75em; margin-top:.4em; }
              a { color:${o.accent}; }
              h2, h3, h4 { line-height:1.3; margin:1.6em 0 .5em; }
              pre, code { font-family: Consolas, monospace; font-size:.85em; background:${o.panel}; border-radius:6px; }
              pre { padding:12px; overflow:auto; }
              blockquote { border-left:3px solid ${o.accent}; margin:1em 0; padding:.2em 1em; color:${o.dim}; }
              table { border-collapse:collapse; font-size:.85em; display:block; max-width:100%; overflow:auto; } td, th { border:1px solid ${o.line}; padding:4px 8px; }
            </style>
            <div class="wrap">
              <div class="bar">
                <button data-a="-" title="Testo più piccolo">A−</button>
                <button data-a="+" title="Testo più grande">A+</button>
                <button data-a="x" title="Esci dalla modalità lettura (Esc)">✕ Chiudi lettura</button>
              </div>
              <article>
                <div class="site"></div><h1 class="t"></h1><div class="info"></div><div class="body"></div>
              </article>
            </div>`;
          sh.querySelector('.site').textContent = site;
          sh.querySelector('.t').textContent = title;
          sh.querySelector('.info').textContent = [author, Math.max(1, Math.round(words / 200)) + ' min di lettura'].filter(Boolean).join(' · ');
          sh.querySelector('.body').appendChild(c);
          const wrap = sh.querySelector('.wrap');
          const close = () => { host.remove(); document.documentElement.style.overflow = host.dataset.ov || ''; removeEventListener('keydown', onKey, true); };
          const onKey = e => { if (e.key === 'Escape' && document.getElementById('__lw_reader')) { e.stopPropagation(); close(); } };
          addEventListener('keydown', onKey, true);
          sh.querySelector('.bar').addEventListener('click', e => {
            const a = e.target.dataset && e.target.dataset.a;
            if (a === 'x') return close();
            if (a) { size = Math.min(30, Math.max(14, size + (a === '+' ? 2 : -2))); wrap.style.fontSize = size + 'px'; localStorage.setItem('__lw_reader_size', size); }
          });
          document.documentElement.style.overflow = 'hidden';
          document.documentElement.appendChild(host);
          wrap.tabIndex = -1; wrap.focus();
          return 'on';
        }
        """;

    // ================================================================== Traduzione

    static string TargetLanguage
    {
        get
        {
            var l = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            return l is "iv" or "" ? "it" : l;
        }
    }

    static bool IsTranslated(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Host.EndsWith(".translate.goog", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Traduce la pagina con Google Traduttore (la riapre tradotta nella stessa scheda, i link restano tradotti);
    /// sulla pagina tradotta torna all'originale.
    /// </summary>
    void ToggleTranslate()
    {
        if (_active?.View.CoreWebView2 is not { } core) return;
        var url = CurrentUrl(_active);
        if (IsTranslated(url))
        {
            if (OriginalOf(url) is { } orig) core.Navigate(orig);
            return;
        }
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) return;
        core.Navigate($"https://translate.google.com/translate?sl=auto&tl={TargetLanguage}&hl={TargetLanguage}&u={Uri.EscapeDataString(url)}");
    }

    /// <summary>it-wikipedia-org.translate.goog/wiki/Roma?_x_tr_sl=… → https://it.wikipedia.org/wiki/Roma</summary>
    static string? OriginalOf(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return null;
        var label = u.Host[..^".translate.goog".Length];
        var host = label.Replace("--", "\u0001").Replace('-', '.').Replace('\u0001', '-');
        var query = string.Join("&", u.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
                                            .Where(p => !p.StartsWith("_x_tr_", StringComparison.Ordinal)));
        return $"https://{host}{u.AbsolutePath}{(query.Length > 0 ? "?" + query : "")}{u.Fragment}";
    }
}
