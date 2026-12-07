"""
Sincronizzazione con gli altri PC (anche LightWeb Windows) attraverso una cartella condivisa.

Stesso formato di Data/SyncService.cs:
  <cartella>/LightWeb/devices/<id-del-PC>.json
  { "format": 1, "device": id, "name": nome, "platform": "linux", "updated": ms,
    "items": { chiave: { "t": ms, "v": valore } },
    "history": [[url, titolo, visite, ultimaVisitaMs], ...],
    "historyDeleted": { url: ms }, "historyClearedAt": ms }
Ogni PC scrive solo il proprio file e legge quelli degli altri; per ogni voce vince la modifica più recente.
"""
import json
import os
from pathlib import Path

from gi.repository import Gio, GLib

from . import paths
from .stores import Signal, now_ms

FORMAT = 1
HISTORY_LIMIT = 3000
STATE_FILE = paths.DATA / "sync-state.json"


def _canon(v):
    return json.dumps(v, ensure_ascii=False, separators=(",", ":"), sort_keys=False)


class SyncService:
    def __init__(self, app):
        self.app = app
        self.s = app.settings
        self.status_changed = Signal()
        self.last_sync = None
        self.last_error = ""
        self.devices = []      # (id, nome, piattaforma, aggiornato_ms, è_questo)
        self.state = self._load_state()
        self._debounce = 0
        self._monitor = None
        self._running = False
        self._again = False
        GLib.timeout_add_seconds(120, self._periodic)
        app.settings_changed.connect(self.schedule)
        app.bookmarks.changed.connect(self.schedule)
        app.quicklinks_changed.connect(self.schedule)
        app.history.deleted.connect(self._on_history_deleted)
        self.restart()

    # ------------------------------------------------------------------ voci sincronizzate
    def _items(self):
        s, app = self.s, self.app

        def node_out(n):
            if n.get("Url") is None:
                return {"title": n.get("Title", ""), "children": [node_out(c) for c in n.get("Children") or []]}
            return {"title": n.get("Title", ""), "url": n.get("Url")}

        def node_in(o):
            if "url" in o and o["url"] is not None:
                return {"Title": o.get("title", ""), "Url": o["url"]}
            return {"Title": o.get("title", ""), "Children": [node_in(c) for c in o.get("children") or [] if isinstance(c, dict)]}

        def set_bookmarks(v):
            v = v if isinstance(v, dict) else {}
            app.bookmarks.bar["Children"] = [node_in(c) for c in v.get("bar") or [] if isinstance(c, dict)]
            app.bookmarks.other["Children"] = [node_in(c) for c in v.get("other") or [] if isinstance(c, dict)]

        def simple(key, kind):
            def setter(v):
                if isinstance(v, kind):
                    s[key] = v
            return (lambda: s[key]), setter

        items = {
            "settings.theme": simple("Theme", str),
            "settings.accent": simple("Accent", str),
            "settings.customThemes": (
                lambda: [{"id": c.get("Id", ""), "name": c.get("Name", ""), "background": c.get("Background", ""),
                          "accent": c.get("Accent", "")} for c in s["CustomThemes"]],
                lambda v: s.__setitem__("CustomThemes", [
                    {"Id": c.get("id", ""), "Name": c.get("name", "Tema"), "Background": c.get("background", "#1F2023"),
                     "Accent": c.get("accent", "#4C8DF6")} for c in (v or []) if isinstance(c, dict) and c.get("id")])),
            "settings.searchEngine": simple("SearchEngine", str),
            "settings.customSearchUrl": simple("CustomSearchUrl", str),
            "settings.homePage": simple("HomePage", str),
            "settings.nightMode": simple("NightMode", bool),
            "settings.showBookmarksBar": simple("ShowBookmarksBar", bool),
            "settings.newTabShortcuts": simple("NewTabShortcuts", bool),
            "settings.adblock": simple("AdblockEnabled", bool),
            "settings.cosmetic": simple("CosmeticFiltering", bool),
            "settings.strictTracking": simple("StrictTracking", bool),
            "settings.autoRejectCookies": simple("AutoRejectCookies", bool),
            "settings.shieldsDownSites": (
                lambda: sorted(s["ShieldsDownSites"], key=str.lower),
                lambda v: s.__setitem__("ShieldsDownSites", sorted({str(x).lower() for x in (v or []) if x}))),
            "quickLinks": (
                lambda: [{"title": q.get("Title", ""), "url": q.get("Url", "")} for q in (s["QuickLinks"] or [])],
                lambda v: s.__setitem__("QuickLinks", [{"Title": q.get("title", ""), "Url": q.get("url", "")}
                                                      for q in (v or []) if isinstance(q, dict) and q.get("url")])),
            "bookmarks": (
                lambda: {"bar": [node_out(c) for c in app.bookmarks.bar["Children"]],
                         "other": [node_out(c) for c in app.bookmarks.other["Children"]]},
                set_bookmarks),
        }
        return items

    # ------------------------------------------------------------------ avvio e trigger
    @property
    def enabled(self):
        f = self.s["SyncFolder"]
        return bool(f) and os.path.isdir(f)

    def devices_dir(self, folder=None):
        return Path(folder or self.s["SyncFolder"]) / "LightWeb" / "devices"

    def restart(self):
        if self._monitor:
            self._monitor.cancel()
            self._monitor = None
        if not self.enabled:
            self.devices = []
            self.status_changed.emit()
            return
        try:
            d = self.devices_dir()
            d.mkdir(parents=True, exist_ok=True)
            self._monitor = Gio.File.new_for_path(str(d)).monitor_directory(Gio.FileMonitorFlags.WATCH_MOVES, None)
            self._monitor.connect("changed", self._on_folder_changed)
        except Exception as e:
            paths.log(e)
        GLib.idle_add(self._sync_idle)

    def _on_folder_changed(self, _mon, f, other, _event):
        name = (other or f).get_basename() or ""
        if name.endswith(".json") and not name.startswith(self.s["DeviceId"]):
            self.schedule()

    def schedule(self, *_):
        if not self.enabled:
            return
        if self._debounce:
            GLib.source_remove(self._debounce)
        self._debounce = GLib.timeout_add_seconds(4, self._sync_idle)

    def _periodic(self):
        self.sync_now()
        return True

    def _sync_idle(self):
        self._debounce = 0
        self.sync_now()
        return False

    def _on_history_deleted(self, url):
        if url is None:
            self.state["historyClearedAt"] = now_ms()
            self.state["historyDeleted"] = {}
        else:
            self.state["historyDeleted"][url] = now_ms()
        self._save_state()
        self.schedule()

    # ------------------------------------------------------------------ sincronizzazione
    def sync_now(self):
        if not self.enabled:
            return
        if self._running:
            self._again = True
            return
        self._running = True
        try:
            while True:
                self._again = False
                self._sync_once()
                if not self._again:
                    break
            self.last_error = ""
        except Exception as e:
            self.last_error = str(e)
            paths.log(e)
        finally:
            self._running = False
            self.status_changed.emit()

    def _sync_once(self):
        me = self.s["DeviceId"]
        d = self.devices_dir()
        now = now_ms()
        st = self.state
        items = self._items()

        # 1. file degli altri PC
        remotes = self._read_devices(d, me)

        # 2. modifiche fatte qui (al primo ingresso con altri PC presenti, si prendono i loro valori)
        joining = not st["items"] and bool(remotes)
        for key, (get, _set) in items.items():
            v = _canon(get())
            e = st["items"].get(key)
            if not e or e["v"] != v:
                st["items"][key] = {"t": 0 if joining else now, "v": v}

        # 3. per ogni voce vince la più recente
        changed_settings = changed_bm = changed_links = False
        for key, (get, set_) in items.items():
            local = st["items"][key]
            best, best_t = None, local["t"]
            for r in remotes:
                e = (r["doc"].get("items") or {}).get(key)
                if isinstance(e, dict) and isinstance(e.get("t"), int) and e["t"] > best_t:
                    best, best_t = e, e["t"]
            if best is None:
                continue
            if _canon(best.get("v")) != local["v"]:
                set_(best.get("v"))
                if key == "bookmarks":
                    changed_bm = True
                elif key == "quickLinks":
                    changed_links = True
                else:
                    changed_settings = True
            st["items"][key] = {"t": best_t, "v": _canon(get())}

        # 4. cronologia
        hist = self.app.history
        for r in remotes:
            if st["seen"].get(r["id"]) == r["updated"]:
                continue
            doc = r["doc"]
            cleared = doc.get("historyClearedAt") or 0
            if isinstance(cleared, int) and cleared > st["historyClearedAt"]:
                hist.clear_older(cleared)
                st["historyClearedAt"] = cleared
            for url, ms in (doc.get("historyDeleted") or {}).items():
                if isinstance(ms, int):
                    hist.delete_if_older(url, ms)
                    if st["historyDeleted"].get(url, 0) < ms:
                        st["historyDeleted"][url] = ms
            rows = []
            for h in doc.get("history") or []:
                if not isinstance(h, list) or len(h) < 4 or not h[0]:
                    continue
                url, title, visits, last = h[0], h[1] or "", h[2] or 1, h[3] or 0
                if last <= st["historyClearedAt"] or last <= st["historyDeleted"].get(url, -1):
                    continue
                rows.append((url, title, visits, last))
            hist.merge_remote(rows)
            st["seen"][r["id"]] = r["updated"]
        cutoff = now - 60 * 24 * 3600 * 1000
        st["historyDeleted"] = {u: t for u, t in st["historyDeleted"].items() if t >= cutoff}

        # 5. applicazione delle modifiche arrivate
        if changed_bm:
            self.app.bookmarks.save()
        if changed_settings or changed_links:
            self.app.notify_settings_changed()
        if changed_links:
            self.app.quicklinks_changed.emit()
        self._save_state()

        # 6. file di questo PC (scritto in un colpo: gli altri non leggono mai un file a metà)
        doc = {
            "format": FORMAT, "device": me, "name": self.s["DeviceName"], "platform": "linux", "updated": now_ms(),
            "items": {k: {"t": e["t"], "v": json.loads(e["v"])} for k, e in st["items"].items()},
            "history": [[u, t, v, l] for u, t, v, l in hist.export_recent(HISTORY_LIMIT)],
            "historyDeleted": st["historyDeleted"],
            "historyClearedAt": st["historyClearedAt"],
        }
        d.mkdir(parents=True, exist_ok=True)
        tmp = d / f".{me}.tmp"
        with open(tmp, "w", encoding="utf-8") as f:
            json.dump(doc, f, ensure_ascii=False, separators=(",", ":"))
        os.replace(tmp, d / f"{me}.json")

        self.last_sync = GLib.DateTime.new_now_local()
        self.devices = [(me, self.s["DeviceName"], "linux", now_ms(), True)] + \
                       [(r["id"], r["name"], r["platform"], r["updated"], False) for r in remotes]

    def _read_devices(self, d, me):
        out = []
        if not d.is_dir():
            return out
        for f in d.glob("*.json"):
            stem = f.stem
            if stem.lower() == me.lower() or " " in stem or "conflict" in stem.lower():
                continue
            try:
                with open(f, encoding="utf-8") as fh:
                    doc = json.load(fh)
                if not isinstance(doc, dict) or (doc.get("format") or 0) > FORMAT:
                    continue
                out.append({"id": doc.get("device") or stem, "name": doc.get("name") or stem,
                            "platform": doc.get("platform") or "?", "updated": doc.get("updated") or 0, "doc": doc})
            except Exception:
                pass  # file a metà: si riprova al prossimo giro
        return out

    # ------------------------------------------------------------------ stato locale
    def _load_state(self):
        st = {"items": {}, "historyDeleted": {}, "historyClearedAt": 0, "seen": {}}
        try:
            with open(STATE_FILE, encoding="utf-8") as f:
                st.update(json.load(f))
        except FileNotFoundError:
            pass
        except Exception as e:
            paths.log(e)
        return st

    def _save_state(self):
        try:
            with open(STATE_FILE, "w", encoding="utf-8") as f:
                json.dump(self.state, f, ensure_ascii=False)
        except Exception as e:
            paths.log(e)

    def remove_this_device(self, folder):
        try:
            f = self.devices_dir(folder) / f"{self.s['DeviceId']}.json"
            if f.exists():
                f.unlink()
        except Exception as e:
            paths.log(e)
