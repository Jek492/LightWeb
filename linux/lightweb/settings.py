"""Impostazioni, salvate in ~/.local/share/lightweb/settings.json (stessi nomi della versione Windows)."""
import json
import os
import socket
import uuid

from . import paths

FILE = paths.DATA / "settings.json"

SEARCH_ENGINES = [
    ("google", "Google", "https://www.google.com/search?q=%s"),
    ("bing", "Bing", "https://www.bing.com/search?q=%s"),
    ("duckduckgo", "DuckDuckGo", "https://duckduckgo.com/?q=%s"),
    ("brave", "Brave Search", "https://search.brave.com/search?q=%s"),
    ("ecosia", "Ecosia", "https://www.ecosia.org/search?q=%s"),
    ("startpage", "Startpage", "https://www.startpage.com/do/search?q=%s"),
    ("qwant", "Qwant", "https://www.qwant.com/?q=%s"),
]

DEFAULTS = {
    # Generale
    "HomePage": "https://www.google.com",
    "Startup": 0,               # 0 = pagina iniziale, 1 = riprendi da dove avevi lasciato
    "LastSession": [],
    "ShowBookmarksBar": True,
    "NewTabShortcuts": True,
    "QuickLinks": None,         # None = non ancora create
    # Aspetto
    "Theme": "dark",
    "Accent": "orange",
    "NightMode": False,
    "CustomThemes": [],         # [{"Id","Name","Background","Accent"}]
    # Ricerca
    "SearchEngine": "google",
    "CustomSearchUrl": "",
    # Download
    "DownloadDir": "",
    "AskDownloadLocation": False,
    # Protezione
    "AdblockEnabled": True,
    "CosmeticFiltering": True,
    "StrictTracking": True,
    "AutoRejectCookies": True,
    "ShieldsDownSites": [],
    # Password (restano di questo PC, nel portachiavi del sistema)
    "PasswordOffer": True,      # proponi di salvare dopo un accesso
    "PasswordAutofill": True,   # mostra gli account salvati nei moduli di accesso
    # Sincronizzazione (restano di questo PC)
    "SyncFolder": "",
    "DeviceId": "",
    "DeviceName": "",
    # Finestra
    "WindowWidth": 1280,
    "WindowHeight": 820,
    "WindowMaximized": False,
}


class Settings(dict):
    """Un dizionario con i valori di default e un salvataggio atomico."""

    def __init__(self):
        super().__init__(DEFAULTS)
        try:
            with open(FILE, encoding="utf-8") as f:
                data = json.load(f)
            if isinstance(data, dict):
                self.update({k: v for k, v in data.items() if k in DEFAULTS})
        except FileNotFoundError:
            pass
        except Exception as e:  # file rovinato: si riparte dai default
            paths.log(e)
        if not self["DeviceId"]:
            self["DeviceId"] = uuid.uuid4().hex[:12]
        if not self["DeviceName"]:
            self["DeviceName"] = socket.gethostname() or "Linux"
        if not self["DownloadDir"]:
            self["DownloadDir"] = paths.downloads_dir()
        self.save()

    def save(self):
        try:
            tmp = FILE.with_suffix(".tmp")
            with open(tmp, "w", encoding="utf-8") as f:
                json.dump(self, f, ensure_ascii=False, indent=2)
            os.replace(tmp, FILE)
        except Exception as e:
            paths.log(e)

    # --- utilità
    @staticmethod
    def site_key(host: str) -> str:
        host = (host or "").lower()
        return host[4:] if host.startswith("www.") else host

    def is_shield_down(self, host: str) -> bool:
        return bool(host) and self.site_key(host) in {s.lower() for s in self["ShieldsDownSites"]}

    def set_shield(self, host: str, up: bool):
        key = self.site_key(host)
        sites = [s for s in self["ShieldsDownSites"] if s.lower() != key]
        if not up:
            sites.append(key)
        self["ShieldsDownSites"] = sorted(sites)

    def search_template(self) -> str:
        if self["SearchEngine"] == "custom" and "%s" in self["CustomSearchUrl"]:
            return self["CustomSearchUrl"]
        for eid, _name, url in SEARCH_ENGINES:
            if eid == self["SearchEngine"]:
                return url
        return SEARCH_ENGINES[0][2]

    def search_name(self) -> str:
        if self["SearchEngine"] == "custom" and "%s" in self["CustomSearchUrl"]:
            from urllib.parse import urlparse
            return self.site_key(urlparse(self["CustomSearchUrl"].replace("%s", "x")).hostname or "") or "motore personalizzato"
        for eid, name, _url in SEARCH_ENGINES:
            if eid == self["SearchEngine"]:
                return name
        return SEARCH_ENGINES[0][1]

    def search_url(self, query: str) -> str:
        from urllib.parse import quote
        return self.search_template().replace("%s", quote(query, safe=""))
