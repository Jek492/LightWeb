"""Icone dei siti: piccole (dalla cache di WebKit, per schede e preferiti) e grandi (per la pagina Nuova scheda)."""
import base64
import html
import re
import threading
import urllib.parse
import urllib.request

from gi.repository import GdkPixbuf, GLib

from . import paths
from .stores import Signal

SMALL_DIR = paths.DATA / "favicons"
HD_DIR = SMALL_DIR / "hd"
SMALL_DIR.mkdir(parents=True, exist_ok=True)
UA = "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.0 Safari/605.1.15"
MIN_GOOD, MAX_SIZE = 48, 192


def site_key(host):
    host = (host or "").lower()
    return host[4:] if host.startswith("www.") else host


def host_of(url):
    try:
        u = urllib.parse.urlparse(url)
        return u.hostname or "" if u.scheme in ("http", "https") else ""
    except Exception:
        return ""


class Icons:
    def __init__(self):
        self._small = {}
        self._tried = set()
        self.updated = Signal()

    # ------------------------------------------------------------------ piccole
    def save_small(self, host, pixbuf):
        key = site_key(host)
        if not key or pixbuf is None:
            return
        try:
            pb = pixbuf.scale_simple(32, 32, GdkPixbuf.InterpType.BILINEAR) if pixbuf.get_width() > 32 else pixbuf
            pb.savev(str(SMALL_DIR / f"{key}.png"), "png", [], [])
            self._small[key] = pb.scale_simple(16, 16, GdkPixbuf.InterpType.BILINEAR)
        except Exception:
            pass

    def small(self, host):
        """Icona 16×16 per schede, preferiti e menu (None se non c'è)."""
        key = site_key(host)
        if not key:
            return None
        if key in self._small:
            return self._small[key]
        pb = None
        p = SMALL_DIR / f"{key}.png"
        if p.exists():
            try:
                pb = GdkPixbuf.Pixbuf.new_from_file_at_size(str(p), 16, 16)
            except Exception:
                pb = None
        self._small[key] = pb
        return pb

    # ------------------------------------------------------------------ grandi (Nuova scheda)
    def data_uri(self, url):
        """Icona per la Nuova scheda come data URI: prima quella grande, intanto la si cerca."""
        key = site_key(host_of(url))
        if not key:
            return None
        for ext, mime in ((".png", "image/png"), (".svg", "image/svg+xml")):
            p = HD_DIR / f"{key}{ext}"
            if p.exists():
                return f"data:{mime};base64," + base64.b64encode(p.read_bytes()).decode()
        self.ensure(url)
        p = SMALL_DIR / f"{key}.png"
        if p.exists():
            return "data:image/png;base64," + base64.b64encode(p.read_bytes()).decode()
        return None

    def ensure(self, url):
        key = site_key(host_of(url))
        if not key or key in self._tried:
            return
        self._tried.add(key)
        threading.Thread(target=self._fetch, args=(url, key), daemon=True).start()

    @staticmethod
    def _get(url, limit):
        req = urllib.request.Request(url, headers={"User-Agent": UA, "Accept-Language": "it-IT,it;q=0.9,en;q=0.8"})
        with urllib.request.urlopen(req, timeout=10) as r:
            return r.geturl(), r.headers.get_content_type(), r.read(limit)

    def _fetch(self, page, key):
        try:
            cands = []
            base = page
            try:
                base, ctype, body = self._get(page, 768 * 1024)
                if "html" in ctype:
                    cands += self._parse(body.decode("utf-8", "replace"), base)
            except Exception:
                pass
            for origin in dict.fromkeys(urllib.parse.urljoin(u, "/") for u in (base, page)):
                cands.append((urllib.parse.urljoin(origin, "apple-touch-icon.png"), 170))
                cands.append((urllib.parse.urljoin(origin, "favicon.ico"), 20))
            fallback, fb_size, seen = None, 16, set()
            for url, _score in sorted(cands, key=lambda c: -c[1]):
                if url in seen:
                    continue
                seen.add(url)
                try:
                    _u, ctype, data = self._get(url, 2 * 1024 * 1024)
                except Exception:
                    continue
                if "html" in ctype or not data:
                    continue
                head = data[:1024].decode("utf-8", "ignore").lstrip("﻿ \r\n\t").lower()
                if head.startswith("<svg") or (head.startswith("<?xml") and "<svg" in head):
                    self._save(key, ".svg", data)
                    return
                png, size = self._to_png(data)
                if png is None:
                    continue
                if size >= MIN_GOOD:
                    self._save(key, ".png", png)
                    return
                if size > fb_size:
                    fallback, fb_size = png, size
            if fallback and fb_size >= 32:
                self._save(key, ".png", fallback)
        except Exception as e:
            paths.log(e)

    @staticmethod
    def _parse(text, base):
        end = text.lower().find("</head>")
        head = text[:end] if end > 0 else text
        m = re.search(r"<base\b[^>]*href\s*=\s*[\"']([^\"']+)", head, re.I)
        if m:
            base = urllib.parse.urljoin(base, html.unescape(m.group(1)))
        out = []
        for tag in re.findall(r"<link\b[^>]*>", head, re.I):
            attrs = {k.lower(): html.unescape(a or b or c) for k, a, b, c in
                     re.findall(r"\b(rel|href|sizes|type)\s*=\s*(?:\"([^\"]*)\"|'([^']*)'|([^\s>]+))", tag, re.I)}
            rels = attrs.get("rel", "").lower().split()
            href = attrs.get("href", "").strip()
            touch = any(r.startswith("apple-touch-icon") for r in rels)
            if not href or href.startswith("data:") or not (touch or "icon" in rels):
                continue
            url = urllib.parse.urljoin(base, href)
            if not url.startswith(("http://", "https://")):
                continue
            size = 0
            for s in attrs.get("sizes", "").lower().split():
                if s == "any":
                    size = max(size, 512)
                elif "x" in s and s.split("x")[0].isdigit():
                    size = max(size, int(s.split("x")[0]))
            svg = "svg" in attrs.get("type", "") or urllib.parse.urlparse(url).path.lower().endswith(".svg")
            if not size:
                size = 512 if svg else 180 if touch else 32
            out.append((url, 300 if svg else min(size, 256)))
        return out

    @staticmethod
    def _to_png(data):
        try:
            loader = GdkPixbuf.PixbufLoader()
            loader.write(data)
            loader.close()
            pb = loader.get_pixbuf()
            if pb is None:
                return None, 0
            size = min(pb.get_width(), pb.get_height())
            if max(pb.get_width(), pb.get_height()) > MAX_SIZE:
                k = MAX_SIZE / max(pb.get_width(), pb.get_height())
                pb = pb.scale_simple(max(1, int(pb.get_width() * k)), max(1, int(pb.get_height() * k)),
                                     GdkPixbuf.InterpType.HYPER)
            ok, buf = pb.save_to_bufferv("png", [], [])
            return (bytes(buf), size) if ok else (None, 0)
        except Exception:
            return None, 0

    def _save(self, key, ext, data):
        try:
            HD_DIR.mkdir(parents=True, exist_ok=True)
            (HD_DIR / f"{key}{ext}").write_bytes(data)
            other = HD_DIR / f"{key}{'.svg' if ext == '.png' else '.png'}"
            if other.exists():
                other.unlink()
        except Exception:
            return
        GLib.idle_add(lambda: (self.updated.emit(), False)[1])
