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

UBO_BASE = "https://ublockorigin.github.io/uAssets/filters/"
# Le liste predefinite di uBlock Origin / Brave: EasyList e le liste "uBlock filters"
LISTS = [
    ("easylist", "https://easylist.to/easylist/easylist.txt"),
    ("easyprivacy", "https://easylist.to/easylist/easyprivacy.txt"),
    ("easylistitaly", "https://easylist-downloads.adblockplus.org/easylistitaly.txt"),
    ("ubo-filters", UBO_BASE + "filters.txt"),
    ("ubo-badware", UBO_BASE + "badware.txt"),
    ("ubo-privacy", UBO_BASE + "privacy.txt"),
    ("ubo-quick-fixes", UBO_BASE + "quick-fixes.txt"),
    ("ubo-unbreak", UBO_BASE + "unbreak.txt"),
]
MAX_AGE = 4 * 24 * 3600
FILTERS_DIR = paths.DATA / "filters"
STORE_DIR = paths.CACHE / "content-filters"
CONVERTER_VERSION = "2"
# Direttive !#if delle liste di uBlock: WebKitGTK non è né Chromium né Firefox
ENV_TRUE = set()

TYPES = {
    "script": ["script"], "image": ["image"], "stylesheet": ["style-sheet"], "css": ["style-sheet"],
    "xmlhttprequest": ["raw"], "xhr": ["raw"], "websocket": ["raw"], "subdocument": ["document"], "frame": ["document"],
    "media": ["media"], "font": ["font"], "object": ["raw"], "other": ["raw"], "ping": ["raw"], "beacon": ["raw"],
}
ALL_TYPES = ["document", "image", "style-sheet", "script", "font", "raw", "svg-document", "media"]
BAD_SELECTOR = ("{", "}", ":-abp-", ":has-text", ":xpath", ":matches-", ":upward", ":remove", ":style", ":contains",
                ":min-text-length", ":watch-attr", ":others", ":if(", ":if-not(", ":matches-path", ":matches-css", ":has(",
                ":spath")
_ascii = re.compile(r"^[\x20-\x7e]*$")
_opts_ok = re.compile(r"^[a-z0-9~_,=|.\-]*$")


# ---------------------------------------------------------------------- direttive delle liste

def eval_condition(expr):
    expr = expr.replace("(", "").replace(")", "")
    for part in expr.split("||"):
        ok = True
        for t in part.split("&&"):
            t = t.strip()
            neg = t.startswith("!")
            if neg:
                t = t[1:].strip()
            if (t in ENV_TRUE) == neg:
                ok = False
                break
        if ok:
            return True
    return False


def safe_include(name):
    return bool(name) and "/" not in name and "\\" not in name and ".." not in name


def includes_of(text):
    return [ln[10:].strip() for ln in text.splitlines()
            if ln.startswith("!#include ") and safe_include(ln[10:].strip())]


def read_list(text, include_text, depth=0):
    """Righe di una lista con le direttive applicate: blocchi !#if/!#else/!#endif e file !#include."""
    stack = []
    for raw in text.splitlines():
        if raw.startswith("!#"):
            ln = raw.strip()
            if ln.startswith("!#if "):
                stack.append(eval_condition(ln[5:]))
                continue
            if ln == "!#else":
                if stack:
                    stack.append(not stack.pop())
                continue
            if ln == "!#endif":
                if stack:
                    stack.pop()
                continue
            if ln.startswith("!#include "):
                name = ln[10:].strip()
                if all(stack) and depth < 3 and safe_include(name):
                    inc = include_text(name)
                    if inc:
                        yield from read_list(inc, include_text, depth + 1)
                continue
        if all(stack):
            yield raw


def badfilter_target(line):
    """La regola che una riga "...$badfilter" annulla."""
    if "$" not in line:
        return None
    pat, opts = line.rsplit("$", 1)
    o = [x.strip() for x in opts.split(",")]
    if "badfilter" not in o:
        return None
    o = [x for x in o if x != "badfilter"]
    return pat + ("$" + ",".join(o) if o else "")


# ---------------------------------------------------------------------- scriptlet (+js)

def split_scriptlet_args(body):
    args, cur, i = [], [], 0
    while i < len(body):
        c = body[i]
        if c == "\\" and i + 1 < len(body) and body[i + 1] == ",":
            cur.append(",")
            i += 2
            continue
        if c == ",":
            args.append("".join(cur))
            cur = []
        else:
            cur.append(c)
        i += 1
    args.append("".join(cur))
    out = []
    for a in args:
        a = a.strip()
        if len(a) >= 2 and a[0] in "'\"`" and a[-1] == a[0]:
            a = a[1:-1]
        out.append(a)
    if out and out[0].endswith(".js"):
        out[0] = out[0][:-3]
    while len(out) > 1 and out[-1] == "":
        out.pop()
    return out


