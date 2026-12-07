"""Finestra del browser: schede nella barra del titolo, barra degli strumenti, preferiti, menu ☰, download e scudo."""
import json
import os
import subprocess

import gi

gi.require_version("JavaScriptCore", "4.1")
from gi.repository import Gdk, Gio, GLib, Gtk, JavaScriptCore, Pango, WebKit2  # noqa: E402

from . import downloads, newtab, paths, themes  # noqa: E402
from .icons import host_of, site_key  # noqa: E402

ASSETS = paths.ASSETS


def _read(name):
    try:
        return (ASSETS / name).read_text(encoding="utf-8")
    except Exception:
        return ""


COOKIE_JS, YOUTUBE_JS, NIGHT_JS = _read("cookie-reject.js"), _read("youtube.js"), _read("night.js")
SCRIPTLETS_JS = _read("scriptlets.js")
NIGHT_REMOVE_JS = "document.getElementById('__lw_night')?.remove();"
PASSWORDS_JS = _read("passwords.js")
PW_WORLD = "lightweb"  # mondo JavaScript separato: la pagina non può parlare con il gestore delle password


def is_web(url):
    return bool(url) and url.startswith(("http://", "https://"))


def label_text(s, n=60):
    s = (s or "").strip()
    return s if len(s) <= n else s[: n - 1] + "…"


def mnemonic_safe(s):
    return (s or "").replace("_", "__")


def open_path(path):
    try:
        Gio.AppInfo.launch_default_for_uri(GLib.filename_to_uri(path, None), None)
    except Exception:
        try:
            subprocess.Popen(["xdg-open", path])
        except Exception as e:
            paths.log(e)


