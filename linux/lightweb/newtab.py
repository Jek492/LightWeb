"""
Pagina Nuova scheda: la stessa HTML della versione Windows (data/newtab.html, presa da Pages.cs),
servita dall'indirizzo lightweb://newtab/. La pagina parla con LightWeb come su Windows (chrome.webview):
qui un piccolo adattatore lo traduce nei messaggi di WebKit.
"""
import json

from . import paths, themes

URL = "lightweb://newtab/"

SHIM = """<script>
(()=>{const L=[];window.chrome={webview:{
 postMessage:m=>window.webkit.messageHandlers.lw.postMessage(JSON.stringify(m)),
 addEventListener:(t,f)=>{if(t==='message')L.push(f);}}};
 window.__lwState=s=>{for(const f of L)f({data:s});};})();
</script>"""


def is_newtab(url):
    return bool(url) and url.startswith("lightweb://newtab")


def nice_name(site_key):
    parts = [p for p in site_key.split(".") if p]
    if not parts:
        return site_key
    i = len(parts) - 2 if len(parts) >= 2 else 0
    if len(parts) >= 3 and len(parts[-1]) == 2 and len(parts[-2]) <= 3:
        i = len(parts) - 3
    n = parts[i]
    return n[:1].upper() + n[1:]


class NewTab:
    def __init__(self, app):
        self.app = app
        self._html = (paths.ASSETS / "newtab.html").read_text(encoding="utf-8")
        # Il font di Windows non c'è: quello del sistema
        self._html = self._html.replace('"Segoe UI Variable Text","Segoe UI",sans-serif', '"Segoe UI",Cantarell,"Noto Sans",Ubuntu,sans-serif')

    def html(self):
        """Pagina con i colori del tema già dentro (nasce senza cambi di colore)."""
        p, a = themes.colors(self.app.settings)
        root = (f":root{{--bg:{p.WindowBg};--panel:{p.PanelBg};--hover:{p.Hover};--line:{p.Line};--text:{p.TextMain};"
                f"--dim:{p.TextDim};--accent:{a};--onaccent:{themes.on_accent(a)}}}")
        h = self._html
        start = h.find(":root{")
        if start >= 0:
            end = h.find("}", start)
            h = h[:start] + root + h[end + 1:]
        return h.replace("<head>", "<head>" + SHIM, 1)

    @property
    def links(self):
        s = self.app.settings
        if s["QuickLinks"] is None:
            s["QuickLinks"] = self._seed()
            s.save()
        return s["QuickLinks"]

    def _seed(self):
        from urllib.parse import urlparse
        out, seen = [], set()
        for url, *_ in self.app.history.search("", 400):
            u = urlparse(url)
            if u.scheme not in ("http", "https") or not u.hostname:
                continue
            key = self.app.settings.site_key(u.hostname)
            if key in seen:
                continue
            seen.add(key)
            out.append({"Title": nice_name(key), "Url": f"{u.scheme}://{u.hostname}/"})
            if len(out) == 8:
                break
        for title, url in (("YouTube", "https://www.youtube.com/"), ("Wikipedia", "https://it.wikipedia.org/"),
                           ("Gmail", "https://mail.google.com/"), ("Maps", "https://maps.google.com/")):
            if len(out) >= 6:
                break
            key = self.app.settings.site_key(urlparse(url).hostname)
            if key not in seen:
                seen.add(key)
                out.append({"Title": title, "Url": url})
        return out

    def state_json(self):
        p, a = themes.colors(self.app.settings)
        return json.dumps({
            "engine": self.app.settings.search_name(),
            "links": [{"title": l.get("Title", ""), "url": l.get("Url", ""), "icon": self.app.icons.data_uri(l.get("Url", ""))}
                      for l in self.links],
            "colors": {"bg": p.WindowBg, "panel": p.PanelBg, "hover": p.Hover, "line": p.Line, "text": p.TextMain,
                       "dim": p.TextDim, "accent": a, "onaccent": themes.on_accent(a)},
        }, ensure_ascii=False)

    def handle(self, msg):
        """Messaggio dalla pagina. Restituisce il testo da cercare/aprire, se l'utente ha usato la ricerca."""
        from urllib.parse import urlparse
        try:
            m = json.loads(msg)
        except Exception:
            return None, False
        t = m.get("type")
        links = self.links
        idx = m.get("index", -1)
        if t == "ready":
            return None, True
        if t == "search":
            return (m.get("q") or "").strip(), False
        if t in ("add", "edit"):
            u = (m.get("url") or "").strip()
            pu = urlparse(u)
            if pu.scheme not in ("http", "https") or not pu.hostname:
                return None, False
            title = (m.get("title") or "").strip() or nice_name(self.app.settings.site_key(pu.hostname))
            if t == "add":
                links.append({"Title": title, "Url": u})
            elif 0 <= idx < len(links):
                links[idx] = {"Title": title, "Url": u}
        elif t == "remove" and 0 <= idx < len(links):
            links.pop(idx)
        elif t == "move":
            a, b = m.get("from", -1), m.get("to", -1)
            if not (0 <= a < len(links) and 0 <= b < len(links)):
                return None, False
            links.insert(b, links.pop(a))
        else:
            return None, False
        self.app.settings.save()
        self.app.quicklinks_changed.emit()
        return None, False
