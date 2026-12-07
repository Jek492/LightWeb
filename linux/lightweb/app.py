"""Avvio di LightWeb per Linux: un solo processo per tutte le finestre, motore WebKitGTK condiviso."""
import os

import gi

gi.require_version("Gtk", "3.0")
gi.require_version("Gdk", "3.0")
gi.require_version("WebKit2", "4.1")
from gi.repository import Gdk, Gio, GLib, Gtk, WebKit2  # noqa: E402

from . import paths, themes  # noqa: E402
from .adblock import AdBlock  # noqa: E402
from .icons import Icons  # noqa: E402
from .newtab import NewTab  # noqa: E402
from .settings import Settings  # noqa: E402
from .stores import Bookmarks, Downloads, History, Signal  # noqa: E402

APP_ID = "app.lightweb.LightWeb"


class LightWebApp(Gtk.Application):
    def __init__(self):
        super().__init__(application_id=APP_ID, flags=Gio.ApplicationFlags.HANDLES_COMMAND_LINE)
        GLib.set_application_name("LightWeb")
        self.settings = None
        self.windows = []
        self.settings_window = None

    # ------------------------------------------------------------------ avvio
    def do_startup(self):
        Gtk.Application.do_startup(self)
        self.settings = Settings()
        self.history = History()
        self.bookmarks = Bookmarks()
        self.downloads = Downloads()
        self.icons = Icons()
        from .passwords import PasswordStore
        self.passwords = PasswordStore()  # il portachiavi si apre solo quando serve
        self.settings_changed = Signal()
        self.quicklinks_changed = Signal()
        self.newtab = NewTab(self)
        self.icons.updated.connect(lambda: self.quicklinks_changed.emit())

        # Tema dell'interfaccia
        self.css = Gtk.CssProvider()
        Gtk.StyleContext.add_provider_for_screen(Gdk.Screen.get_default(), self.css, Gtk.STYLE_PROVIDER_PRIORITY_APPLICATION)
        self.apply_theme()

        # Motore: un contesto con dati salvati e uno temporaneo per le finestre private
        self.context = self._make_context(ephemeral=False)
        self.private_context = None

        self.adblock = AdBlock(self.settings)
        self.adblock.ready.connect(self._on_filters_ready)
        self.adblock.load()

        from .sync import SyncService
        self.sync = SyncService(self)

        icon = paths.ASSETS / "lightweb.png"
        if icon.exists():
            Gtk.Window.set_default_icon_from_file(str(icon))

    def _make_context(self, ephemeral):
        if ephemeral:
            mgr = WebKit2.WebsiteDataManager.new_ephemeral()
        else:
            mgr = WebKit2.WebsiteDataManager(base_data_directory=str(paths.DATA / "web"),
                                             base_cache_directory=str(paths.CACHE / "web"))
            mgr.get_cookie_manager().set_persistent_storage(str(paths.DATA / "web" / "cookies.sqlite"),
                                                            WebKit2.CookiePersistentStorage.SQLITE)
        try:
            mgr.set_itp_enabled(bool(self.settings["StrictTracking"]))
        except Exception:
            pass
        ctx = WebKit2.WebContext.new_with_website_data_manager(mgr)
        ctx.set_cache_model(WebKit2.CacheModel.WEB_BROWSER)
        if not ephemeral:
            try:
                ctx.set_favicon_database_directory(str(paths.CACHE / "favicons"))
            except Exception:
                pass
        ctx.register_uri_scheme("lightweb", self._on_lightweb_scheme)
        sm = ctx.get_security_manager()
        sm.register_uri_scheme_as_secure("lightweb")
        sm.register_uri_scheme_as_local("lightweb")
        ctx.connect("download-started", self._on_download_started)
        ctx.set_spell_checking_enabled(True)
        ctx.set_spell_checking_languages(["it_IT", "en_US"])
        return ctx

    def get_context(self, private):
        if not private:
            return self.context
        if self.private_context is None:
            self.private_context = self._make_context(ephemeral=True)
        return self.private_context

    def _on_lightweb_scheme(self, req):
        if req.get_path().strip("/") in ("", "index.html") and req.get_uri().startswith("lightweb://newtab"):
            data = self.newtab.html().encode()
            req.finish(Gio.MemoryInputStream.new_from_bytes(GLib.Bytes.new(data)), len(data), "text/html")
        else:
            req.finish_error(GLib.Error.new_literal(Gio.io_error_quark(), "Pagina non trovata", Gio.IOErrorEnum.NOT_FOUND))

    def _on_filters_ready(self):
        for w in self.windows:
            w.apply_content_rules()

    # ------------------------------------------------------------------ riga di comando
    def do_command_line(self, cmd):
        args = [a for a in cmd.get_arguments()[1:] if not a.startswith("-")]
        private = "--private" in cmd.get_arguments()
        if not self.windows:
            urls = args
            if not urls and self.settings["Startup"] == 1 and self.settings["LastSession"]:
                urls = list(self.settings["LastSession"])
            self.open_window(private=private, urls=urls or None)
        else:
            w = next((w for w in self.windows if not w.private), None)
            if args and w:
                for u in args:
                    w.new_tab(w.to_url(u))
                w.present()
            else:
                self.open_window(private=private, urls=args or None)
        return 0

    def open_window(self, private=False, urls=None):
        from .window import BrowserWindow
        w = BrowserWindow(self, private=private, urls=urls)
        self.windows.append(w)
        w.connect("destroy", lambda *_: self.windows.remove(w) if w in self.windows else None)
        w.present()
        return w

    def open_url(self, url):
        w = next((w for w in self.windows if not w.private), None)
        if w is None:
            self.open_window(urls=[url])
        else:
            w.new_tab(w.to_url(url))
            w.present()

    def show_settings(self, section="general", parent=None):
        from .settings_window import SettingsWindow
        if self.settings_window is None:
            self.settings_window = SettingsWindow(self)
            self.settings_window.connect("destroy", lambda *_: setattr(self, "settings_window", None))
            if parent:
                self.settings_window.set_transient_for(parent)
        self.settings_window.show_section(section)
        self.settings_window.present()

    # ------------------------------------------------------------------ impostazioni
    def apply_theme(self):
        p, _ = themes.colors(self.settings)
        Gtk.Settings.get_default().set_property("gtk-application-prefer-dark-theme", p.dark or self.settings["NightMode"])
        self.css.load_from_data(themes.css(self.settings).encode())

    def notify_settings_changed(self):
        """Le impostazioni sono cambiate (da una finestra o dalla sincronizzazione): tutto si aggiorna."""
        self.settings.save()
        self.apply_theme()
        try:
            self.context.get_website_data_manager().set_itp_enabled(bool(self.settings["StrictTracking"]))
        except Exception:
            pass
        for w in self.windows:
            w.on_settings_changed()
        self.settings_changed.emit()

    # ------------------------------------------------------------------ download
    def _on_download_started(self, _ctx, download):
        from .downloads import track
        track(self, download)


def main(argv):
    # Su alcune schede video con GPU vecchie WebKit disegna male: si può spegnere l'accelerazione.
    if os.environ.get("LIGHTWEB_NO_GPU"):
        os.environ.setdefault("WEBKIT_DISABLE_COMPOSITING_MODE", "1")
    app = LightWebApp()
    try:
        return app.run(argv)
    except KeyboardInterrupt:
        return 0
