"""Cronologia (SQLite, stesso schema della versione Windows), preferiti e download."""
import json
import os
import sqlite3
import threading
import time

from . import paths


def now_ms() -> int:
    return int(time.time() * 1000)


class Signal:
    """Un evento semplice: chi si iscrive viene chiamato a ogni emit()."""

    def __init__(self):
        self._subs = []

    def connect(self, fn):
        self._subs.append(fn)

    def disconnect(self, fn):
        if fn in self._subs:
            self._subs.remove(fn)

    def emit(self, *a):
        for fn in list(self._subs):
            try:
                fn(*a)
            except Exception as e:
                paths.log(e)


# ====================================================================== Cronologia

class History:
    def __init__(self, path=None):
        self.path = str(path or paths.DATA / "history.db")
        self.lock = threading.Lock()
        self.deleted = Signal()  # url oppure None (= tutto): da ripetere sugli altri PC
        with self._db() as c:
            c.executescript("""
                PRAGMA journal_mode=WAL;
                CREATE TABLE IF NOT EXISTS history(
                    url TEXT PRIMARY KEY, title TEXT NOT NULL DEFAULT '',
                    visits INTEGER NOT NULL DEFAULT 1, last_visit INTEGER NOT NULL);
                CREATE INDEX IF NOT EXISTS ix_history_last ON history(last_visit DESC);
            """)

    def _db(self):
        c = sqlite3.connect(self.path, timeout=5)
        return c

    def add_visit(self, url, title):
        try:
            with self.lock, self._db() as c:
                c.execute("""INSERT INTO history(url, title, visits, last_visit) VALUES(?, ?, 1, ?)
                             ON CONFLICT(url) DO UPDATE SET visits = visits + 1, last_visit = excluded.last_visit,
                             title = CASE WHEN excluded.title <> '' THEN excluded.title ELSE title END""",
                          (url, title or "", now_ms()))
        except Exception as e:
            paths.log(e)

    def update_title(self, url, title):
        if not title:
            return
        try:
            with self.lock, self._db() as c:
                c.execute("UPDATE history SET title = ? WHERE url = ?", (title, url))
        except Exception:
            pass

    @staticmethod
    def _like(text):
        return "%" + text.replace("\\", "\\\\").replace("%", "\\%").replace("_", "\\_") + "%"

    def search(self, text, limit):
        return self._query("WHERE url LIKE ? ESCAPE '\\' OR title LIKE ? ESCAPE '\\' ORDER BY visits DESC, last_visit DESC LIMIT ?",
                           (self._like(text), self._like(text), limit))

    def recent(self, text, limit):
        if not text:
            return self._query("ORDER BY last_visit DESC LIMIT ?", (limit,))
        return self._query("WHERE url LIKE ? ESCAPE '\\' OR title LIKE ? ESCAPE '\\' ORDER BY last_visit DESC LIMIT ?",
                           (self._like(text), self._like(text), limit))

    def _query(self, where, args):
        try:
            with self._db() as c:
                return c.execute("SELECT url, title, visits, last_visit FROM history " + where, args).fetchall()
        except Exception as e:
            paths.log(e)
            return []

    def delete(self, url):
        self.deleted.emit(url)
        try:
            with self.lock, self._db() as c:
                c.execute("DELETE FROM history WHERE url = ?", (url,))
        except Exception:
            pass

    def clear(self):
        self.deleted.emit(None)
        try:
            with self.lock, self._db() as c:
                c.execute("DELETE FROM history")
        except Exception:
            pass

    # --- sincronizzazione
    def export_recent(self, limit):
        return self._query("ORDER BY last_visit DESC LIMIT ?", (limit,))

    def merge_remote(self, rows):
        try:
            with self.lock, self._db() as c:
                c.executemany("""INSERT INTO history(url, title, visits, last_visit) VALUES(?, ?, ?, ?)
                                 ON CONFLICT(url) DO UPDATE SET visits = MAX(visits, excluded.visits),
                                 title = CASE WHEN excluded.last_visit > last_visit AND excluded.title <> '' THEN excluded.title ELSE title END,
                                 last_visit = MAX(last_visit, excluded.last_visit)""",
                              [(u, t or "", max(1, int(v)), int(l)) for u, t, v, l in rows])
        except Exception as e:
            paths.log(e)

    def delete_if_older(self, url, ms):
        try:
            with self.lock, self._db() as c:
                c.execute("DELETE FROM history WHERE url = ? AND last_visit <= ?", (url, ms))
        except Exception:
            pass

    def clear_older(self, ms):
        try:
            with self.lock, self._db() as c:
                c.execute("DELETE FROM history WHERE last_visit <= ?", (ms,))
        except Exception:
            pass


# ====================================================================== Preferiti

BAR_NAME = "Barra dei preferiti"
OTHER_NAME = "Altri preferiti"


class Bookmarks:
    """Stesso formato di bookmarks.json di Windows: {"Bar": nodo, "Other": nodo}, nodo = {Title, Url?, Children?}."""

    def __init__(self):
        self.file = paths.DATA / "bookmarks.json"
        self.changed = Signal()
        self.bar = {"Title": BAR_NAME, "Children": []}
        self.other = {"Title": OTHER_NAME, "Children": []}
        try:
            with open(self.file, encoding="utf-8") as f:
                d = json.load(f)
            self.bar = d.get("Bar") or self.bar
            self.other = d.get("Other") or self.other
            self.bar.setdefault("Children", [])
            self.other.setdefault("Children", [])
        except FileNotFoundError:
            pass
        except Exception as e:
            paths.log(e)

    def save(self):
        try:
            tmp = self.file.with_suffix(".tmp")
            with open(tmp, "w", encoding="utf-8") as f:
                json.dump({"Bar": self.bar, "Other": self.other}, f, ensure_ascii=False, indent=2)
            os.replace(tmp, self.file)
        except Exception as e:
            paths.log(e)
        self.changed.emit()

    def walk(self, folder=None, path=None):
        if folder is None:
            yield from self.walk(self.bar, BAR_NAME)
            yield from self.walk(self.other, OTHER_NAME)
            return
        for c in folder.get("Children") or []:
            yield c, folder, path
            if c.get("Url") is None:
                yield from self.walk(c, path + " / " + c.get("Title", ""))

    def contains(self, url):
        return any(n.get("Url") == url for n, _p, _path in self.walk())

    def add(self, title, url):
        self.bar["Children"].append({"Title": title, "Url": url})
        self.save()

    def remove_url(self, url):
        for n, parent, _ in list(self.walk()):
            if n.get("Url") == url and n in parent["Children"]:
                parent["Children"].remove(n)
        self.save()


# ====================================================================== Download

class Downloads:
    def __init__(self):
        self.file = paths.DATA / "downloads.json"
        self.items = []      # dict: path, url, total, received, state ("in-progress"|"completed"|"failed"), started, op
        self.changed = Signal()
        try:
            with open(self.file, encoding="utf-8") as f:
                for d in json.load(f):
                    if d.get("state") == "in-progress":
                        d["state"] = "failed"
                    self.items.append(d)
        except FileNotFoundError:
            pass
        except Exception as e:
            paths.log(e)

    def save(self):
        try:
            data = [{k: v for k, v in d.items() if k != "op"} for d in self.items[-200:]]
            with open(self.file, "w", encoding="utf-8") as f:
                json.dump(data, f, ensure_ascii=False)
        except Exception as e:
            paths.log(e)

    def notify(self):
        self.changed.emit()

    def clear_finished(self):
        self.items = [d for d in self.items if d.get("state") == "in-progress"]
        self.save()
        self.notify()