def _scriptlet_domain_ok(d):
    if not d or "/" in d or not _ascii.match(d):
        return False
    return "*" not in d or (d.endswith(".*") and d.index("*") == len(d) - 1)


def parse_scriptlet(line, scriptlets, exceptions):
    """sito##+js(...) / sito#@#+js(...): aggiunge alle mappe sito -> chiamate. True se era uno scriptlet."""
    i = line.find("#@#+js(")
    exc = i >= 0
    if not exc:
        i = line.find("##+js(")
        if i < 0:
            return False
    body = line[i + (7 if exc else 6):]
    domains = line[:i]
    if not body.endswith(")") or not domains:
        return True
    args = split_scriptlet_args(body[:-1])
    if args[0].startswith("trusted-") or any("\n" in a or "\t" in a for a in args):
        return True
    call = "\t".join(args)
    for d in domains.split(","):
        d = d.strip().lower()
        neg = d.startswith("~")
        if neg:
            d = d[1:]
        if _scriptlet_domain_ok(d):
            (exceptions if exc or neg else scriptlets).setdefault(d, []).append(call)
    return True


def _b36(n):
    s = ""
    while True:
        n, r = divmod(n, 36)
        s = "0123456789abcdefghijklmnopqrstuvwxyz"[r] + s
        if not n:
            return s


def pack_scriptlets(scriptlets, exceptions):
    """Dati compatti per scriptlets.js (stesso formato di Windows): T = chiamate distinte, S/E = sito -> posizioni."""
    table, offsets = ["\n"], {}
    size = [1]

    def pack(d):
        out = ["\n"]
        for host, calls in d.items():
            offs = []
            for c in dict.fromkeys(calls):
                if c not in offsets:
                    offsets[c] = size[0]
                    table.append(c + "\n")
                    size[0] += len(c.encode("utf-16-le")) // 2 + 1   # posizioni come in JavaScript (UTF-16)
                offs.append(_b36(offsets[c]))
            out.append(host + "\t" + ",".join(offs) + "\n")
        return "".join(out)
    s, e = pack(scriptlets), pack(exceptions)
    return "const T=%s,S=%s,E=%s;" % (json.dumps("".join(table)), json.dumps(s), json.dumps(e))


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


