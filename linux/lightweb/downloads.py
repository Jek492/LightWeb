"""Download: nome del file, cartella scelta (o richiesta), avanzamento per il pannello e il menu."""
import os
import time
import urllib.parse

from gi.repository import GLib, Gtk


def unique_path(folder, name):
    name = name or "download"
    base, ext = os.path.splitext(name)
    p = os.path.join(folder, name)
    i = 1
    while os.path.exists(p):
        p = os.path.join(folder, f"{base} ({i}){ext}")
        i += 1
    return p


def track(app, download):
    entry = {"path": "", "url": "", "total": 0, "received": 0, "state": "in-progress", "started": time.time(), "op": download}
    try:
        entry["url"] = download.get_request().get_uri()
    except Exception:
        pass

    def decide(dl, suggested):
        s = app.settings
        name = os.path.basename(suggested or urllib.parse.unquote(os.path.basename(urllib.parse.urlparse(entry["url"]).path)) or "download")
        folder = s["DownloadDir"] or GLib.get_user_special_dir(GLib.UserDirectory.DIRECTORY_DOWNLOAD) or os.path.expanduser("~")
        os.makedirs(folder, exist_ok=True)
        if s["AskDownloadLocation"]:
            parent = next((w for w in app.windows if w.is_active()), app.windows[0] if app.windows else None)
            dlg = Gtk.FileChooserNative.new("Salva con nome", parent, Gtk.FileChooserAction.SAVE, "_Salva", "_Annulla")
            dlg.set_current_folder(folder)
            dlg.set_current_name(name)
            dlg.set_do_overwrite_confirmation(True)
            if dlg.run() != Gtk.ResponseType.ACCEPT:
                dl.cancel()
                return True
            path = dlg.get_filename()
        else:
            path = unique_path(folder, name)
        entry["path"] = path
        dl.set_destination(GLib.filename_to_uri(path, None))
        app.downloads.items.append(entry)
        app.downloads.notify()
        return True

    last = [0.0]

    def progress(dl, _len):
        entry["received"] = dl.get_received_data_length()
        try:
            entry["total"] = dl.get_response().get_content_length()
        except Exception:
            pass
        now = time.time()
        if now - last[0] > 0.4:  # il pannello si aggiorna al massimo 2-3 volte al secondo
            last[0] = now
            app.downloads.notify()

    def finished(dl):
        if entry["state"] == "in-progress":
            entry["state"] = "completed"
            entry["received"] = dl.get_received_data_length()
        entry.pop("op", None)
        app.downloads.save()
        app.downloads.notify()

    def failed(dl, err):
        entry["state"] = "failed"
        entry["reason"] = "Annullato" if "cancel" in (err.message or "").lower() else (err.message or "Non riuscito")

    download.connect("decide-destination", decide)
    download.connect("received-data", progress)
    download.connect("finished", finished)
    download.connect("failed", failed)


def size(b):
    b = b or 0
    if b >= 1 << 30:
        return f"{b / (1 << 30):.1f} GB"
    if b >= 1 << 20:
        return f"{b / (1 << 20):.1f} MB"
    if b >= 1 << 10:
        return f"{b / 1024:.0f} KB"
    return f"{b} B"


def status_text(d):
    st = d.get("state")
    if st == "in-progress":
        return f"{size(d.get('received'))} di {size(d.get('total'))}" if d.get("total") else size(d.get("received"))
    if st == "completed":
        if not os.path.exists(d.get("path", "")):
            return "File eliminato o spostato"
        return f"{size(d.get('total') or d.get('received'))}  ·  {time.strftime('%d/%m %H:%M', time.localtime(d.get('started', 0)))}"
    return d.get("reason") or "Non riuscito"
