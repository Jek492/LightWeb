"""Password salvate.

Restano nel portachiavi del sistema (GNOME Keyring o KWallet, tramite il servizio Secret Service), cifrate con la
password di accesso al PC: nessun file in chiaro nella cartella dei dati. Tutto l'archivio è un solo elemento del
portachiavi ("LightWeb – password salvate"), letto alla prima occasione e riscritto a ogni modifica.
Le password non vengono sincronizzate con gli altri PC.
"""
import csv
import hashlib
import json
import os
import secrets
import string
import threading
import time
import uuid
import urllib.request
from urllib.parse import urlparse

import gi

gi.require_version("Secret", "1")
from gi.repository import GLib, Secret  # noqa: E402

from . import paths  # noqa: E402
from .stores import Signal, now_ms  # noqa: E402

SCHEMA = Secret.Schema.new("app.lightweb.Passwords", Secret.SchemaFlags.NONE,
                           {"kind": Secret.SchemaAttributeType.STRING, "profile": Secret.SchemaAttributeType.STRING})
ATTRS = {"kind": "vault", "profile": "default"}
LABEL = "LightWeb – password salvate"
if os.environ.get("LIGHTWEB_DATA"):
    # Un profilo separato (prove, versione portatile) ha il suo archivio e non tocca le password vere
    ATTRS["profile"] = str(paths.DATA)
    LABEL += f" ({paths.DATA})"

# Domini di secondo livello: per "amazon.co.uk" il sito è co.uk + amazon, non solo co.uk
_SECOND_LEVEL = {"co", "com", "org", "net", "gov", "edu", "ac", "or", "ne", "go"}

COMMON = {"password", "password1", "123456", "12345678", "123456789", "1234567890", "qwerty", "qwertyuiop", "abc123",
          "111111", "000000", "iloveyou", "admin", "letmein", "welcome", "ciao", "ciao123", "juventus", "napoli",
          "milan", "inter", "roma", "amore", "password123", "qwerty123", "1q2w3e4r", "asdfgh", "zxcvbnm", "dragon",
          "monkey", "football", "baseball", "sunshine", "princess", "passw0rd", "superman", "11111111", "12341234"}


# ====================================================================== utilità

def site_key(host):
    host = (host or "").lower()
    return host[4:] if host.startswith("www.") else host


def origin_of(url):
    """https://host[:porta] (minuscolo) oppure "" se non è un indirizzo web."""
    try:
        u = urlparse((url or "").strip())
    except Exception:
        return ""
    if u.scheme not in ("http", "https") or not u.hostname:
        return ""
    port = u.port
    default = 443 if u.scheme == "https" else 80
    return f"{u.scheme}://{u.hostname.lower()}" + (f":{port}" if port and port != default else "")


def host_of(origin):
    try:
        return urlparse(origin).hostname or ""
    except Exception:
        return ""


def base_domain(host):
    parts = site_key(host).split(".")
    if len(parts) >= 3 and len(parts[-1]) == 2 and parts[-2] in _SECOND_LEVEL:
        return ".".join(parts[-3:])
    return ".".join(parts[-2:])


def generate(length=16):
    """Password casuale con lettere maiuscole e minuscole, cifre e simboli (senza caratteri che si confondono)."""
    lower, upper, digits, symbols = "abcdefghijkmnpqrstuvwxyz", "ABCDEFGHJKLMNPQRSTUVWXYZ", "23456789", "-_!@#$%*?"
    alphabet = lower + upper + digits + symbols
    while True:
        pw = "".join(secrets.choice(alphabet) for _ in range(length))
        if all(any(c in group for c in pw) for group in (lower, upper, digits, symbols)):
            return pw


def is_weak(pw):
    if len(pw) < 8 or pw.lower() in COMMON:
        return True
    classes = sum(any(c in g for c in pw) for g in (string.ascii_lowercase, string.ascii_uppercase, string.digits))
    classes += any(not c.isalnum() for c in pw)
    if len(set(pw)) <= 3:
        return True
    return classes == 1 and len(pw) < 14 or classes == 2 and len(pw) < 10


# ====================================================================== archivio