def convert(lines, cosmetic=True, shared_exceptions=(), shared_cos_except=frozenset(), bad=frozenset()):
    """Da righe Adblock Plus a regole di WebKit. Restituisce (lista di regole, numero di regole lette).

    In WebKit le eccezioni valgono solo dentro la stessa lista: shared_exceptions sono le righe "@@" delle
    altre liste (es. uBlock unbreak che corregge EasyList), shared_cos_except i "#@#" di tutte, bad le
    regole annullate con $badfilter.
    """
    blocks, allows, important, page_allows = [], [], [], []
    generic, generic_except = [], set(shared_cos_except)
    site = {}
    count = 0
    own = [ln.strip() for ln in lines]
    n_own = len(own)
    for idx, line in enumerate(own + list(shared_exceptions)):
        mine = idx < n_own   # le eccezioni prese dalle altre liste non si contano due volte
        if not line or line[0] in "![" or line in bad or "badfilter" in line:
            continue
        # --- scriptlet: gestiti a parte (scriptlets.js)
        if "+js(" in line and ("##+js(" in line or "#@#+js(" in line):
            continue
        # --- cosmetici
        if "#@#" in line:
            generic_except.add(line.split("#@#", 1)[1])
            continue
        if "#?#" in line or "#$#" in line or "#%#" in line:
            continue
        if "##" in line:
            doms, sel = line.split("##", 1)
            if not sel or sel[0] == "^" or sel.startswith("+js") or any(b in sel for b in BAD_SELECTOR) or not _ascii.match(sel):
                continue
            if not doms:
                generic.append(sel)
                count += mine
                continue
            for d in doms.split(","):
                d = d.strip().lower()
                if d.startswith("~") or not _domain_ok(d):
                    continue
                site.setdefault(d, []).append(sel)
                count += mine
            continue

        # --- rete
        exception = line.startswith("@@")
        if exception:
            line = line[2:]
        opts = ""
        if "$" in line:
            pat, opts = line.rsplit("$", 1)
            if not _opts_ok.match(opts.lower()):
                # opzioni con valori complessi ($removeparam=/.../, $replace=...): non supportate. Mai
                # trattarle come parte dell'indirizzo, o "||sito^$removeparam=x" bloccherebbe il sito intero.
                continue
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
            if name.startswith("domain=") or name.startswith("from="):
                for d in name.split("=", 1)[1].split("|"):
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
                count += mine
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
        count += mine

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
        self.scriptlet_data = ""   # dati per scriptlets.js ("" = nessuno)
        self._current_ids = []
        self.rule_count = 0
        self.ready = Signal()
        self.status = "In preparazione…"
        FILTERS_DIR.mkdir(parents=True, exist_ok=True)
        STORE_DIR.mkdir(parents=True, exist_ok=True)
        self.store = WebKit2.UserContentFilterStore.new(str(STORE_DIR))

    def load(self, force_update=False):
        threading.Thread(target=self._prepare, args=(force_update,), daemon=True).start()

    @staticmethod
    def _fetch(path, url, min_size, force):
        stale = not path.exists() or time.time() - path.stat().st_mtime > MAX_AGE
        if not (force or stale):
            return
        try:
            req = urllib.request.Request(url, headers={"User-Agent": "LightWeb/1.0"})
            with urllib.request.urlopen(req, timeout=30) as r:
                data = r.read()
            if len(data) > min_size:
                tmp = path.with_suffix(".tmp")
                tmp.write_bytes(data)
                tmp.replace(path)
        except Exception as e:
            paths.log(f"Lista {path.name} non scaricata: {e}")

    def _prepare(self, force):
        """In background: aggiorna le liste se vecchie e prepara il JSON solo se qualcosa è cambiato."""
        cosmetic = bool(self.settings["CosmeticFiltering"])

        def include_text(name):
            p = FILTERS_DIR / f"ubo-inc-{name}"
            return p.read_text(encoding="utf-8", errors="replace") if p.exists() else None

        texts = []
        for name, url in LISTS:
            path = FILTERS_DIR / f"{name}.txt"
            self._fetch(path, url, 1000, force)
            if not path.exists():
                continue
            raw = path.read_text(encoding="utf-8", errors="replace")
            # Le liste di uBlock sono divise in più file (!#include): si scaricano anche quelli.
            if url.startswith(UBO_BASE):
                for inc in dict.fromkeys(includes_of(raw)):
                    self._fetch(FILTERS_DIR / f"ubo-inc-{inc}", UBO_BASE + inc, 0, force)
            lines = [ln.strip() for ln in read_list(raw, include_text)]
            texts.append((name, [ln for ln in lines if ln and ln[0] not in "!["]))

        # Dati comuni a tutte le liste: $badfilter, eccezioni, scriptlet
        bad, exceptions, cos_except = set(), [], set()
        scriptlets, scr_except = {}, {}
        for _name, lines in texts:
            for ln in lines:
                if "badfilter" in ln:
                    t = badfilter_target(ln)
                    if t:
                        bad.add(t)
        for name, lines in texts:
            for ln in lines:
                if ln in bad:
                    continue
                if parse_scriptlet(ln, scriptlets, scr_except):
                    continue
                if ln.startswith("@@"):
                    exceptions.append((name, ln))
                elif "#@#" in ln:
                    cos_except.add(ln.split("#@#", 1)[1])
        data = pack_scriptlets(scriptlets, scr_except) if scriptlets else ""
        shared_key = hashlib.sha1("\n".join(sorted(bad) + [e for _, e in exceptions] + sorted(cos_except)).encode()).hexdigest()

        jobs = []
        for name, lines in texts:
            others = [e for n, e in exceptions if n != name]
            ident = f"{name}-" + hashlib.sha1((CONVERTER_VERSION + str(cosmetic) + shared_key + "\n".join(lines)).encode()).hexdigest()[:16]
            jobs.append((name, ident, (lines, others, frozenset(cos_except), frozenset(bad))))
        self._current_ids = [j[1] for j in jobs]
        GLib.idle_add(self._compile_all, jobs, cosmetic, data)

    def _compile_all(self, jobs, cosmetic, scriptlet_data=""):
        self._pending = list(jobs)
        self._new = []
        self._count = 0
        self._cosmetic = cosmetic
        self._scriptlet_data = scriptlet_data
        self._next()
        return False

    def _next(self):
        if not self._pending:
            self.filters = self._new
            self.scriptlet_data = self._scriptlet_data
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
            lines, others, cos_except, bad = text
            rules, n = convert(lines, self._cosmetic, others, cos_except, bad)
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
        # identificatori delle liste compilate in uso (calcolati in _prepare)
        return list(self._current_ids)