class BrowserTab:
    """Una scheda: la pagina (WebView) e il suo "pulsante" nella barra delle schede."""

    def __init__(self, win, view=None, private=False):
        self.win = win
        self.private = private
        self.ucm = WebKit2.UserContentManager()
        if view is None:
            view = WebKit2.WebView(web_context=win.app.get_context(private), user_content_manager=self.ucm)
        else:
            self.ucm = view.get_user_content_manager()
        self.view = view
        self.pending_url = None   # scheda non ancora caricata (ripristino della sessione)
        self.filters_on = False
        self.host = ""
        self.title = "Nuova scheda"
        self.loading = False
        self.blocked_note = ""
        self.pw_pending = None    # {"origin","username","password","kind"}: da proporre nella barra delle password
        self.last_username = {}   # origin -> (nome utente, ms): accessi in due passaggi

        s = view.get_settings()
        s.set_enable_developer_extras(True)
        s.set_enable_smooth_scrolling(True)
        s.set_enable_back_forward_navigation_gestures(True)
        s.set_javascript_can_open_windows_automatically(False)
        s.set_enable_media_stream(True)
        s.set_enable_encrypted_media(True)
        s.set_media_playback_requires_user_gesture(False)
        # Sfondo del colore del tema mentre la pagina nasce (niente lampi bianchi)
        rgba = Gdk.RGBA()
        rgba.parse(themes.page_loading_color(win.app.settings))
        view.set_background_color(rgba)

        # --- pulsante della scheda
        self.button = Gtk.EventBox()
        self.button.get_style_context().add_class("lw-tab")
        box = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=7)
        self.icon = Gtk.Image.new_from_icon_name("text-x-generic-symbolic", Gtk.IconSize.MENU)
        self.icon.set_pixel_size(16)
        self.spinner = Gtk.Spinner()
        self.label = Gtk.Label(label=self.title, xalign=0)
        self.label.set_ellipsize(Pango.EllipsizeMode.END)
        self.label.set_hexpand(True)
        self.audio = Gtk.Button.new_from_icon_name("audio-volume-high-symbolic", Gtk.IconSize.MENU)
        self.audio.set_relief(Gtk.ReliefStyle.NONE)
        self.audio.set_no_show_all(True)
        self.audio.connect("clicked", lambda *_: self.view.set_is_muted(not self.view.get_is_muted()))
        close = Gtk.Button.new_from_icon_name("window-close-symbolic", Gtk.IconSize.MENU)
        close.set_relief(Gtk.ReliefStyle.NONE)
        close.set_tooltip_text("Chiudi scheda (Ctrl+W)")
        close.connect("clicked", lambda *_: win.close_tab(self))
        box.pack_start(self.icon, False, False, 0)
        box.pack_start(self.spinner, False, False, 0)
        box.pack_start(self.label, True, True, 0)
        box.pack_start(self.audio, False, False, 0)
        box.pack_start(close, False, False, 0)
        self.button.add(box)
        # Esplicito: altrimenti l'hexpand dell'etichetta risale e il Box allarga le schede
        self.button.set_hexpand(False)
        self.button.connect("button-press-event", self._on_tab_press)
        self.button.show_all()
        self.spinner.hide()
        if private:
            self.icon.set_from_icon_name("security-high-symbolic", Gtk.IconSize.MENU)

        # --- eventi della pagina
        # Una finestra aperta da una pagina (window.open) può condividere il gestore dei contenuti: una sola iscrizione.
        if not getattr(self.ucm, "_lw_registered", False):
            self.ucm._lw_registered = True
            self.ucm.register_script_message_handler("lw")
            self.ucm.connect("script-message-received::lw", self._on_message)
            self.ucm.register_script_message_handler_with_reply("lwpw", PW_WORLD)
            self.ucm.connect("script-message-with-reply-received::lwpw", self._on_pw_message)
        view.connect("load-changed", self._on_load_changed)
        view.connect("notify::title", self._on_title)
        view.connect("notify::uri", lambda *_: win.on_tab_uri(self))
        view.connect("notify::favicon", self._on_favicon)
        view.connect("notify::estimated-load-progress", lambda *_: win.on_tab_progress(self))
        view.connect("notify::is-playing-audio", self._on_audio)
        view.connect("notify::is-muted", self._on_audio)
        view.connect("decide-policy", self._on_policy)
        view.connect("create", self._on_create)
        view.connect("mouse-target-changed", self._on_hover)
        view.connect("enter-fullscreen", lambda *_: win.set_fullscreen(True) or False)
        view.connect("leave-fullscreen", lambda *_: win.set_fullscreen(False) or False)
        view.connect("close", lambda *_: win.close_tab(self))
        view.connect("permission-request", self._on_permission)
        self.apply_scripts()

    # ------------------------------------------------------------------ contenuti iniettati
    def apply_scripts(self):
        import json
        s = self.win.app.settings
        self.ucm.remove_all_scripts()
        js = []
        off = json.dumps([x.lower() for x in s["ShieldsDownSites"]])
        data = self.win.app.adblock.scriptlet_data
        if s["AdblockEnabled"] and data and SCRIPTLETS_JS:
            # per primi: devono agire prima degli script della pagina (es. spot di Netflix)
            js.append(SCRIPTLETS_JS.replace("__USER__", off).replace("__DATA__", data))
        if s["AutoRejectCookies"]:
            js.append(COOKIE_JS.replace("__OFF__", off))
        if s["AdblockEnabled"] and not s.is_shield_down("youtube.com"):
            js.append(YOUTUBE_JS)
        if s["NightMode"]:
            js.append(NIGHT_JS)
        for src in js:
            self.ucm.add_script(WebKit2.UserScript.new(src, WebKit2.UserContentInjectedFrames.ALL_FRAMES,
                                                       WebKit2.UserScriptInjectionTime.START, None, None))
        if s["PasswordAutofill"] or s["PasswordOffer"]:
            self.ucm.add_script(WebKit2.UserScript.new_for_world(PASSWORDS_JS, WebKit2.UserContentInjectedFrames.ALL_FRAMES,
                                                                 WebKit2.UserScriptInjectionTime.START, PW_WORLD, None, None))

    # ------------------------------------------------------------------ password
    def _on_pw_message(self, _ucm, value, reply):
        """Messaggi dallo script delle password (solo dal suo mondo separato): elenco, compilazione, invio di un modulo."""
        try:
            msg = json.loads(value.to_string())
            out = self._pw_handle(msg)
        except Exception as e:
            paths.log(e)
            out = None
        reply.return_value(JavaScriptCore.Value.new_from_json(value.get_context(), json.dumps(out)))
        return True

    def _pw_handle(self, msg):
        from .passwords import origin_of, site_key as pw_site
        app, s = self.win.app, self.win.app.settings
        origin = origin_of(msg.get("origin") or "")
        if not origin:
            return None
        t = msg.get("t")
        store = app.passwords
        if t == "list":
            if not s["PasswordAutofill"] or not store.ensure():
                return {"on": False}
            here = pw_site(host_of(origin))
            return {"on": True, "accounts": [
                {"id": e["Id"], "username": e["Username"], "site": pw_site(host_of(e["Origin"])),
                 "related": pw_site(host_of(e["Origin"])) != here} for e in store.matches(origin)[:12]]}
        if t == "fill":
            e = store.get(msg.get("id") or "")
            if not s["PasswordAutofill"] or not e or e not in store.matches(origin):
                return {"ok": False}  # mai la password di un altro sito
            store.record_use(e["Id"])
            return {"ok": True, "username": e["Username"], "password": e["Password"]}
        if t == "username":
            self.last_username[origin] = ((msg.get("username") or "")[:256], GLib.get_monotonic_time())
            return None
        if t == "submit":
            if self.private or not s["PasswordOffer"]:
                return None
            username = (msg.get("username") or "")[:256]
            password = msg.get("password") or ""
            if not username and origin in self.last_username:
                name, when = self.last_username[origin]
                if GLib.get_monotonic_time() - when < 10 * 60 * 1_000_000:
                    username = name
            kind = store.on_submit(origin, username, password)
            if kind:
                self.pw_pending = {"origin": origin, "username": username, "password": password, "kind": kind}
                self.win.on_tab_password(self)
            return None
        if t == "manage":
            GLib.idle_add(lambda: (app.show_settings("passwords", self.win), False)[1])
        return None

    def apply_filters(self, host=None):
        """Blocco annunci acceso o spento per questa scheda secondo il sito (scudo per sito)."""
        app = self.win.app
        host = self.host if host is None else host
        want = bool(app.settings["AdblockEnabled"]) and not app.settings.is_shield_down(host) and bool(app.adblock.filters)
        if want == self.filters_on and not getattr(self, "_filters_dirty", False):
            return
        self._filters_dirty = False
        self.ucm.remove_all_filters()
        if want:
            for f in app.adblock.filters:
                self.ucm.add_filter(f)
        self.filters_on = want

    # ------------------------------------------------------------------ eventi
    def _on_tab_press(self, _w, ev):
        if ev.button == 2:
            self.win.close_tab(self)
        elif ev.button == 1:
            self.win.activate_tab(self)
        elif ev.button == 3:
            self.win.show_tab_menu(self, ev)
        return True

    def _on_message(self, _ucm, result):
        if not newtab.is_newtab(self.view.get_uri()):
            return  # solo la pagina Nuova scheda può parlare con LightWeb
        try:
            msg = result.get_js_value().to_string()
        except Exception:
            return
        query, send_state = self.win.app.newtab.handle(msg)
        if send_state:
            self.post_newtab_state()
        if query:
            self.view.load_uri(self.win.to_url(query))

    def post_newtab_state(self):
        if newtab.is_newtab(self.view.get_uri()):
            self.view.run_javascript(f"window.__lwState&&window.__lwState({self.win.app.newtab.state_json()})", None, None, None)

    def _on_load_changed(self, view, event):
        uri = view.get_uri() or ""
        if event == WebKit2.LoadEvent.STARTED:
            self.loading = True
            self.host = host_of(uri)
            self.apply_filters()
        elif event == WebKit2.LoadEvent.COMMITTED:
            self.host = host_of(uri)
            rgba = Gdk.RGBA()
            rgba.parse(themes.page_loading_color(self.win.app.settings) if newtab.is_newtab(uri) or self.win.app.settings["NightMode"] else "#FFFFFF")
            view.set_background_color(rgba)
        elif event == WebKit2.LoadEvent.FINISHED:
            self.loading = False
            if not self.private and is_web(uri):
                self.win.app.history.add_visit(uri, view.get_title() or "")
        self.spinner.set_visible(self.loading)
        self.icon.set_visible(not self.loading)
        if self.loading:
            self.spinner.start()
        else:
            self.spinner.stop()
        self.win.on_tab_state(self)

    def _on_title(self, view, _p):
        t = view.get_title() or ""
        uri = view.get_uri() or ""
        self.title = t or (site_key(host_of(uri)) if is_web(uri) else "Nuova scheda")
        self.label.set_text(self.title)
        self.button.set_tooltip_text(self.title)
        if t and not self.private and is_web(uri):
            self.win.app.history.update_title(uri, t)
        self.win.on_tab_state(self)

    def _on_favicon(self, view, _p):
        surf = view.get_favicon()
        if surf is None:
            return
        try:
            pb = Gdk.pixbuf_get_from_surface(surf, 0, 0, surf.get_width(), surf.get_height())
        except Exception:
            return
        if pb is None:
            return
        if not self.private:
            self.win.app.icons.save_small(self.host, pb)
        self.icon.set_from_pixbuf(pb.scale_simple(16, 16, 2))

    def _on_audio(self, *_):
        playing, muted = self.view.get_property("is-playing-audio"), self.view.get_is_muted()
        self.audio.set_visible(playing or muted)
        self.audio.set_image(Gtk.Image.new_from_icon_name("audio-volume-muted-symbolic" if muted else "audio-volume-high-symbolic",
                                                          Gtk.IconSize.MENU))
        self.audio.set_tooltip_text("Riattiva audio" if muted else "Disattiva audio")

    def _on_policy(self, view, decision, kind):
        if kind == WebKit2.PolicyDecisionType.NAVIGATION_ACTION:
            act = decision.get_navigation_action()
            req = act.get_request()
            uri = req.get_uri() if req else ""
            # Rotellina o Ctrl+clic su un link: si apre in una scheda in background
            if act.get_navigation_type() == WebKit2.NavigationType.LINK_CLICKED and \
                    (act.get_mouse_button() == 2 or act.get_modifiers() & Gdk.ModifierType.CONTROL_MASK):
                self.win.new_tab(uri, activate=False, after=self)
                decision.ignore()
                return True

        elif kind == WebKit2.PolicyDecisionType.RESPONSE:
            if not decision.is_mime_type_supported():
                decision.download()
                return True
        return False

    def _on_create(self, view, action):
        new = WebKit2.WebView(related_view=view, user_content_manager=WebKit2.UserContentManager())
        tab = self.win.new_tab(None, view=new, after=self)
        new.connect("ready-to-show", lambda *_: self.win.activate_tab(tab))
        return new

    def _on_hover(self, _view, hit, _mods):
        self.win.show_status(hit.get_link_uri() if hit.context_is_link() else "")

    def _on_permission(self, _view, req):
        # Notifiche, posizione, microfono e webcam: si chiede all'utente
        what = {WebKit2.GeolocationPermissionRequest: "conoscere la tua posizione",
                WebKit2.NotificationPermissionRequest: "mostrare notifiche",
                WebKit2.UserMediaPermissionRequest: "usare microfono o webcam"}
        text = next((v for k, v in what.items() if isinstance(req, k)), None)
        if text is None:
            req.deny()
            return True
        dlg = Gtk.MessageDialog(transient_for=self.win, modal=True, message_type=Gtk.MessageType.QUESTION,
                                buttons=Gtk.ButtonsType.NONE, text=f"{site_key(self.host) or 'Questo sito'} vuole {text}.")
        dlg.add_buttons("Blocca", Gtk.ResponseType.NO, "Consenti", Gtk.ResponseType.YES)
        r = dlg.run()
        dlg.destroy()
        req.allow() if r == Gtk.ResponseType.YES else req.deny()
        return True

    def current_url(self):
        return self.pending_url or self.view.get_uri() or ""


