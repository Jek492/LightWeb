"""
Blocco annunci per WebKitGTK.

Le stesse liste della versione Windows (EasyList, EasyPrivacy, EasyList Italia) vengono convertite nel formato
"content blocker" di WebKit e compilate da WebKit stesso: il controllo delle richieste avviene dentro il motore,
senza passare da Python, quindi non rallenta le pagine. I filtri cosmetici diventano regole "css-display-none".

Regole supportate: ||dominio^, indirizzi parziali con * e ^, ancore | e ||, eccezioni @@, $third-party /
$first-party, tipi di risorsa, $domain=, $important, eccezioni di pagina $document; ##selettore generici e per sito.
"""
import hashlib
import json
import re
import threading
import time
import urllib.request

from gi.repository import GLib, WebKit2

from . import paths
from .stores import Signal

LISTS = [
    ("easylist", "https://easylist.to/easylist/easylist.txt"),
    ("easyprivacy", "https://easylist.to/easylist/easyprivacy.txt"),
    ("easylistitaly", "https://easylist-downloads.adblockplus.org/easylistitaly.txt"),
]
MAX_AGE = 4 * 24 * 3600
FILTERS_DIR = paths.DATA / "filters"
STORE_DIR = paths.CACHE / "content-filters"
CONVERTER_VERSION = "1"

TYPES = {
    "script": ["script"], "image": ["image"], "stylesheet": ["style-sheet"], "css": ["style-sheet"],
    "xmlhttprequest": ["raw"], "xhr": ["raw"], "websocket": ["raw"], "subdocument": ["document"], "frame": ["document"],
    "media": ["media"], "font": ["font"], "object": ["raw"], "other": ["raw"], "ping": ["raw"], "beacon": ["raw"],
}
ALL_TYPES = ["document", "image", "style-sheet", "script", "font", "raw", "svg-document", "media"]
BAD_SELECTOR = ("{", "}", ":-abp-", ":has-text", ":xpath", ":matches-", ":upward", ":remove", ":style", ":contains",
                ":min-text-length", ":watch-attr", ":others", ":if(", ":matches-path", ":matches-css", ":has(")
_ascii = re.compile(r"^[\x20-\x7e]*$")


def _domain_ok(d):
    return d and _ascii.match(d) and "*" not in d and "/" not in d


def _regex(body, host_anchor, start_anchor, end_anchor):
    out = []
    if host_anchor:
        out.append(r"^[a-z-]+://([^/]*\.)?")
    elif start_anchor:
        out.append("^")
    for i, ch in enumerate(body):
        if ch == "*":
            out.append(".*")
        elif ch == "^":
            # separatore: dopo il nome del sito l'indirizzo ha sempre "/" o ":"
            out.append("[/:?=&]")
        elif ch in ".+?$()[]\\":
            out.append("\\" + ch)
        elif ch in "{}|":
            return None
        else:
            out.append(ch)
    if end_anchor:
        out.append("$")
    rx = "".join(out)
    return rx or ".*"


