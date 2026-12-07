"""Cartelle di LightWeb secondo le convenzioni di Linux (XDG). LIGHTWEB_DATA ne permette un'altra (prove)."""
import os
from pathlib import Path

_custom = os.environ.get("LIGHTWEB_DATA")
DATA = Path(_custom) if _custom else Path(os.environ.get("XDG_DATA_HOME", Path.home() / ".local/share")) / "lightweb"
CACHE = (Path(_custom) / "cache") if _custom else Path(os.environ.get("XDG_CACHE_HOME", Path.home() / ".cache")) / "lightweb"
PACKAGE = Path(__file__).resolve().parent
ASSETS = PACKAGE / "data"

for d in (DATA, CACHE):
    d.mkdir(parents=True, exist_ok=True)


def downloads_dir() -> str:
    """La cartella Download dell'utente (anche se localizzata, es. ~/Scaricati)."""
    try:
        from gi.repository import GLib
        d = GLib.get_user_special_dir(GLib.UserDirectory.DIRECTORY_DOWNLOAD)
        if d:
            return d
    except Exception:
        pass
    return str(Path.home() / "Downloads")


def log(exc: BaseException | str) -> None:
    import datetime
    import traceback
    try:
        with open(DATA / "error.log", "a", encoding="utf-8") as f:
            text = exc if isinstance(exc, str) else "".join(traceback.format_exception(exc))
            f.write(f"[{datetime.datetime.now():%d/%m/%Y %H:%M:%S}] {text}\n\n")
    except Exception:
        pass