class BrowserWindow(Gtk.ApplicationWindow):
    def __init__(self, app, private=False, urls=None):
        super().__init__(application=app)
        self.app = app
        self.private = private
        self.tabs = []
        self.active = None
        self.closed = []
        self._fullscreen = False
        s = app.settings
        self.get_style_context().add_class("lw-window")
        if private:
            self.get_style_context().add_class("lw-private")
        self.set_default_size(s["WindowWidth"], s["WindowHeight"])
        if s["WindowMaximized"]:
            self.maximize()
        self.set_title("LightWeb – Navigazione privata" if private else "LightWeb")

        self._build_titlebar()
        root = Gtk.Box(orientation=Gtk.Orientation.VERTICAL)
        root.pack_start(self._build_toolbar(), False, False, 0)
        self.bookmarks_bar = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=2)
        self.bookmarks_bar.get_style_context().add_class("lw-bookmarks")
        root.pack_start(self.bookmarks_bar, False, False, 0)
        root.pack_start(self._build_findbar(), False, False, 0)
        root.pack_start(self._build_password_bar(), False, False, 0)
        overlay = Gtk.Overlay()
        self.stack = Gtk.Stack()
        self.stack.set_transition_type(Gtk.StackTransitionType.NONE)
        overlay.add(self.stack)
        self.status = Gtk.Label(xalign=0)
        self.status.get_style_context().add_class("lw-status")
        self.status.set_halign(Gtk.Align.START)
        self.status.set_valign(Gtk.Align.END)
        self.status.set_ellipsize(Pango.EllipsizeMode.MIDDLE)
        self.status.set_max_width_chars(90)
        self.status.set_no_show_all(True)
        overlay.add_overlay(self.status)
        overlay.set_overlay_pass_through(self.status, True)
        root.pack_start(overlay, True, True, 0)
        self.add(root)

        self._install_actions()
        self.connect("key-press-event", self._on_key)
        self.connect("delete-event", self._on_delete)
        self.connect("size-allocate", lambda *_: self._resize_tabs())
        app.bookmarks.changed.connect(self._rebuild_bookmarks)
        app.downloads.changed.connect(self._on_downloads_changed)
        app.quicklinks_changed.connect(self._on_quicklinks)
        self.connect("destroy", self._on_destroy)

        self._rebuild_bookmarks()
        self.show_all()
        self.findbar.set_reveal_child(False)
        self.apply_chrome()

        urls = urls or [self.app.settings["HomePage"]]
        for i, u in enumerate(urls):
            self.new_tab(self.to_url(u), activate=(i == 0), lazy=(i > 0))

    # ------------------------------------------------------------------ costruzione
    def _icon_button(self, icon, tip, cb=None, toggle=False):
        b = (Gtk.ToggleButton if toggle else Gtk.Button)()
        b.set_image(Gtk.Image.new_from_icon_name(icon, Gtk.IconSize.BUTTON))
        b.set_tooltip_text(tip)
        b.get_style_context().add_class("lw-icon")
        b.set_focus_on_click(False)
        if cb:
            b.connect("toggled" if toggle else "clicked", cb)
        return b

    def _on_window_state(self, _w, ev):
        maxed = bool(ev.new_window_state & Gdk.WindowState.MAXIMIZED)
        self._max_button.set_image(Gtk.Image.new_from_icon_name(
            "window-restore-symbolic" if maxed else "window-maximize-symbolic", Gtk.IconSize.BUTTON))
        self._max_button.set_tooltip_text("Ripristina" if maxed else "Ingrandisci")
        return False

    def _build_titlebar(self):
        hb = Gtk.HeaderBar()
        # Niente pulsanti di sistema: GTK3 centra il titolo togliendo il loro spazio
        # su entrambi i lati (vuoto a sinistra). Li mettiamo noi in fondo alla striscia.
        hb.set_show_close_button(False)
        hb.get_style_context().add_class("lw-titlebar")
        strip = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=2)
        self.tabbox = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=2)
        self.tabscroll = Gtk.ScrolledWindow()
        self.tabscroll.set_policy(Gtk.PolicyType.EXTERNAL, Gtk.PolicyType.NEVER)
        self.tabscroll.add(self.tabbox)
        # Larga quanto le schede (come su Windows il "+" segue l'ultima scheda);
        # _resize_tabs fissa il massimo, oltre il quale le schede si stringono.
        self.tabscroll.set_propagate_natural_width(True)
        strip.pack_start(self.tabscroll, False, False, 0)
        plus = self._icon_button("list-add-symbolic", "Nuova scheda (Ctrl+T)", lambda *_: self.new_tab(self.newtab_url(), focus=True))
        plus.set_valign(Gtk.Align.CENTER)
        plus.connect("button-press-event", self._on_plus_press)
        strip.pack_start(plus, False, False, 0)
        strip.pack_start(Gtk.Box(), True, True, 0)   # spazio libero (trascina la finestra)
        self._strip = strip
        self._strip_fixed = [plus]
        if self.private:
            badge = Gtk.Label(label="  Privata  ")
            badge.get_style_context().add_class("lw-badge")
            badge.set_valign(Gtk.Align.CENTER)
            strip.pack_start(badge, False, False, 6)
            self._strip_fixed.append(badge)
        controls = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=2)
        controls.set_valign(Gtk.Align.CENTER)
        controls.set_margin_start(8)
        for icon, tip, cb in (
                ("window-minimize-symbolic", "Riduci a icona", lambda *_: self.iconify()),
                ("window-maximize-symbolic", "Ingrandisci", lambda *_: self.unmaximize() if self.is_maximized() else self.maximize()),
                ("window-close-symbolic", "Chiudi", lambda *_: self.close())):
            b = self._icon_button(icon, tip, cb)
            b.get_style_context().add_class("titlebutton")
            if icon.startswith("window-maximize"):
                self._max_button = b
            controls.pack_start(b, False, False, 0)
        strip.pack_start(controls, False, False, 0)
        self._strip_fixed.append(controls)
        self.connect("window-state-event", self._on_window_state)
        strip.set_hexpand(True)
        hb.set_custom_title(strip)
        self.titlebar = hb
        self.set_titlebar(hb)

    def _build_toolbar(self):
        bar = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=2)
        bar.get_style_context().add_class("lw-toolbar")
        self.toolbar = bar
        self.back_btn = self._icon_button("go-previous-symbolic", "Indietro (Alt+←)", lambda *_: self.active and self.active.view.go_back())
        self.fwd_btn = self._icon_button("go-next-symbolic", "Avanti (Alt+→)", lambda *_: self.active and self.active.view.go_forward())
        self.reload_btn = self._icon_button("view-refresh-symbolic", "Ricarica (F5)", self._on_reload)
        home = self._icon_button("go-home-symbolic", "Pagina iniziale (Alt+Home)", lambda *_: self.navigate(self.app.settings["HomePage"]))
        for b in (self.back_btn, self.fwd_btn, self.reload_btn, home):
            bar.pack_start(b, False, False, 0)

        self.address = Gtk.Entry()
        self.address.get_style_context().add_class("lw-address")
        self.address.set_hexpand(True)
        self.address.set_margin_start(6)
        self.address.set_margin_end(6)
        self.address.set_icon_from_icon_name(Gtk.EntryIconPosition.SECONDARY, "non-starred-symbolic")
        self.address.set_icon_tooltip_text(Gtk.EntryIconPosition.SECONDARY, "Aggiungi ai preferiti (Ctrl+D)")
        self.address.connect("icon-press", lambda *_: self.toggle_bookmark())
        self.address.connect("activate", lambda e: self.navigate(e.get_text()))
        self.address.connect("focus-in-event", lambda e, *_: GLib.idle_add(lambda: (e.select_region(0, -1), False)[1]) and False)
        self.address.connect("changed", self._on_address_changed)
        self._suggest = Gtk.ListStore(str, str)
        comp = Gtk.EntryCompletion()
        comp.set_model(self._suggest)
        comp.set_match_func(lambda *_: True)
        comp.set_popup_set_width(True)
        comp.set_minimum_key_length(1)
        r1 = Gtk.CellRendererText()
        r1.set_property("ellipsize", Pango.EllipsizeMode.END)
        comp.pack_start(r1, True)
        comp.add_attribute(r1, "text", 1)
        r2 = Gtk.CellRendererText()
        r2.set_property("ellipsize", Pango.EllipsizeMode.MIDDLE)
        r2.set_property("foreground", "#9AA0A6")
        comp.pack_start(r2, True)
        comp.add_attribute(r2, "text", 0)
        comp.connect("match-selected", lambda c, m, it: (self.navigate(m[it][0]), True)[1])
        self.address.set_completion(comp)
        bar.pack_start(self.address, True, True, 0)

        # A destra: scudo, notturna, download, menu ☰
        self.shield_btn = Gtk.MenuButton()
        self.shield_btn.get_style_context().add_class("lw-icon")
        self.shield_btn.set_image(Gtk.Image.new_from_icon_name("security-high-symbolic", Gtk.IconSize.BUTTON))
        self.shield_btn.set_tooltip_text("Protezione")
        self.shield_btn.set_popover(self._build_shield_popover())
        self.shield_btn.connect("toggled", lambda b: b.get_active() and self._refresh_shield_popover())
        self.night_btn = self._icon_button("weather-clear-night-symbolic", "Modalità notturna (Alt+N)", lambda *_: self.toggle_night())
        self.dl_btn = Gtk.MenuButton()
        self.dl_btn.get_style_context().add_class("lw-icon")
        dl_box = Gtk.Overlay()
        dl_box.add(Gtk.Image.new_from_icon_name("folder-download-symbolic", Gtk.IconSize.BUTTON))
        self.dl_progress = Gtk.ProgressBar()
        self.dl_progress.get_style_context().add_class("lw-slim")
        self.dl_progress.set_valign(Gtk.Align.END)
        self.dl_progress.set_no_show_all(True)
        dl_box.add_overlay(self.dl_progress)
        self.dl_btn.add(dl_box)
        self.dl_btn.set_tooltip_text("Download (Ctrl+J)")
        self.dl_popover = self._build_downloads_popover()
        self.dl_btn.set_popover(self.dl_popover)
        self.dl_btn.connect("toggled", lambda b: b.get_active() and self._refresh_downloads())
        self.menu_btn = Gtk.MenuButton()
        self.menu_btn.get_style_context().add_class("lw-icon")
        self.menu_btn.set_image(Gtk.Image.new_from_icon_name("open-menu-symbolic", Gtk.IconSize.BUTTON))
        self.menu_btn.set_tooltip_text("Menu: download, preferiti, cronologia e impostazioni (Alt+F)")
        self.menu_btn.set_use_popover(True)
        self.menu_btn.connect("button-press-event", lambda *_: self._prepare_menu() or False)
        self._prepare_menu()
        for b in (self.shield_btn, self.night_btn, self.dl_btn, self.menu_btn):
            bar.pack_start(b, False, False, 0)
        return bar

    def _build_findbar(self):
        self.findbar = Gtk.Revealer()
        box = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=6)
        box.get_style_context().add_class("lw-findbar")
        self.find_entry = Gtk.SearchEntry()
        self.find_entry.set_width_chars(30)
        self.find_entry.connect("search-changed", lambda e: self._find(e.get_text()))
        self.find_entry.connect("activate", lambda *_: self._find_ctrl() and self._find_ctrl().search_next())
        self.find_count = Gtk.Label()
        prev = self._icon_button("go-up-symbolic", "Precedente (Maiusc+Invio)", lambda *_: self._find_ctrl() and self._find_ctrl().search_previous())
        nxt = self._icon_button("go-down-symbolic", "Successivo (Invio)", lambda *_: self._find_ctrl() and self._find_ctrl().search_next())
        close = self._icon_button("window-close-symbolic", "Chiudi (Esc)", lambda *_: self.hide_find())
        box.pack_start(self.find_entry, False, False, 0)
        box.pack_start(prev, False, False, 0)
        box.pack_start(nxt, False, False, 0)
        box.pack_start(self.find_count, False, False, 0)
        box.pack_end(close, False, False, 0)
        self.findbar.add(box)
        return self.findbar

    def _build_password_bar(self):
        """Barra "Salvare la password?" sopra la pagina, come negli altri browser."""
        self.pwbar = Gtk.Revealer()
        self.pwbar.set_transition_type(Gtk.RevealerTransitionType.SLIDE_DOWN)
        box = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=10)
        box.get_style_context().add_class("lw-pwbar")
        for m in ("start", "end"):
            getattr(box, f"set_margin_{m}")(12)
        box.set_margin_top(6)
        box.set_margin_bottom(6)
        box.pack_start(Gtk.Image.new_from_icon_name("dialog-password-symbolic", Gtk.IconSize.LARGE_TOOLBAR), False, False, 0)
        self.pw_label = Gtk.Label(xalign=0)
        self.pw_label.set_ellipsize(Pango.EllipsizeMode.END)
        box.pack_start(self.pw_label, False, False, 0)
        self.pw_user = Gtk.Entry(placeholder_text="Nome utente")
        self.pw_user.set_width_chars(22)
        self.pw_pass = Gtk.Entry(visibility=False)
        self.pw_pass.set_width_chars(16)
        self.pw_pass.set_icon_from_icon_name(Gtk.EntryIconPosition.SECONDARY, "view-reveal-symbolic")
        self.pw_pass.set_icon_tooltip_text(Gtk.EntryIconPosition.SECONDARY, "Mostra o nascondi la password")
        self.pw_pass.connect("icon-press", lambda e, *_: e.set_visibility(not e.get_visibility()))
        box.pack_start(self.pw_user, False, False, 0)
        box.pack_start(self.pw_pass, False, False, 0)
        close = Gtk.Button.new_from_icon_name("window-close-symbolic", Gtk.IconSize.MENU)
        close.set_relief(Gtk.ReliefStyle.NONE)
        close.set_tooltip_text("Non ora")
        close.connect("clicked", lambda *_: self._pw_answer("later"))
        box.pack_end(close, False, False, 0)
        never = Gtk.Button(label="Mai per questo sito")
        never.connect("clicked", lambda *_: self._pw_answer("never"))
        box.pack_end(never, False, False, 0)
        self.pw_save = Gtk.Button(label="Salva")
        self.pw_save.get_style_context().add_class("lw-primary")
        self.pw_save.connect("clicked", lambda *_: self._pw_answer("save"))
        box.pack_end(self.pw_save, False, False, 0)
        self.pw_never_btn = never
        self.pwbar.add(box)
        return self.pwbar

    def on_tab_password(self, tab):
        if tab is self.active:
            self.update_password_bar()

    def update_password_bar(self):
        p = self.active.pw_pending if self.active else None
        if not p:
            self.pwbar.set_reveal_child(False)
            return
        site = GLib.markup_escape_text(site_key(host_of(p["origin"])))
        upd = p["kind"] == "update"
        self.pw_label.set_markup(f"Aggiornare la password per <b>{site}</b>?" if upd else f"Salvare la password per <b>{site}</b>?")
        self.pw_user.set_text(p["username"])
        self.pw_user.set_sensitive(not upd)
        self.pw_pass.set_text(p["password"])
        self.pw_pass.set_visibility(False)
        self.pw_save.set_label("Aggiorna" if upd else "Salva")
        self.pw_never_btn.set_visible(not upd)
        self.pwbar.show_all()
        self.pw_never_btn.set_visible(not upd)
        self.pwbar.set_reveal_child(True)

    def _pw_answer(self, answer):
        tab = self.active
        p = tab.pw_pending if tab else None
        if not p:
            return
        tab.pw_pending = None
        store = self.app.passwords
        if answer == "save":
            password = self.pw_pass.get_text()
            if password:
                store.add(p["origin"], self.pw_user.get_text().strip() if p["kind"] == "save" else p["username"], password)
                self.show_status("Password salvata nel portachiavi" if store.available else "Portachiavi non disponibile: password non salvata")
                GLib.timeout_add_seconds(3, lambda: (self.show_status(""), False)[1])
        elif answer == "never":
            store.set_never(p["origin"])
        self.update_password_bar()

    def _build_downloads_popover(self):
        pop = Gtk.Popover()
        v = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=6)
        v.set_margin_top(10)
        v.set_margin_bottom(10)
        v.set_margin_start(12)
        v.set_margin_end(12)
        head = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=6)
        t = Gtk.Label(xalign=0)
        t.set_markup("<b>Download</b>")
        head.pack_start(t, True, True, 0)
        b1 = Gtk.Button(label="Apri cartella")
        b1.get_style_context().add_class("lw-flat")
        b1.connect("clicked", lambda *_: self.open_downloads_folder())
        b2 = Gtk.Button(label="Cancella elenco")
        b2.get_style_context().add_class("lw-flat")
        b2.connect("clicked", lambda *_: self.app.downloads.clear_finished())
        head.pack_end(b2, False, False, 0)
        head.pack_end(b1, False, False, 0)
        v.pack_start(head, False, False, 0)
        sw = Gtk.ScrolledWindow()
        sw.set_policy(Gtk.PolicyType.NEVER, Gtk.PolicyType.AUTOMATIC)
        sw.set_min_content_height(80)
        sw.set_max_content_height(420)
        sw.set_propagate_natural_height(True)
        sw.set_min_content_width(360)
        self.dl_list = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=4)
        sw.add(self.dl_list)
        v.pack_start(sw, True, True, 0)
        v.show_all()
        pop.add(v)
        return pop

    def _build_shield_popover(self):
        pop = Gtk.Popover()
        v = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=8)
        for m in ("top", "bottom", "start", "end"):
            getattr(v, f"set_margin_{m}")(12)
        self.shield_site = Gtk.Label(xalign=0)
        self.shield_switch = Gtk.Switch()
        self.shield_switch.connect("notify::active", self._on_shield_switch)
        row = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=12)
        lab = Gtk.Label(label="Protezione su questo sito", xalign=0)
        row.pack_start(lab, True, True, 0)
        row.pack_end(self.shield_switch, False, False, 0)
        self.shield_info = Gtk.Label(xalign=0)
        self.shield_info.get_style_context().add_class("lw-dim")
        self.shield_info.set_line_wrap(True)
        self.shield_info.set_max_width_chars(42)
        more = Gtk.Button(label="Impostazioni protezione")
        more.get_style_context().add_class("lw-flat")
        more.connect("clicked", lambda *_: (pop.popdown(), self.app.show_settings("shields", self)))
        for w in (self.shield_site, row, self.shield_info, more):
            v.pack_start(w, False, False, 0)
        v.show_all()
        pop.add(v)
        return pop

    # ------------------------------------------------------------------ azioni (menu ☰)
    def _install_actions(self):
        def add(name, cb, ptype=None):
            a = Gio.SimpleAction.new(name, GLib.VariantType.new(ptype) if ptype else None)
            a.connect("activate", lambda _a, p: cb(p.get_string() if p is not None else None))
            self.add_action(a)
        add("open-url", lambda u: self.navigate(u), "s")
        add("open-file", lambda p: open_path(p), "s")
        add("settings", lambda sec: self.app.show_settings(sec, self), "s")
        add("downloads", lambda _: self.dl_btn.set_active(True))
        add("downloads-folder", lambda _: self.open_downloads_folder())
        add("bookmark-toggle", lambda _: self.toggle_bookmark())
        add("reopen-tab", lambda _: self.reopen_closed())
        add("passwords", lambda _: self.app.show_settings("passwords", self))

    def _prepare_menu(self):
        """Il menu si ricostruisce a ogni apertura: dentro ci sono gli ultimi download e siti visitati."""
        m = Gio.Menu()
        top = Gio.Menu()

        # Download
        dl = Gio.Menu()
        items = sorted(self.app.downloads.items, key=lambda d: -d.get("started", 0))[:8]
        if not items:
            dl.append("Nessun download", "win.none")
        for d in items:
            name = mnemonic_safe(os.path.basename(d.get("path", "")) or "download")
            st = d.get("state")
            if st == "in-progress":
                t = d.get("total") or 0
                name += f"  ({int(d.get('received', 0) * 100 / t)}%)" if t else "  (in corso)"
            elif st == "failed":
                name += "  (non riuscito)"
            ok = st == "completed" and os.path.exists(d.get("path", ""))
            dl.append_item(Gio.MenuItem.new(name, Gio.Action.print_detailed_name("win.open-file", GLib.Variant("s", d["path"])) if ok else "win.none"))
        dl2 = Gio.Menu()
        dl2.append("Mostra tutti i download", "win.downloads")
        dl2.append("Apri la cartella dei download", "win.downloads-folder")
        dl.append_section(None, dl2)
        top.append_submenu("Download", dl)

        # Preferiti
        bm = Gio.Menu()
        acts = Gio.Menu()
        url = self.active.current_url() if self.active else ""
        starred = is_web(url) and self.app.bookmarks.contains(url)
        acts.append("Rimuovi questa pagina dai preferiti" if starred else "Aggiungi questa pagina ai preferiti",
                    "win.bookmark-toggle" if is_web(url) else "win.none")
        acts.append("Gestisci i preferiti", "win.settings::bookmarks")
        bm.append_section(None, acts)
        items_menu = Gio.Menu()
        self._fill_bookmarks_menu(items_menu, self.app.bookmarks.bar)
        if self.app.bookmarks.other.get("Children"):
            sub = Gio.Menu()
            self._fill_bookmarks_menu(sub, self.app.bookmarks.other)
            items_menu.append_submenu("Altri preferiti", sub)
        bm.append_section(None, items_menu)
        top.append_submenu("Preferiti", bm)

        # Cronologia
        hi = Gio.Menu()
        recent = self.app.history.recent("", 12)
        if not recent:
            hi.append("Cronologia vuota", "win.none")
        for u, title, *_ in recent:
            hi.append_item(Gio.MenuItem.new(mnemonic_safe(label_text(title or u)),
                                            Gio.Action.print_detailed_name("win.open-url", GLib.Variant("s", u))))
        hi2 = Gio.Menu()
        hi2.append("Mostra tutta la cronologia", "win.settings::history")
        if self.closed:
            hi2.append("Riapri la scheda chiusa", "win.reopen-tab")
        hi.append_section(None, hi2)
        top.append_submenu("Cronologia", hi)

        top.append("Password", "win.passwords")

        m.append_section(None, top)
        last = Gio.Menu()
        last.append("Impostazioni", "win.settings::general")  # sempre l'ultima voce
        m.append_section(None, last)
        self.menu_btn.set_menu_model(m)

    def _fill_bookmarks_menu(self, menu, folder, depth=0):
        children = folder.get("Children") or []
        if not children:
            menu.append("(cartella vuota)", "win.none")
        for c in children[:80]:
            title = mnemonic_safe(label_text(c.get("Title") or c.get("Url") or ""))
            if c.get("Url") is None:
                sub = Gio.Menu()
                if depth < 6:
                    self._fill_bookmarks_menu(sub, c, depth + 1)
                menu.append_submenu(title or "Cartella", sub)
            else:
                menu.append_item(Gio.MenuItem.new(title, Gio.Action.print_detailed_name("win.open-url", GLib.Variant("s", c["Url"]))))

    def show_menu(self):
        self._prepare_menu()
        self.menu_btn.set_active(True)

    # ------------------------------------------------------------------ schede
    def newtab_url(self):
        return newtab.URL if self.app.settings["NewTabShortcuts"] else self.app.settings["HomePage"]


    def new_tab(self, url, activate=True, after=None, view=None, lazy=False, focus=False):
        tab = BrowserTab(self, view=view, private=self.private)
        idx = self.tabs.index(after) + 1 if after in self.tabs else len(self.tabs)
        self.tabs.insert(idx, tab)
        self.tabbox.pack_start(tab.button, False, False, 0)
        self.tabbox.reorder_child(tab.button, idx)
        self.stack.add(tab.view)
        tab.view.show()
        if lazy and url:
            tab.pending_url = url
            tab.title = site_key(host_of(url)) or "Scheda"
            tab.label.set_text(tab.title)
            pb = self.app.icons.small(host_of(url))
            if pb:
                tab.icon.set_from_pixbuf(pb)
        elif url:
            tab.apply_filters(host_of(url))
            tab.view.load_uri(url)
        if activate or self.active is None:
            self.activate_tab(tab)
        self._resize_tabs()
        if focus:
            GLib.idle_add(lambda: (self.address.grab_focus(), False)[1])
        return tab

    def activate_tab(self, tab):
        if tab not in self.tabs:
            return
        self.active = tab
        for t in self.tabs:
            ctx = t.button.get_style_context()
            (ctx.add_class if t is tab else ctx.remove_class)("active")
        self.stack.set_visible_child(tab.view)
        self.update_password_bar()
        if tab.pending_url:
            url, tab.pending_url = tab.pending_url, None
            tab.apply_filters(host_of(url))
            tab.view.load_uri(url)
        self.update_ui()
        if newtab.is_newtab(tab.view.get_uri()):
            GLib.idle_add(lambda: (self.address.grab_focus(), False)[1])
        else:
            tab.view.grab_focus()
        GLib.idle_add(self._scroll_to_active)

    def _scroll_to_active(self):
        if self.active:
            a = self.active.button.get_allocation()
            adj = self.tabscroll.get_hadjustment()
            if a.x < adj.get_value():
                adj.set_value(a.x)
            elif a.x + a.width > adj.get_value() + adj.get_page_size():
                adj.set_value(a.x + a.width - adj.get_page_size())
        return False

    def close_tab(self, tab):
        if tab not in self.tabs:
            return
        i = self.tabs.index(tab)
        url = tab.current_url()
        if url and not self.private:
            self.closed.append(url)
        self.tabs.remove(tab)
        self.tabbox.remove(tab.button)
        self.stack.remove(tab.view)
        tab.view.destroy()
        if not self.tabs:
            self.close()
            return
        if tab is self.active:
            self.activate_tab(self.tabs[min(i, len(self.tabs) - 1)])
        self._resize_tabs()

    def reopen_closed(self):
        if self.closed:
            self.new_tab(self.closed.pop())

    def _resize_tabs(self):
        n = len(self.tabs)
        if not n:
            return
        strip_w = self._strip.get_allocated_width()
        if strip_w <= 1:
            strip_w = self.get_allocated_width()
        fixed = sum(c.get_allocated_width() for c in self._strip_fixed)
        # spaziature/margini della striscia + un minimo di area libera per trascinare la finestra
        avail = max(200, strip_w - fixed - 60)
        w = int(max(90, min(230, avail / n - 2)))
        for t in self.tabs:
            if t.button.get_size_request()[0] != w:
                t.button.set_size_request(w, -1)
        maxw = int(min(avail, n * (w + 2)))
        if self.tabscroll.get_max_content_width() != maxw:
            self.tabscroll.set_max_content_width(maxw)

    def show_tab_menu(self, tab, ev):
        menu = Gtk.Menu()

        def item(label, cb, sensitive=True):
            mi = Gtk.MenuItem(label=label)
            mi.connect("activate", lambda *_: cb())
            mi.set_sensitive(sensitive)
            menu.append(mi)
        item("Riattiva audio della scheda" if tab.view.get_is_muted() else "Disattiva audio della scheda",
             lambda: tab.view.set_is_muted(not tab.view.get_is_muted()))
        item("Ricarica", lambda: self.activate_tab(tab) if tab.pending_url else tab.view.reload())
        item("Duplica", lambda: self.new_tab(tab.current_url(), after=tab) if tab.current_url() else None)
        menu.append(Gtk.SeparatorMenuItem())
        item("Chiudi scheda", lambda: self.close_tab(tab))
        item("Chiudi le altre schede", lambda: [self.close_tab(t) for t in list(self.tabs) if t is not tab], len(self.tabs) > 1)
        menu.show_all()
        menu.popup_at_pointer(ev)

    def _on_plus_press(self, _w, ev):
        if ev.button != 3:
            return False
        menu = Gtk.Menu()
        for label, cb in (("Nuova scheda", lambda: self.new_tab(self.newtab_url(), focus=True)),
                          ("Nuova finestra", lambda: self.app.open_window()),
                          ("Nuova finestra privata", lambda: self.app.open_window(private=True))):
            mi = Gtk.MenuItem(label=label)
            mi.connect("activate", lambda _m, c=cb: c())
            menu.append(mi)
        menu.show_all()
        menu.popup_at_pointer(ev)
        return True

    # ------------------------------------------------------------------ navigazione
    def to_url(self, text):
        text = (text or "").strip()
        if not text:
            return self.newtab_url()
        if text.startswith(("http://", "https://", "file://", "about:", "lightweb://", "view-source:", "data:")):
            return text
        if " " not in text and ("." in text or text.startswith("localhost")):
            return "https://" + text
        return self.app.settings.search_url(text)

    def navigate(self, text):
        url = self.to_url(text)
        if self.active is None:
            self.new_tab(url)
            return
        self.active.pending_url = None
        self.active.apply_filters(host_of(url))
        self.active.view.load_uri(url)
        self.active.view.grab_focus()

    def _on_reload(self, *_):
        t = self.active
        if not t:
            return
        if t.loading:
            t.view.stop_loading()
        elif t.pending_url:
            self.activate_tab(t)
        else:
            t.view.reload()

    def _on_address_changed(self, entry):
        if not entry.has_focus():
            return
        text = entry.get_text().strip()
        self._suggest.clear()
        if len(text) < 1:
            return
        seen = set()
        for n, _p, _path in self.app.bookmarks.walk():
            u = n.get("Url")
            if u and (text.lower() in u.lower() or text.lower() in (n.get("Title") or "").lower()) and u not in seen:
                seen.add(u)
                self._suggest.append([u, "★ " + (n.get("Title") or u)])
                if len(seen) >= 3:
                    break
        for u, title, *_ in self.app.history.search(text, 8):
            if u not in seen and not newtab.is_newtab(u):
                seen.add(u)
                self._suggest.append([u, title or u])

    # ------------------------------------------------------------------ aggiornamento interfaccia
    def on_tab_state(self, tab):
        if tab is self.active:
            self.update_ui()

    def on_tab_uri(self, tab):
        if tab is self.active:
            self.update_ui()

    def on_tab_progress(self, tab):
        if tab is self.active:
            p = tab.view.get_estimated_load_progress()
            self.address.set_progress_fraction(0 if p >= 1.0 or not tab.loading else p)

    def update_ui(self):
        t = self.active
        if not t:
            return
        url = t.current_url()
        if not self.address.has_focus():
            self.address.set_text("" if newtab.is_newtab(url) or url == "about:blank" else url)
        self.address.set_placeholder_text(f"Cerca con {self.app.settings.search_name()} o inserisci un indirizzo")
        self.back_btn.set_sensitive(t.view.can_go_back())
        self.fwd_btn.set_sensitive(t.view.can_go_forward())
        self.reload_btn.set_image(Gtk.Image.new_from_icon_name("process-stop-symbolic" if t.loading else "view-refresh-symbolic",
                                                               Gtk.IconSize.BUTTON))
        self.reload_btn.set_tooltip_text("Interrompi (Esc)" if t.loading else "Ricarica (F5)")
        starred = is_web(url) and self.app.bookmarks.contains(url)
        self.address.set_icon_from_icon_name(Gtk.EntryIconPosition.SECONDARY,
                                             ("starred-symbolic" if starred else "non-starred-symbolic") if is_web(url) else None)
        self.address.set_progress_fraction(0 if not t.loading else max(0.05, t.view.get_estimated_load_progress()))
        title = t.title if t.title else "LightWeb"
        self.set_title(f"{title} – LightWeb" + (" (privata)" if self.private else ""))
        self.update_shield()

    def update_shield(self):
        t = self.active
        s = self.app.settings
        down = t is None or not s["AdblockEnabled"] or s.is_shield_down(t.host)
        ctx = self.shield_btn.get_style_context()
        (ctx.remove_class if down else ctx.add_class)("on")
        self.shield_btn.get_image().set_from_icon_name("security-low-symbolic" if down else "security-high-symbolic", Gtk.IconSize.BUTTON)

    def _refresh_shield_popover(self):
        t = self.active
        s = self.app.settings
        host = t.host if t else ""
        self.shield_site.set_markup(f"<b>{GLib.markup_escape_text(site_key(host) or 'Nessun sito')}</b>")
        self._shield_updating = True
        self.shield_switch.set_active(bool(host) and not s.is_shield_down(host))
        self.shield_switch.set_sensitive(bool(host) and bool(s["AdblockEnabled"]))
        self._shield_updating = False
        info = ("Blocco annunci spento in tutte le pagine." if not s["AdblockEnabled"] else
                f"Annunci e tracker bloccati dal motore della pagina: {self.app.adblock.status}.")
        self.shield_info.set_text(info)

    def _on_shield_switch(self, sw, _p):
        if getattr(self, "_shield_updating", False) or not self.active or not self.active.host:
            return
        self.app.settings.set_shield(self.active.host, sw.get_active())
        self.app.notify_settings_changed()
        self.active.view.reload()

    def show_status(self, text):
        if text:
            self.status.set_text(text)
            self.status.show()
        else:
            self.status.hide()

    def apply_chrome(self):
        s = self.app.settings
        bar = s["ShowBookmarksBar"] and not self._fullscreen
        self.bookmarks_bar.set_visible(bar)
        ctx = self.toolbar.get_style_context()
        (ctx.remove_class if bar else ctx.add_class)("nobar")
        ctx = self.night_btn.get_style_context()
        (ctx.add_class if s["NightMode"] else ctx.remove_class)("on")
        self.night_btn.set_tooltip_text(("Disattiva" if s["NightMode"] else "Attiva") + " la modalità notturna (Alt+N)")

    def on_settings_changed(self):
        self.apply_chrome()
        for t in self.tabs:
            t._filters_dirty = True
            t.apply_filters()
            t.apply_scripts()
            t.post_newtab_state()
        self.update_ui()

    def apply_content_rules(self):
        for t in self.tabs:
            t._filters_dirty = True
            t.apply_filters()
            t.apply_scripts()   # nuove liste: nuovi scriptlet
        self.update_shield()

    def _on_quicklinks(self):
        for t in self.tabs:
            t.post_newtab_state()

    def toggle_night(self):
        s = self.app.settings
        s["NightMode"] = not s["NightMode"]
        self.app.notify_settings_changed()
        for w in self.app.windows:
            for t in w.tabs:
                if is_web(t.view.get_uri()):
                    t.view.run_javascript(NIGHT_JS if s["NightMode"] else NIGHT_REMOVE_JS, None, None, None)

    def set_fullscreen(self, on):
        self._fullscreen = on
        self.toolbar.set_visible(not on)
        self.apply_chrome()
        (self.fullscreen if on else self.unfullscreen)()

    # ------------------------------------------------------------------ preferiti
    def toggle_bookmark(self):
        t = self.active
        if not t:
            return
        url = t.current_url()
        if not is_web(url):
            return
        if self.app.bookmarks.contains(url):
            self.app.bookmarks.remove_url(url)
        else:
            self.app.bookmarks.add(t.title or url, url)
        self.update_ui()

    def _rebuild_bookmarks(self):
        for c in self.bookmarks_bar.get_children():
            self.bookmarks_bar.remove(c)
        for n in self.app.bookmarks.bar.get("Children") or []:
            self.bookmarks_bar.pack_start(self._bookmark_button(n), False, False, 0)
        if self.app.bookmarks.other.get("Children"):
            other = Gtk.MenuButton(label="Altri preferiti")
            m = Gio.Menu()
            self._fill_bookmarks_menu(m, self.app.bookmarks.other)
            other.set_menu_model(m)
            self.bookmarks_bar.pack_end(other, False, False, 0)
        if not self.app.bookmarks.bar.get("Children"):
            hint = Gtk.Label(label="I preferiti che aggiungi con la stella (Ctrl+D) compaiono qui.", xalign=0)
            hint.get_style_context().add_class("lw-dim")
            hint.set_margin_start(6)
            self.bookmarks_bar.pack_start(hint, False, False, 0)
        self.bookmarks_bar.show_all()
        self.apply_chrome()
        if self.active:
            self.update_ui()

    def _bookmark_button(self, n):
        title = label_text(n.get("Title") or site_key(host_of(n.get("Url") or "")) or n.get("Url") or "", 28)
        if n.get("Url") is None:
            b = Gtk.MenuButton()
            m = Gio.Menu()
            self._fill_bookmarks_menu(m, n)
            b.set_menu_model(m)
            box = Gtk.Box(spacing=6)
            box.pack_start(Gtk.Image.new_from_icon_name("folder-symbolic", Gtk.IconSize.MENU), False, False, 0)
            box.pack_start(Gtk.Label(label=title), False, False, 0)
            b.add(box)
            return b
        b = Gtk.Button()
        box = Gtk.Box(spacing=6)
        pb = self.app.icons.small(host_of(n["Url"]))
        box.pack_start(Gtk.Image.new_from_pixbuf(pb) if pb else Gtk.Image.new_from_icon_name("web-browser-symbolic", Gtk.IconSize.MENU),
                       False, False, 0)
        box.pack_start(Gtk.Label(label=title), False, False, 0)
        b.add(box)
        b.set_tooltip_text(n["Url"])
        url = n["Url"]
        b.connect("clicked", lambda *_: self.navigate(url))
        b.connect("button-press-event", lambda _b, ev: (self.new_tab(url, activate=False), True)[1] if ev.button == 2 else False)
        return b

    # ------------------------------------------------------------------ download
    def open_downloads_folder(self):
        d = self.app.settings["DownloadDir"]
        os.makedirs(d, exist_ok=True)
        open_path(d)

    def _on_downloads_changed(self):
        active = [d for d in self.app.downloads.items if d.get("state") == "in-progress"]
        if active:
            tot = sum(d.get("total") or 0 for d in active)
            rec = sum(d.get("received") or 0 for d in active)
            self.dl_progress.set_fraction(rec / tot if tot else 0.1)
            self.dl_progress.show()
        else:
            self.dl_progress.hide()
        if self.dl_popover.get_visible():
            self._refresh_downloads()
        if any(d.get("state") == "in-progress" and d.get("received", 0) == 0 for d in active) and not self.dl_popover.get_visible() and self.is_active():
            self.dl_btn.set_active(True)  # un download appena partito: si mostra il pannello

    def _refresh_downloads(self):
        for c in self.dl_list.get_children():
            self.dl_list.remove(c)
        items = sorted(self.app.downloads.items, key=lambda d: -d.get("started", 0))
        if not items:
            lab = Gtk.Label(label="Nessun download")
            lab.get_style_context().add_class("lw-dim")
            self.dl_list.pack_start(lab, False, False, 12)
        for d in items[:50]:
            row = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=8)
            ev = Gtk.EventBox()
            col = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=2)
            name = Gtk.Label(label=os.path.basename(d.get("path", "")) or "download", xalign=0)
            name.set_ellipsize(Pango.EllipsizeMode.MIDDLE)
            name.set_max_width_chars(40)
            st = Gtk.Label(label=downloads.status_text(d), xalign=0)
            st.get_style_context().add_class("lw-dim")
            col.pack_start(name, False, False, 0)
            col.pack_start(st, False, False, 0)
            if d.get("state") == "in-progress":
                pb = Gtk.ProgressBar()
                pb.get_style_context().add_class("lw-slim")
                pb.set_fraction((d.get("received", 0) / d["total"]) if d.get("total") else 0)
                col.pack_start(pb, False, False, 2)
            ev.add(col)
            path = d.get("path", "")
            ev.connect("button-press-event", lambda *_a, p=path: open_path(p) if os.path.exists(p) else None)
            row.pack_start(ev, True, True, 0)
            if d.get("state") == "in-progress" and d.get("op"):
                c = self._icon_button("process-stop-symbolic", "Annulla", lambda *_a, op=d["op"]: op.cancel())
                row.pack_end(c, False, False, 0)
            elif os.path.exists(path):
                f = self._icon_button("folder-open-symbolic", "Mostra nella cartella",
                                      lambda *_a, p=path: open_path(os.path.dirname(p)))
                row.pack_end(f, False, False, 0)
            self.dl_list.pack_start(row, False, False, 0)
        self.dl_list.show_all()

    # ------------------------------------------------------------------ cerca nella pagina
    def _find_ctrl(self):
        return self.active.view.get_find_controller() if self.active else None

    def show_find(self):
        self.findbar.set_reveal_child(True)
        self.find_entry.grab_focus()
        self.find_entry.select_region(0, -1)
        fc = self._find_ctrl()
        if fc and not getattr(fc, "_lw", False):
            fc._lw = True
            fc.connect("counted-matches", lambda _f, n: self.find_count.set_text(f"{n} risultati" if n else "Nessun risultato"))
            fc.connect("failed-to-find-text", lambda *_: self.find_count.set_text("Nessun risultato"))

    def hide_find(self):
        self.findbar.set_reveal_child(False)
        fc = self._find_ctrl()
        if fc:
            fc.search_finish()
        if self.active:
            self.active.view.grab_focus()

    def _find(self, text):
        fc = self._find_ctrl()
        if not fc:
            return
        if not text:
            fc.search_finish()
            self.find_count.set_text("")
            return
        opts = WebKit2.FindOptions.CASE_INSENSITIVE | WebKit2.FindOptions.WRAP_AROUND
        fc.count_matches(text, opts, 1000)
        fc.search(text, opts, 1000)

    # ------------------------------------------------------------------ tastiera
    def _on_key(self, _w, ev):
        k = Gdk.keyval_to_lower(ev.keyval)
        ctrl = bool(ev.state & Gdk.ModifierType.CONTROL_MASK)
        shift = bool(ev.state & Gdk.ModifierType.SHIFT_MASK)
        alt = bool(ev.state & Gdk.ModifierType.MOD1_MASK)
        t = self.active
        K = Gdk
        if ctrl and shift and k == K.KEY_t:
            self.reopen_closed()
        elif ctrl and shift and k == K.KEY_n:
            self.app.open_window(private=True)
        elif ctrl and shift and k == K.KEY_b:
            self.app.settings["ShowBookmarksBar"] = not self.app.settings["ShowBookmarksBar"]
            self.app.notify_settings_changed()
        elif ctrl and shift and k == K.KEY_Delete:
            self.app.show_settings("privacy", self)
        elif ctrl and k == K.KEY_t:
            self.new_tab(self.newtab_url(), focus=True)
        elif ctrl and k == K.KEY_n:
            self.app.open_window()
        elif ctrl and k == K.KEY_w:
            if t:
                self.close_tab(t)
        elif ctrl and k == K.KEY_d:
            self.toggle_bookmark()
        elif ctrl and k == K.KEY_h:
            self.app.show_settings("history", self)
        elif ctrl and k == K.KEY_j:
            self.dl_btn.set_active(True)
        elif ctrl and k == K.KEY_f:
            self.show_find()
        elif (ctrl and k == K.KEY_l) or (alt and k == K.KEY_d) or k == K.KEY_F6:
            self.address.grab_focus()
            self.address.select_region(0, -1)
        elif k == K.KEY_F5 or (ctrl and k == K.KEY_r):
            if t:
                t.view.reload_bypass_cache() if (ctrl and shift) else t.view.reload()
        elif k == K.KEY_Escape:
            if self.findbar.get_reveal_child():
                self.hide_find()
            elif t and t.loading:
                t.view.stop_loading()
            else:
                return False
        elif alt and k == K.KEY_Left:
            if t:
                t.view.go_back()
        elif alt and k == K.KEY_Right:
            if t:
                t.view.go_forward()
        elif alt and k == K.KEY_Home:
            self.navigate(self.app.settings["HomePage"])
        elif alt and k == K.KEY_n:
            self.toggle_night()
        elif alt and k == K.KEY_f:
            self.show_menu()
        elif ctrl and k in (K.KEY_Tab, K.KEY_ISO_Left_Tab, K.KEY_Page_Down, K.KEY_Page_Up) and t and len(self.tabs) > 1:
            back = shift or k == K.KEY_Page_Up or k == K.KEY_ISO_Left_Tab
            i = self.tabs.index(t)
            self.activate_tab(self.tabs[(i + (-1 if back else 1)) % len(self.tabs)])
        elif ctrl and K.KEY_1 <= k <= K.KEY_9 and self.tabs:
            n = k - K.KEY_1
            self.activate_tab(self.tabs[-1] if n == 8 else self.tabs[min(n, len(self.tabs) - 1)])
        elif ctrl and k in (K.KEY_plus, K.KEY_equal, K.KEY_KP_Add) and t:
            t.view.set_zoom_level(min(5.0, t.view.get_zoom_level() + 0.1))
        elif ctrl and k in (K.KEY_minus, K.KEY_KP_Subtract) and t:
            t.view.set_zoom_level(max(0.25, t.view.get_zoom_level() - 0.1))
        elif ctrl and k in (K.KEY_0, K.KEY_KP_0) and t:
            t.view.set_zoom_level(1.0)
        elif ctrl and k == K.KEY_m and t:
            t.view.set_is_muted(not t.view.get_is_muted())
        elif ctrl and k == K.KEY_p and t:
            WebKit2.PrintOperation.new(t.view).run_dialog(self)
        elif k == K.KEY_F11:
            self.set_fullscreen(not self._fullscreen)
        elif k == K.KEY_F12 and t:
            t.view.get_inspector().show()
        else:
            return False
        return True

    # ------------------------------------------------------------------ chiusura
    def _on_delete(self, *_):
        s = self.app.settings
        if not self.private:
            urls = [u for u in (t.current_url() for t in self.tabs) if u and not newtab.is_newtab(u)]
            s["LastSession"] = urls
            maximized = self.is_maximized()
            s["WindowMaximized"] = maximized
            if not maximized:
                w, h = self.get_size()
                s["WindowWidth"], s["WindowHeight"] = w, h
            s.save()
        return False

    def _on_destroy(self, *_):
        self.app.bookmarks.changed.disconnect(self._rebuild_bookmarks)
        self.app.downloads.changed.disconnect(self._on_downloads_changed)
        self.app.quicklinks_changed.disconnect(self._on_quicklinks)