def convert(lines, cosmetic=True):
    """Da righe Adblock Plus a regole di WebKit. Restituisce (lista di regole, numero di regole lette)."""
    blocks, allows, important, page_allows = [], [], [], []
    generic, generic_except = [], set()
    site = {}
    count = 0
    for raw in lines:
        line = raw.strip()
        if not line or line[0] in "![":
            continue
        # --- cosmetici
        if "#@#" in line:
            generic_except.add(line.split("#@#", 1)[1])
            continue
        if "#?#" in line or "#$#" in line or "#%#" in line:
            continue
        if "##" in line:
            doms, sel = line.split("##", 1)
            if not sel or sel.startswith("+js") or any(b in sel for b in BAD_SELECTOR) or not _ascii.match(sel):
                continue
            if not doms:
                generic.append(sel)
                count += 1
                continue
            for d in doms.split(","):
                d = d.strip().lower()
                if d.startswith("~") or not _domain_ok(d):
                    continue
                site.setdefault(d, []).append(sel)
                count += 1
            continue

        # --- rete
        exception = line.startswith("@@")
        if exception:
            line = line[2:]
        opts = ""
        if "$" in line:
            pat, opts = line.rsplit("$", 1)
            if not re.match(r"^[a-z0-9~_,=|.\-]*$", opts.lower()):  # "$" dentro l'indirizzo
                pat, opts = line, ""
        else:
            pat = line
        if len(pat) > 2 and pat[0] == "/" and pat[-1] == "/":
            continue  # espressioni regolari: non supportate
        trigger = {}
        types_in, types_out = [], []
        doc_ex = imp = False
        if_dom, unless_dom = [], []
        ok = True
        for o in filter(None, opts.lower().split(",")):
            neg = o.startswith("~")
            name = o[1:] if neg else o
            if name.startswith("domain="):
                for d in name[7:].split("|"):
                    if d.startswith("~"):
                        if _domain_ok(d[1:]):
                            unless_dom.append("*" + d[1:])
                    elif _domain_ok(d):
                        if_dom.append("*" + d)
            elif name in ("third-party", "3p"):
                trigger["load-type"] = ["first-party" if neg else "third-party"]
            elif name in ("first-party", "1p"):
                trigger["load-type"] = ["third-party" if neg else "first-party"]
            elif name == "important":
                imp = True
            elif name == "match-case":
                pass
            elif name in ("document", "doc") and exception:
                doc_ex = True
            elif name in ("elemhide", "ehide", "generichide", "ghide") and exception:
                ok = False  # solo cosmetici: non rappresentabile da sola in WebKit
            elif name in TYPES:
                (types_out if neg else types_in).extend(TYPES[name])
            else:
                ok = False  # popup, csp, redirect, removeparam…
        if not ok or (if_dom and unless_dom):
            continue

        host_anchor = pat.startswith("||")
        start_anchor = not host_anchor and pat.startswith("|")
        body = pat[2:] if host_anchor else pat[1:] if start_anchor else pat
        end_anchor = body.endswith("|")
        if end_anchor:
            body = body[:-1]
        if not host_anchor and not start_anchor:
            body = body.lstrip("*")
        if not end_anchor:
            body = body.rstrip("*")
        body = body.lower()
        if not _ascii.match(body):
            continue

        if doc_ex:
            host = re.split(r"[\^/*|:?]", body, 1)[0]
            if host_anchor and _domain_ok(host) and "." in host:
                page_allows.append({"trigger": {"url-filter": ".*", "if-domain": ["*" + host]},
                                    "action": {"type": "ignore-previous-rules"}})
                count += 1
            continue
        if len(body) < 3 and not host_anchor and not if_dom:
            continue  # troppo generica

        rx = _regex(body, host_anchor, start_anchor, end_anchor)
        if rx is None:
            continue
        # dopo il nome del sito "^" vuol dire "/" o ":" (o fine): forma più precisa per il caso più comune
        if host_anchor and body.endswith("^") and not re.search(r"[\^/*|:?]", body[:-1]):
            rx = r"^[a-z-]+://([^/]*\.)?" + re.escape(body[:-1]).replace("\\-", "-") + "[/:]"
        trigger["url-filter"] = rx
        if types_in or types_out:
            ts = [t for t in (types_in or ALL_TYPES) if t not in types_out]
            ts = sorted(set(ts))
            if not ts:
                continue
            if ts != sorted(ALL_TYPES):
                trigger["resource-type"] = ts
        if if_dom:
            trigger["if-domain"] = sorted(set(if_dom))
        if unless_dom:
            trigger["unless-domain"] = sorted(set(unless_dom))
        rule = {"trigger": trigger, "action": {"type": "ignore-previous-rules" if exception else "block"}}
        (allows if exception else important if imp else blocks).append(rule)
        count += 1

    cos = []
    if cosmetic:
        sels = [s for s in dict.fromkeys(generic) if s not in generic_except]
        for i in range(0, len(sels), 200):
            cos.append({"trigger": {"url-filter": ".*"},
                        "action": {"type": "css-display-none", "selector": ", ".join(sels[i:i + 200])}})
        for d, ss in site.items():
            ss = [s for s in dict.fromkeys(ss) if s not in generic_except]
            if ss:
                cos.append({"trigger": {"url-filter": ".*", "if-domain": ["*" + d]},
                            "action": {"type": "css-display-none", "selector": ", ".join(ss)}})
    # Ordine: blocchi e cosmetici, poi le eccezioni (annullano i precedenti), poi $important e le pagine escluse.
    return blocks + cos + allows + important + page_allows, count