class PasswordStore:
    def __init__(self):
        self.entries = []      # {"Id","Origin","Url","Username","Password","Note","Created","Updated","LastUsed"}
        self.never = []        # siti (senza www) per cui non chiedere mai di salvare
        self.loaded = False
        self.available = True
        self.error = ""
        self.leaked = set()    # Id delle password trovate tra quelle violate (solo per questa sessione)
        self.leak_checked = 0
        self.changed = Signal()

    # ------------------------------------------------------------------ portachiavi
    def ensure(self):
        """Legge l'archivio dal portachiavi la prima volta che serve. False se il portachiavi non c'è."""
        if self.loaded:
            return self.available
        self.loaded = True
        try:
            data = Secret.password_lookup_sync(SCHEMA, ATTRS, None)
        except GLib.Error as e:
            self.available = False
            self.error = e.message
            paths.log(f"Portachiavi non disponibile: {e.message}")
            return False
        if data:
            try:
                obj = json.loads(data)
                self.entries = [e for e in obj.get("Entries", []) if isinstance(e, dict) and e.get("Origin")]
                self.never = [s for s in obj.get("Never", []) if isinstance(s, str)]
            except Exception as e:
                # Non si riscrive niente sopra un archivio illeggibile
                self.available = False
                self.error = "l'archivio delle password nel portachiavi è illeggibile"
                paths.log(e)
                return False
        return True

    def save(self):
        if not self.ensure():
            return False
        data = json.dumps({"Version": 1, "Entries": self.entries, "Never": self.never}, ensure_ascii=False)
        try:
            Secret.password_store_sync(SCHEMA, ATTRS, Secret.COLLECTION_DEFAULT, LABEL, data, None)
        except GLib.Error as e:
            self.error = e.message
            paths.log(f"Salvataggio delle password non riuscito: {e.message}")
            return False
        self.changed.emit()
        return True

    # ------------------------------------------------------------------ ricerca
    def get(self, eid):
        return next((e for e in self.entries if e["Id"] == eid), None)

    def matches(self, origin):
        """Account utilizzabili su una pagina: stesso sito prima, poi gli altri indirizzi dello stesso dominio.
        Le password salvate per https non si offrono mai su una pagina http."""
        if not self.ensure():
            return []
        page = urlparse(origin)
        host = site_key(page.hostname)
        if not host:
            return []
        exact, related = [], []
        for e in self.entries:
            eo = urlparse(e["Origin"])
            if page.scheme == "http" and eo.scheme == "https":
                continue
            eh = site_key(eo.hostname)
            if eh == host and (eo.port or None) == (page.port or None):
                exact.append(e)
            elif base_domain(eh) == base_domain(host):
                related.append(e)
        key = lambda e: -(e.get("LastUsed") or e.get("Updated") or 0)  # noqa: E731
        return sorted(exact, key=key) + sorted(related, key=key)

    def find(self, origin, username):
        host = site_key(host_of(origin))
        return next((e for e in self.entries if site_key(host_of(e["Origin"])) == host and e["Username"] == username), None)

    # ------------------------------------------------------------------ modifiche
    def add(self, url, username, password, note=""):
        origin = origin_of(url)
        if not origin or not password:
            return None
        e = self.find(origin, username)
        if e:
            e.update(Password=password, Updated=now_ms())
            if note:
                e["Note"] = note
        else:
            e = {"Id": uuid.uuid4().hex, "Origin": origin, "Url": url, "Username": username, "Password": password,
                 "Note": note, "Created": now_ms(), "Updated": now_ms(), "LastUsed": 0}
            self.entries.append(e)
        self.leaked.discard(e["Id"])
        self.save()
        return e

    def update(self, eid, url, username, password, note):
        e = self.get(eid)
        origin = origin_of(url)
        if not e or not origin or not password:
            return False
        if e["Password"] != password:
            self.leaked.discard(eid)
        e.update(Origin=origin, Url=url, Username=username, Password=password, Note=note, Updated=now_ms())
        return self.save()

    def delete(self, eid):
        self.entries = [e for e in self.entries if e["Id"] != eid]
        self.leaked.discard(eid)
        self.save()

    def clear(self):
        if not self.ensure():
            return
        self.entries = []
        self.leaked.clear()
        self.save()

    def record_use(self, eid):
        e = self.get(eid)
        if e:
            e["LastUsed"] = now_ms()
            self.save()

    def set_never(self, origin, never=True):
        key = site_key(host_of(origin)) if "://" in origin else site_key(origin)
        self.never = sorted({s for s in self.never if s != key} | ({key} if never else set()))
        self.save()

    def is_never(self, origin):
        return site_key(host_of(origin)) in self.never

    # ------------------------------------------------------------------ dopo un accesso
    def on_submit(self, origin, username, password):
        """Cosa proporre dopo che l'utente ha inviato un modulo con una password: None, "save" o "update"."""
        if not password or not origin_of(origin) or not self.ensure() or self.is_never(origin):
            return None
        e = self.find(origin, username)
        if e:
            if e["Password"] == password:
                self.record_use(e["Id"])
                return None
            return "update"
        if not username and any(x["Password"] == password for x in self.matches(origin)):
            return None  # campo del nome utente non trovato, ma la password è già salvata
        return "save"

    # ------------------------------------------------------------------ importa ed esporta
    def import_csv(self, path):
        """CSV di Brave, Chrome, Edge, Opera, Vivaldi, Firefox, Bitwarden, 1Password, Safari…
        Restituisce (aggiunte, aggiornate, uguali, scartate)."""
        if not self.ensure():
            raise RuntimeError(self.error or "portachiavi non disponibile")
        with open(path, encoding="utf-8-sig", newline="") as f:
            reader = csv.DictReader(f)
            if not reader.fieldnames:
                raise ValueError("il file è vuoto")
            rows = list(reader)

        def pick(row, *names):
            low = {(k or "").strip().lower(): (v or "") for k, v in row.items()}
            return next((low[n].strip() for n in names if low.get(n, "").strip()), "")

        added = updated = same = skipped = 0
        for row in rows:
            url = pick(row, "url", "login_uri", "website", "web site", "origin_url", "uri")
            username = pick(row, "username", "login_username", "user", "login", "email", "username_value")
            password = pick(row, "password", "login_password", "password_value")
            note = pick(row, "note", "notes", "comments")
            if url and "://" not in url:
                url = "https://" + url
            origin = origin_of(url)
            if not origin or not password:
                skipped += 1  # app Android, voci senza indirizzo web o senza password
                continue
            e = self.find(origin, username)
            if e is None:
                self.entries.append({"Id": uuid.uuid4().hex, "Origin": origin, "Url": url, "Username": username,
                                     "Password": password, "Note": note, "Created": now_ms(), "Updated": now_ms(),
                                     "LastUsed": 0})
                added += 1
            elif e["Password"] != password:
                e.update(Password=password, Updated=now_ms())
                if note and not e.get("Note"):
                    e["Note"] = note
                self.leaked.discard(e["Id"])
                updated += 1
            else:
                same += 1
        if added or updated:
            if not self.save():
                raise RuntimeError(self.error or "salvataggio nel portachiavi non riuscito")
        return added, updated, same, skipped

    def export_csv(self, path):
        """Stesso formato di Chrome e Brave (name,url,username,password,note): si reimporta ovunque."""
        if not self.ensure():
            raise RuntimeError(self.error or "portachiavi non disponibile")
        fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o600)  # leggibile solo dall'utente
        with os.fdopen(fd, "w", encoding="utf-8", newline="") as f:
            w = csv.writer(f)
            w.writerow(["name", "url", "username", "password", "note"])
            for e in sorted(self.entries, key=lambda e: (site_key(host_of(e["Origin"])), e["Username"])):
                w.writerow([site_key(host_of(e["Origin"])), e.get("Url") or e["Origin"], e["Username"], e["Password"],
                            e.get("Note", "")])
        return len(self.entries)

    # ------------------------------------------------------------------ controllo delle password
    def reused_ids(self):
        count = {}
        for e in self.entries:
            count[e["Password"]] = count.get(e["Password"], 0) + 1
        return {e["Id"] for e in self.entries if count[e["Password"]] > 1}

    def weak_ids(self):
        return {e["Id"] for e in self.entries if is_weak(e["Password"])}

    def check_leaks(self, done):
        """Confronta le password con l'archivio di Have I Been Pwned senza inviarle: per ognuna parte solo l'inizio
        (5 caratteri) della sua impronta SHA-1, e il confronto avviene qui. done(trovate, errore) nel thread principale."""
        snapshot = [(e["Id"], hashlib.sha1(e["Password"].encode()).hexdigest().upper()) for e in self.entries]

        def work():
            found, error, cache = set(), None, {}
            try:
                for eid, h in snapshot:
                    prefix, rest = h[:5], h[5:]
                    if prefix not in cache:
                        req = urllib.request.Request(f"https://api.pwnedpasswords.com/range/{prefix}",
                                                     headers={"User-Agent": "LightWeb", "Add-Padding": "true"})
                        with urllib.request.urlopen(req, timeout=15) as r:
                            cache[prefix] = {line.split(":")[0] for line in r.read().decode().splitlines()
                                             if not line.endswith(":0")}
                    if rest in cache[prefix]:
                        found.add(eid)
            except Exception as e:
                error = str(e)

            def finish():
                if error is None:
                    self.leaked = found
                    self.leak_checked = time.time()
                done(found, error)
                return False
            GLib.idle_add(finish)
        threading.Thread(target=work, daemon=True).start()