class AdBlock:
    """Scarica le liste, le converte e le fa compilare a WebKit. I filtri pronti finiscono in self.filters."""

    def __init__(self, settings):
        self.settings = settings
        self.filters = []          # WebKit2.UserContentFilter
        self.rule_count = 0
        self.ready = Signal()
        self.status = "In preparazione…"
        FILTERS_DIR.mkdir(parents=True, exist_ok=True)
        STORE_DIR.mkdir(parents=True, exist_ok=True)
        self.store = WebKit2.UserContentFilterStore.new(str(STORE_DIR))

    def load(self, force_update=False):
        threading.Thread(target=self._prepare, args=(force_update,), daemon=True).start()

    def _prepare(self, force):
        """In background: aggiorna le liste se vecchie e prepara il JSON solo se qualcosa è cambiato."""
        jobs = []
        cosmetic = bool(self.settings["CosmeticFiltering"])
        for name, url in LISTS:
            path = FILTERS_DIR / f"{name}.txt"
            stale = not path.exists() or time.time() - path.stat().st_mtime > MAX_AGE
            if force or stale:
                try:
                    req = urllib.request.Request(url, headers={"User-Agent": "LightWeb/1.0"})
                    with urllib.request.urlopen(req, timeout=30) as r:
                        data = r.read()
                    if len(data) > 1000:
                        tmp = path.with_suffix(".tmp")
                        tmp.write_bytes(data)
                        tmp.replace(path)
                except Exception as e:
                    paths.log(f"Lista {name} non scaricata: {e}")
            if not path.exists():
                continue
            text = path.read_text(encoding="utf-8", errors="replace")
            ident = f"{name}-" + hashlib.sha1((CONVERTER_VERSION + str(cosmetic) + text).encode()).hexdigest()[:16]
            jobs.append((name, ident, text))
        GLib.idle_add(self._compile_all, jobs, cosmetic)

    def _compile_all(self, jobs, cosmetic):
        self._pending = list(jobs)
        self._new = []
        self._count = 0
        self._cosmetic = cosmetic
        self._next()
        return False

    def _next(self):
        if not self._pending:
            self.filters = self._new
            self.rule_count = self._count
            self.status = f"{self._count:,} regole attive".replace(",", ".")
            self.ready.emit()
            self._cleanup()
            return
        name, ident, text = self._pending[0]
        # Già compilata (stessa lista, stesse opzioni): si carica senza ricompilare
        self.store.load(ident, None, self._on_loaded, (name, ident, text))

    def _on_loaded(self, store, res, job):
        name, ident, text = job
        try:
            f = store.load_finish(res)
            self._done(f, ident, None)
            return
        except Exception:
            pass
        self.status = f"Compilazione di {name}…"

        def work():
            rules, n = convert(text.splitlines(), self._cosmetic)
            GLib.idle_add(self._save, name, ident, rules, n, True)
        threading.Thread(target=work, daemon=True).start()

    def _save(self, name, ident, rules, n, with_cosmetic):
        data = GLib.Bytes.new(json.dumps(rules, separators=(",", ":")).encode())
        self.store.save(ident, data, None, self._on_saved, (name, ident, rules, n, with_cosmetic))
        return False

    def _on_saved(self, store, res, job):
        name, ident, rules, n, with_cosmetic = job
        try:
            self._done(store.save_finish(res), ident, n)
        except Exception as e:
            if with_cosmetic:
                # Un selettore che WebKit non accetta blocca tutta la lista: si riprova senza i cosmetici.
                paths.log(f"Lista {name}: compilazione fallita ({e}), riprovo senza filtri cosmetici")
                plain = [r for r in rules if r["action"]["type"] != "css-display-none"]
                self._save(name, ident, plain, n, False)
            else:
                paths.log(f"Lista {name}: compilazione fallita ({e})")
                self._pending.pop(0)
                self._next()

    def _done(self, flt, ident, n):
        self._pending.pop(0)
        self._new.append(flt)
        if n is None:
            try:
                n = int((STORE_DIR / f"{ident}.count").read_text())
            except Exception:
                n = 0
        else:
            try:
                (STORE_DIR / f"{ident}.count").write_text(str(n))
            except Exception:
                pass
        self._count += n
        self._next()

    def _cleanup(self):
        """Toglie le versioni vecchie delle liste compilate."""
        keep = {f"{j}" for j in getattr(self, "_kept", [])}

        def done(store, res, _):
            try:
                ids = store.fetch_identifiers_finish(res)
            except Exception:
                return
            current = {i for i in ids if any(i == x for x in self._ids())}
            for i in ids:
                if i not in current and i not in keep:
                    store.remove(i, None, None, None)
        self.store.fetch_identifiers(None, done, None)

    def _ids(self):
        # identificatori in uso: ricalcolati dai file delle liste
        out = []
        cosmetic = bool(self.settings["CosmeticFiltering"])
        for name, _ in LISTS:
            p = FILTERS_DIR / f"{name}.txt"
            if p.exists():
                text = p.read_text(encoding="utf-8", errors="replace")
                out.append(f"{name}-" + hashlib.sha1((CONVERTER_VERSION + str(cosmetic) + text).encode()).hexdigest()[:16])
        return out
