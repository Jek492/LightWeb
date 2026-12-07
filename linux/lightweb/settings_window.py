"""Impostazioni: stesse sezioni della versione Windows."""
import os
import time
import uuid

from gi.repository import Gdk, GLib, Gtk, Pango, WebKit2

from . import VERSION, themes
from .settings import SEARCH_ENGINES


def _rgba(h):
    c = Gdk.RGBA()
    c.parse(h)
    return c


def _hex(rgba):
    return "#%02X%02X%02X" % (int(rgba.red * 255), int(rgba.green * 255), int(rgba.blue * 255))


class SettingsWindow(Gtk.Window):
    SECTIONS = [("general", "Generale"), ("appearance", "Aspetto"), ("search", "Motore di ricerca"),
                ("shields", "Protezione"), ("downloads", "Download"), ("bookmarks", "Preferiti"),
                ("history", "Cronologia"), ("passwords", "Password"), ("sync", "Sincronizzazione"), ("privacy", "Privacy e dati"),
                ("about", "Informazioni")]

    def __init__(self, app):
        super().__init__(title="Impostazioni – LightWeb")
        self.app = app
        self.s = app.settings
        self._loading = False
        self.set_default_size(980, 700)
        self.get_style_context().add_class("lw-settings")
        self.stack = Gtk.Stack()
        self.stack.set_transition_type(Gtk.StackTransitionType.CROSSFADE)
        side = Gtk.StackSidebar()
        side.set_stack(self.stack)
        side.set_size_request(220, -1)
        box = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL)
        box.pack_start(side, False, False, 0)
        box.pack_start(self.stack, True, True, 0)
        self.add(box)
        self.pages = {}
        for key, title in self.SECTIONS:
            sw = Gtk.ScrolledWindow()
            sw.set_policy(Gtk.PolicyType.NEVER, Gtk.PolicyType.AUTOMATIC)
            inner = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=14)
            for m in ("top", "bottom"):
                getattr(inner, f"set_margin_{m}")(28)
            inner.set_margin_start(36)
            inner.set_margin_end(36)
            t = Gtk.Label(label=title, xalign=0)
            t.get_style_context().add_class("lw-section-title")
            inner.pack_start(t, False, False, 0)
            sw.add(inner)
            self.stack.add_titled(sw, key, title)
            self.pages[key] = inner
            getattr(self, f"_build_{key}")(inner)
        self.stack.connect("notify::visible-child-name", self._on_section)
        self.app.sync.status_changed.connect(self._refresh_sync)
        self.connect("destroy", lambda *_: self.app.sync.status_changed.disconnect(self._refresh_sync))
        self.app.passwords.changed.connect(self._on_passwords_changed)
        self.connect("destroy", lambda *_: self.app.passwords.changed.disconnect(self._on_passwords_changed))
        self.show_all()

    def show_section(self, key):
        self.stack.set_visible_child_name(key)

    def _on_section(self, *_):
        name = self.stack.get_visible_child_name()
        refresh = {"bookmarks": self._refresh_bookmarks, "history": self._refresh_history, "sync": self._refresh_sync,
                   "shields": self._refresh_shields, "passwords": self._refresh_passwords}.get(name)
        if refresh:
            refresh()

    def save(self):
        self.app.notify_settings_changed()

    # ------------------------------------------------------------------ mattoni
    def card(self, parent):
        c = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=0)
        c.get_style_context().add_class("lw-card")
        parent.pack_start(c, False, False, 0)
        return c

    def sep(self, card):
        card.pack_start(Gtk.Separator(), False, False, 0)

    def text(self, title, desc=None):
        v = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=2)
        t = Gtk.Label(label=title, xalign=0)
        t.get_style_context().add_class("lw-row-title")
        t.set_line_wrap(True)
        v.pack_start(t, False, False, 0)
        if desc:
            d = Gtk.Label(label=desc, xalign=0)
            d.get_style_context().add_class("lw-row-desc")
            d.set_line_wrap(True)
            d.set_max_width_chars(80)
            v.pack_start(d, False, False, 0)
        return v

    def row(self, card, title, desc=None, widget=None):
        r = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=20)
        r.set_margin_top(12)
        r.set_margin_bottom(12)
        r.pack_start(self.text(title, desc), True, True, 0)
        if widget is not None:
            widget.set_valign(Gtk.Align.CENTER)
            r.pack_end(widget, False, False, 0)
        card.pack_start(r, False, False, 0)
        return r

    def switch(self, card, title, desc, key, after=None):
        sw = Gtk.Switch()
        sw.set_active(bool(self.s[key]))

        def changed(w, _p):
            if self._loading:
                return
            self.s[key] = w.get_active()
            self.save()
            if after:
                after()
        sw.connect("notify::active", changed)
        self.row(card, title, desc, sw)
        return sw

    def button(self, label, cb, primary=False):
        b = Gtk.Button(label=label)
        if primary:
            b.get_style_context().add_class("lw-primary")
        b.connect("clicked", lambda *_: cb())
        return b

    # ------------------------------------------------------------------ Generale
    def _build_general(self, p):
        c = self.card(p)
        home = Gtk.Entry(text=self.s["HomePage"])
        home.set_width_chars(36)

        def save_home(*_):
            v = home.get_text().strip() or "https://www.google.com"
            if "://" not in v:
                v = "https://" + v
            home.set_text(v)
            if v != self.s["HomePage"]:
                self.s["HomePage"] = v
                self.save()
            return False
        home.connect("focus-out-event", save_home)
        home.connect("activate", save_home)
        self.row(c, "Pagina iniziale", "Si apre con il pulsante Home e all'avvio.", home)
        self.sep(c)
        v = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=4)
        v.set_margin_top(12)
        v.set_margin_bottom(12)
        v.pack_start(self.text("All'avvio"), False, False, 0)
        r1 = Gtk.RadioButton.new_with_label(None, "Apri la pagina iniziale")
        r2 = Gtk.RadioButton.new_with_label_from_widget(r1, "Riprendi da dove avevi lasciato")
        (r2 if self.s["Startup"] == 1 else r1).set_active(True)
        r2.connect("toggled", lambda b: (self.s.__setitem__("Startup", 1 if b.get_active() else 0), self.save()))
        v.pack_start(r1, False, False, 0)
        v.pack_start(r2, False, False, 0)
        c.pack_start(v, False, False, 0)
        self.sep(c)
        self.switch(c, "Mostra la barra dei preferiti", "Scorciatoia da tastiera: Ctrl+Maiusc+B", "ShowBookmarksBar")
        self.sep(c)
        nt = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=4)
        nt.set_margin_top(12)
        nt.set_margin_bottom(12)
        nt.pack_start(self.text("Nuova scheda"), False, False, 0)
        a = Gtk.RadioButton.new_with_label(None, "Ricerca e scorciatoie rapide")
        b = Gtk.RadioButton.new_with_label_from_widget(a, "Pagina iniziale")
        (a if self.s["NewTabShortcuts"] else b).set_active(True)
        a.connect("toggled", lambda w: (self.s.__setitem__("NewTabShortcuts", w.get_active()), self.save()))
        nt.pack_start(a, False, False, 0)
        nt.pack_start(b, False, False, 0)
        c.pack_start(nt, False, False, 0)

        c2 = self.card(p)
        keys = Gtk.Label(xalign=0)
        keys.get_style_context().add_class("lw-row-desc")
        keys.set_line_wrap(True)
        keys.set_text("Ctrl+T nuova scheda  ·  Ctrl+W chiudi scheda  ·  Ctrl+Maiusc+T riapri scheda chiusa\n"
                      "Ctrl+N nuova finestra  ·  Ctrl+Maiusc+N finestra privata  ·  Ctrl+1…9 vai alla scheda\n"
                      "Ctrl+D preferiti  ·  Ctrl+H cronologia  ·  Ctrl+J download  ·  Ctrl+L barra indirizzi  ·  Alt+F menu\n"
                      "Ctrl+F cerca nella pagina  ·  Ctrl + / Ctrl − zoom  ·  Ctrl+P stampa  ·  F11 schermo intero  ·  F12 strumenti")
        keys.set_margin_top(12)
        keys.set_margin_bottom(12)
        c2.pack_start(self.text("Scorciatoie utili"), False, False, 8)
        c2.pack_start(keys, False, False, 0)

    # ------------------------------------------------------------------ Aspetto
    def _build_appearance(self, p):
        c = self.card(p)
        c.pack_start(self.text("Tema", "I colori di schede, barre e menu."), False, False, 10)
        self.theme_flow = Gtk.FlowBox()
        self.theme_flow.set_selection_mode(Gtk.SelectionMode.NONE)
        self.theme_flow.set_max_children_per_line(8)
        self.theme_flow.set_row_spacing(8)
        self.theme_flow.set_column_spacing(8)
        c.pack_start(self.theme_flow, False, False, 0)
        tb = Gtk.Box(spacing=8)
        tb.set_margin_top(8)
        tb.set_margin_bottom(12)
        tb.pack_start(self.button("+ Crea tema personalizzato…", lambda: self._edit_theme(None)), False, False, 0)
        self.edit_theme_btn = self.button("Modifica tema", lambda: self._edit_theme(self.s["Theme"]))
        self.del_theme_btn = self.button("Elimina tema", self._delete_theme)
        tb.pack_start(self.edit_theme_btn, False, False, 0)
        tb.pack_start(self.del_theme_btn, False, False, 0)
        c.pack_start(tb, False, False, 0)
        self.sep(c)
        c.pack_start(self.text("Colore d'accento", "Usato per pulsanti, levette, scheda attiva e scudo."), False, False, 10)
        self.accent_flow = Gtk.FlowBox()
        self.accent_flow.set_selection_mode(Gtk.SelectionMode.NONE)
        self.accent_flow.set_max_children_per_line(12)
        c.pack_start(self.accent_flow, False, False, 0)
        c.pack_start(Gtk.Box(), False, False, 6)
        self._rebuild_appearance()

        c2 = self.card(p)
        self.switch(c2, "Modalità notturna", "Chiede ai siti la versione scura; quelli che non ce l'hanno vengono scuriti "
                    "(foto e video restano normali). Si attiva anche con Alt+N.", "NightMode")

    def _swatch(self, pal, size=(120, 64)):
        da = Gtk.DrawingArea()
        da.set_size_request(*size)
        accent = themes.accent_hex(self.s["Accent"])

        def draw(_w, cr):
            def col(h):
                r, g, b = (int(h.lstrip("#")[-6:][i:i + 2], 16) / 255 for i in (0, 2, 4))
                cr.set_source_rgb(r, g, b)
            w, h = size
            col(pal.ToolbarBg)
            cr.rectangle(0, 0, w, h)
            cr.fill()
            col(pal.TitleBg)
            cr.rectangle(0, 0, w, 18)
            cr.fill()
            col(pal.FieldBg)
            cr.rectangle(10, 26, w - 20, 10)
            cr.fill()
            col(accent)
            cr.rectangle(10, 44, 44, 4)
            cr.fill()
            col(pal.Line)
            cr.set_line_width(1)
            cr.rectangle(0.5, 0.5, w - 1, h - 1)
            cr.stroke()
        da.connect("draw", draw)
        return da

    def _rebuild_appearance(self):
        self._loading = True
        for f in (self.theme_flow, self.accent_flow):
            for ch in f.get_children():
                f.remove(ch)
        group = None
        for pal in themes.PRESETS + themes.custom_palettes(self.s):
            v = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=4)
            v.pack_start(self._swatch(pal), False, False, 0)
            rb = Gtk.RadioButton.new_with_label_from_widget(group, pal.name)
            group = group or rb
            rb.set_active(self.s["Theme"] == pal.id)
            rb.connect("toggled", self._on_theme, pal.id)
            v.pack_start(rb, False, False, 0)
            if pal.id.startswith("custom-"):
                ev = Gtk.EventBox()
                ev.add(v)
                ev.set_tooltip_text("Tema personalizzato · doppio clic per modificarlo")
                ev.connect("button-press-event", lambda _e, ev_, i=pal.id: self._edit_theme(i) if ev_.type == Gdk.EventType._2BUTTON_PRESS else None)
                self.theme_flow.add(ev)
            else:
                self.theme_flow.add(v)
        is_custom = any(c.get("Id") == self.s["Theme"] for c in self.s["CustomThemes"])
        self.edit_theme_btn.set_visible(is_custom)
        self.del_theme_btn.set_visible(is_custom)
        self.edit_theme_btn.set_no_show_all(not is_custom)
        self.del_theme_btn.set_no_show_all(not is_custom)

        group = None
        accents = list(themes.ACCENTS)
        custom = self.s["Accent"] if self.s["Accent"].startswith("#") else None
        accents.append((custom or "pick", "Personalizzato…", custom or "#808080"))
        for aid, name, hx in accents:
            rb = Gtk.RadioButton.new_from_widget(group)
            group = group or rb
            box = Gtk.Box(spacing=6)
            dot = Gtk.DrawingArea()
            dot.set_size_request(16, 16)
            dot.connect("draw", lambda _w, cr, h=hx: (cr.set_source_rgb(*(int(h[i:i + 2], 16) / 255 for i in (1, 3, 5))),
                                                      cr.arc(8, 8, 8, 0, 6.2832), cr.fill()))
            box.pack_start(dot, False, False, 0)
            box.pack_start(Gtk.Label(label=name), False, False, 0)
            rb.add(box)
            rb.set_active(self.s["Accent"] == aid)
            if aid == "pick" or aid.startswith("#"):
                rb.connect("button-release-event", lambda *_: (GLib.idle_add(self._pick_accent), False)[1])
            else:
                rb.connect("toggled", self._on_accent, aid)
            self.accent_flow.add(rb)
        self.theme_flow.show_all()
        self.accent_flow.show_all()
        self._loading = False

    def _on_theme(self, rb, tid):
        if self._loading or not rb.get_active() or self.s["Theme"] == tid:
            return
        self.s["Theme"] = tid
        ct = next((c for c in self.s["CustomThemes"] if c.get("Id") == tid), None)
        if ct:
            self.s["Accent"] = ct.get("Accent", self.s["Accent"])
        self.save()
        GLib.idle_add(lambda: (self._rebuild_appearance(), False)[1])

    def _on_accent(self, rb, aid):
        if self._loading or not rb.get_active() or self.s["Accent"] == aid:
            return
        self.s["Accent"] = aid
        self.save()
        GLib.idle_add(lambda: (self._rebuild_appearance(), False)[1])

    def _pick_accent(self):
        dlg = Gtk.ColorChooserDialog(title="Colore d'accento", transient_for=self)
        dlg.set_use_alpha(False)
        dlg.set_rgba(_rgba(themes.accent_hex(self.s["Accent"])))
        if dlg.run() == Gtk.ResponseType.OK:
            hx = _hex(dlg.get_rgba())
            self.s["Accent"] = hx
            for c in self.s["CustomThemes"]:
                if c.get("Id") == self.s["Theme"]:
                    c["Accent"] = hx
            self.save()
        dlg.destroy()
        self._rebuild_appearance()
        return False

    def _edit_theme(self, tid):
        existing = next((c for c in self.s["CustomThemes"] if c.get("Id") == tid), None) if tid else None
        p, a = themes.colors(self.s)
        data = dict(existing) if existing else {"Id": "custom-" + uuid.uuid4().hex[:8], "Name": "Il mio tema",
                                                "Background": p.WindowBg, "Accent": a}
        dlg = Gtk.Dialog(title="Modifica tema" if existing else "Nuovo tema", transient_for=self, modal=True)
        dlg.get_style_context().add_class("lw-settings")
        dlg.add_buttons("Annulla", Gtk.ResponseType.CANCEL, "Salva", Gtk.ResponseType.OK)
        dlg.set_default_response(Gtk.ResponseType.OK)
        box = dlg.get_content_area()
        box.set_spacing(10)
        for m in ("top", "bottom", "start", "end"):
            getattr(box, f"set_margin_{m}")(18)
        grid = Gtk.Grid(column_spacing=14, row_spacing=12)
        name = Gtk.Entry(text=data["Name"])
        name.set_max_length(40)
        name.set_activates_default(True)
        bg = Gtk.ColorButton.new_with_rgba(_rgba(data["Background"]))
        ac = Gtk.ColorButton.new_with_rgba(_rgba(data["Accent"]))
        for btn in (bg, ac):
            btn.set_use_alpha(False)
        preview = Gtk.DrawingArea()
        preview.set_size_request(340, 90)

        def draw(_w, cr):
            pal = themes.derive("preview", "", _hex(bg.get_rgba()))
            acc = _hex(ac.get_rgba())

            def col(h):
                cr.set_source_rgb(*(int(h.lstrip("#")[-6:][i:i + 2], 16) / 255 for i in (0, 2, 4)))
            col(pal.TitleBg)
            cr.rectangle(0, 0, 340, 34)
            cr.fill()
            col(pal.ToolbarBg)
            cr.rectangle(10, 8, 120, 26)
            cr.rectangle(0, 34, 340, 56)
            cr.fill()
            col(pal.FieldBg)
            cr.rectangle(10, 48, 270, 28)
            cr.fill()
            col(acc)
            cr.arc(310, 62, 14, 0, 6.2832)
            cr.fill()
            col(pal.TextMain)
            cr.move_to(20, 26)
            cr.set_font_size(11.5)
            cr.show_text("Nuova scheda")
            col(pal.TextDim)
            cr.move_to(22, 66)
            cr.show_text("Cerca o inserisci un indirizzo")
        preview.connect("draw", draw)
        bg.connect("color-set", lambda *_: preview.queue_draw())
        ac.connect("color-set", lambda *_: preview.queue_draw())
        for i, (lab, w) in enumerate((("Nome", name), ("Colore di sfondo", bg), ("Colore d'accento", ac))):
            l = Gtk.Label(label=lab, xalign=0)
            grid.attach(l, 0, i, 1, 1)
            grid.attach(w, 1, i, 1, 1)
        hint = Gtk.Label(label="Chiaro o scuro: testi e barre si adattano da soli.", xalign=0)
        hint.get_style_context().add_class("lw-row-desc")
        box.pack_start(grid, False, False, 0)
        box.pack_start(hint, False, False, 0)
        box.pack_start(preview, False, False, 0)
        dlg.show_all()
        if dlg.run() == Gtk.ResponseType.OK:
            data["Name"] = name.get_text().strip() or "Il mio tema"
            data["Background"] = _hex(bg.get_rgba())
            data["Accent"] = _hex(ac.get_rgba())
            if existing:
                self.s["CustomThemes"] = [data if c.get("Id") == tid else c for c in self.s["CustomThemes"]]
            else:
                self.s["CustomThemes"] = self.s["CustomThemes"] + [data]
            if not existing or self.s["Theme"] == tid:
                self.s["Theme"] = data["Id"]
                self.s["Accent"] = data["Accent"]
            self.save()
        dlg.destroy()
        self._rebuild_appearance()

    def _delete_theme(self):
        ct = next((c for c in self.s["CustomThemes"] if c.get("Id") == self.s["Theme"]), None)
        if not ct:
            return
        d = Gtk.MessageDialog(transient_for=self, modal=True, message_type=Gtk.MessageType.QUESTION,
                              buttons=Gtk.ButtonsType.YES_NO, text=f"Eliminare il tema \"{ct.get('Name')}\"?")
        r = d.run()
        d.destroy()
        if r != Gtk.ResponseType.YES:
            return
        dark = themes.find(self.s, self.s["Theme"]).dark
        self.s["CustomThemes"] = [c for c in self.s["CustomThemes"] if c is not ct]
        self.s["Theme"] = "dark" if dark else "light"
        self.save()
        self._rebuild_appearance()

    # ------------------------------------------------------------------ Motore di ricerca
    def _build_search(self, p):
        c = self.card(p)
        c.pack_start(self.text("Cerca con", "Usato dalla barra degli indirizzi e dalla pagina Nuova scheda."), False, False, 10)
        group = None
        for eid, name, _url in SEARCH_ENGINES:
            rb = Gtk.RadioButton.new_with_label_from_widget(group, name)
            group = group or rb
            rb.set_active(self.s["SearchEngine"] == eid)
            rb.connect("toggled", lambda b, e=eid: b.get_active() and (self.s.__setitem__("SearchEngine", e), self.save(), self.custom_entry.set_sensitive(False)))
            c.pack_start(rb, False, False, 2)
        rc = Gtk.RadioButton.new_with_label_from_widget(group, "Personalizzato (indirizzo con %s al posto della ricerca)")
        rc.set_active(self.s["SearchEngine"] == "custom")
        c.pack_start(rc, False, False, 2)
        self.custom_entry = Gtk.Entry(text=self.s["CustomSearchUrl"], placeholder_text="https://esempio.com/cerca?q=%s")
        self.custom_entry.set_sensitive(self.s["SearchEngine"] == "custom")
        self.custom_entry.set_margin_bottom(12)

        def save_custom(*_):
            self.s["CustomSearchUrl"] = self.custom_entry.get_text().strip()
            self.save()
            return False
        self.custom_entry.connect("focus-out-event", save_custom)
        self.custom_entry.connect("activate", save_custom)
        rc.connect("toggled", lambda b: b.get_active() and (self.s.__setitem__("SearchEngine", "custom"), self.custom_entry.set_sensitive(True), self.save()))
        c.pack_start(self.custom_entry, False, False, 6)

    # ------------------------------------------------------------------ Protezione
    def _build_shields(self, p):
        c = self.card(p)
        self.switch(c, "Blocca annunci e tracker", "EasyList, EasyPrivacy ed EasyList Italia, applicate dal motore della pagina.",
                    "AdblockEnabled")
        self.sep(c)
        self.switch(c, "Nascondi gli spazi pubblicitari vuoti", "Filtri cosmetici: tolgono i riquadri rimasti vuoti.",
                    "CosmeticFiltering", after=lambda: self.app.adblock.load())
        self.sep(c)
        self.switch(c, "Rifiuta i banner dei cookie", "Preme da solo \"Rifiuta\" o \"Solo necessari\" sui banner più diffusi.",
                    "AutoRejectCookies")
        self.sep(c)
        self.switch(c, "Prevenzione del tracciamento", "Limita i cookie usati per seguirti da un sito all'altro.", "StrictTracking")
        self.sep(c)
        self.rules_label = Gtk.Label(xalign=0)
        self.rules_label.get_style_context().add_class("lw-row-desc")
        self.row(c, "Liste dei filtri", None, self.button("Aggiorna ora", lambda: (self.app.adblock.load(force_update=True),
                                                                                  self.rules_label.set_text("Aggiornamento in corso…"))))
        c.pack_start(self.rules_label, False, False, 6)

        c2 = self.card(p)
        c2.pack_start(self.text("Siti con la protezione disattivata", "Si cambia anche dal pulsante dello scudo."), False, False, 10)
        self.shield_list = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=2)
        c2.pack_start(self.shield_list, False, False, 6)
        self.app.adblock.ready.connect(self._refresh_shields)
        self.connect("destroy", lambda *_: self.app.adblock.ready.disconnect(self._refresh_shields))

    def _refresh_shields(self):
        self.rules_label.set_text(self.app.adblock.status)
        for ch in self.shield_list.get_children():
            self.shield_list.remove(ch)
        sites = self.s["ShieldsDownSites"]
        if not sites:
            l = Gtk.Label(label="Nessuno", xalign=0)
            l.get_style_context().add_class("lw-row-desc")
            self.shield_list.pack_start(l, False, False, 6)
        for site in sites:
            r = Gtk.Box(spacing=10)
            r.pack_start(Gtk.Label(label=site, xalign=0), True, True, 0)
            r.pack_end(self.button("Riattiva", lambda s=site: (self.s.set_shield(s, True), self.save(), self._refresh_shields())), False, False, 0)
            self.shield_list.pack_start(r, False, False, 4)
        self.shield_list.show_all()

    # ------------------------------------------------------------------ Download
    def _build_downloads(self, p):
        c = self.card(p)
        self.dl_label = Gtk.Label(label=self.s["DownloadDir"], xalign=0)
        self.dl_label.get_style_context().add_class("lw-row-desc")
        self.dl_label.set_ellipsize(Pango.EllipsizeMode.MIDDLE)
        r = self.row(c, "Cartella dei download", None, self.button("Cambia…", self._pick_download_dir, primary=True))
        r.get_children()[0].pack_start(self.dl_label, False, False, 0)
        self.sep(c)
        self.switch(c, "Chiedi dove salvare ogni file", None, "AskDownloadLocation")

    def _pick_download_dir(self):
        dlg = Gtk.FileChooserNative.new("Scegli la cartella dei download", self, Gtk.FileChooserAction.SELECT_FOLDER, "_Scegli", "_Annulla")
        if os.path.isdir(self.s["DownloadDir"]):
            dlg.set_current_folder(self.s["DownloadDir"])
        if dlg.run() == Gtk.ResponseType.ACCEPT:
            self.s["DownloadDir"] = dlg.get_filename()
            self.dl_label.set_text(self.s["DownloadDir"])
            self.save()

    # ------------------------------------------------------------------ Preferiti
    def _build_bookmarks(self, p):
        c = self.card(p)
        self.bm_search = Gtk.SearchEntry(placeholder_text="Cerca nei preferiti")
        self.bm_search.connect("search-changed", lambda *_: self._refresh_bookmarks())
        self.bm_search.set_margin_top(12)
        c.pack_start(self.bm_search, False, False, 0)
        self.bm_list = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=0)
        self.bm_list.set_margin_top(6)
        self.bm_list.set_margin_bottom(12)
        c.pack_start(self.bm_list, False, False, 0)

    def _refresh_bookmarks(self):
        for ch in self.bm_list.get_children():
            self.bm_list.remove(ch)
        q = self.bm_search.get_text().strip().lower()
        n = 0
        for node, parent, path in self.app.bookmarks.walk():
            url = node.get("Url")
            if url is None:
                continue
            title = node.get("Title") or url
            if q and q not in title.lower() and q not in url.lower():
                continue
            r = Gtk.Box(spacing=10)
            r.set_margin_top(4)
            r.set_margin_bottom(4)
            r.pack_start(self.text(title, f"{path}  ·  {url}"), True, True, 0)
            r.pack_end(self.button("Elimina", lambda nd=node, pr=parent: (pr["Children"].remove(nd), self.app.bookmarks.save(),
                                                                          self._refresh_bookmarks())), False, False, 0)
            r.pack_end(self.button("Apri", lambda u=url: self.app.open_url(u)), False, False, 0)
            self.bm_list.pack_start(r, False, False, 0)
            n += 1
            if n >= 500:
                break
        if n == 0:
            l = Gtk.Label(label="Nessun preferito" + (" trovato" if q else ""), xalign=0)
            l.get_style_context().add_class("lw-row-desc")
            self.bm_list.pack_start(l, False, False, 8)
        self.bm_list.show_all()

    # ------------------------------------------------------------------ Cronologia
    def _build_history(self, p):
        c = self.card(p)
        top = Gtk.Box(spacing=10)
        top.set_margin_top(12)
        self.hi_search = Gtk.SearchEntry(placeholder_text="Cerca nella cronologia")
        self.hi_search.connect("search-changed", lambda *_: self._refresh_history())
        top.pack_start(self.hi_search, True, True, 0)
        top.pack_end(self.button("Cancella tutta la cronologia", self._clear_history), False, False, 0)
        c.pack_start(top, False, False, 0)
        self.hi_list = Gtk.Box(orientation=Gtk.Orientation.VERTICAL)
        self.hi_list.set_margin_top(6)
        self.hi_list.set_margin_bottom(12)
        c.pack_start(self.hi_list, False, False, 0)

    def _refresh_history(self):
        for ch in self.hi_list.get_children():
            self.hi_list.remove(ch)
        rows = self.app.history.recent(self.hi_search.get_text().strip(), 300)
        for url, title, _visits, last in rows:
            when = time.localtime(last / 1000)
            today = time.localtime()
            w = time.strftime("%H:%M" if when[:3] == today[:3] else "%d/%m/%Y  %H:%M", when)
            r = Gtk.Box(spacing=10)
            r.set_margin_top(3)
            r.set_margin_bottom(3)
            r.pack_start(self.text(title or url, f"{w}  ·  {url}"), True, True, 0)
            r.pack_end(self.button("Elimina", lambda u=url: (self.app.history.delete(u), self._refresh_history())), False, False, 0)
            r.pack_end(self.button("Apri", lambda u=url: self.app.open_url(u)), False, False, 0)
            self.hi_list.pack_start(r, False, False, 0)
        if not rows:
            l = Gtk.Label(label="Cronologia vuota", xalign=0)
            l.get_style_context().add_class("lw-row-desc")
            self.hi_list.pack_start(l, False, False, 8)
        self.hi_list.show_all()

    def _clear_history(self):
        d = Gtk.MessageDialog(transient_for=self, modal=True, message_type=Gtk.MessageType.QUESTION,
                              buttons=Gtk.ButtonsType.YES_NO, text="Cancellare tutta la cronologia?",
                              secondary_text="Con la sincronizzazione attiva viene cancellata anche sugli altri PC.")
        r = d.run()
        d.destroy()
        if r == Gtk.ResponseType.YES:
            self.app.history.clear()
            self._refresh_history()

    # ------------------------------------------------------------------ Password
    def _confirm(self, text, secondary=None, yes="Sì"):
        d = Gtk.MessageDialog(transient_for=self, modal=True, message_type=Gtk.MessageType.QUESTION,
                              buttons=Gtk.ButtonsType.NONE, text=text, secondary_text=secondary)
        d.add_buttons("Annulla", Gtk.ResponseType.CANCEL, yes, Gtk.ResponseType.YES)
        r = d.run()
        d.destroy()
        return r == Gtk.ResponseType.YES

    def _info(self, text, secondary=None, error=False):
        d = Gtk.MessageDialog(transient_for=self, modal=True, buttons=Gtk.ButtonsType.OK, text=text, secondary_text=secondary,
                              message_type=Gtk.MessageType.ERROR if error else Gtk.MessageType.INFO)
        d.run()
        d.destroy()

    def _icon_btn(self, icon, tip, cb):
        b = Gtk.Button.new_from_icon_name(icon, Gtk.IconSize.BUTTON)
        b.set_tooltip_text(tip)
        b.set_relief(Gtk.ReliefStyle.NONE)
        b.connect("clicked", lambda *_: cb())
        return b

    def _build_passwords(self, p):
        self.pw_filter = None   # None, "reused", "weak", "leaked"
        self.pw_shown = set()   # password rese visibili nell'elenco

        c = self.card(p)
        self.switch(c, "Proponi di salvare le password", "Dopo un accesso compare la barra \"Salvare la password?\". "
                    "Mai nelle finestre e nelle schede private.", "PasswordOffer")
        self.sep(c)
        self.switch(c, "Compila i moduli di accesso", "Toccando il campo del nome utente o della password compaiono gli "
                    "account salvati per quel sito; nei moduli di registrazione LightWeb propone una password sicura.",
                    "PasswordAutofill")
        self.sep(c)
        self.pw_keyring = Gtk.Label(xalign=0)
        self.pw_keyring.get_style_context().add_class("lw-row-desc")
        self.pw_keyring.set_line_wrap(True)
        self.pw_keyring.set_max_width_chars(90)
        self.pw_keyring.set_margin_top(10)
        self.pw_keyring.set_margin_bottom(10)
        c.pack_start(self.pw_keyring, False, False, 0)

        c2 = self.card(p)
        self.row(c2, "Importa password", "Da un file CSV di Brave, Chrome, Edge, Opera, Firefox, Bitwarden e altri. "
                 "In Brave: Impostazioni → Compilazione automatica e password → Gestore password → Impostazioni → "
                 "Esporta password (oppure apri brave://password-manager/settings).",
                 self.button("Importa da CSV…", self._pw_import, primary=True))
        self.sep(c2)
        self.row(c2, "Esporta password", "In un file CSV (lo stesso formato di Chrome e Brave). Attenzione: nel file le "
                 "password sono leggibili da chiunque lo apra.", self.button("Esporta…", self._pw_export))

        c3 = self.card(p)
        c3.pack_start(self.text("Controllo delle password"), False, False, 10)
        self.pw_check_label = Gtk.Label(xalign=0)
        self.pw_check_label.get_style_context().add_class("lw-row-desc")
        self.pw_check_label.set_line_wrap(True)
        c3.pack_start(self.pw_check_label, False, False, 0)
        fb = Gtk.Box(spacing=8)
        fb.set_margin_top(8)
        fb.set_margin_bottom(12)
        self.pw_filter_btns = {}
        for key, label in ((None, "Tutte"), ("reused", "Riutilizzate"), ("weak", "Deboli"), ("leaked", "Violate")):
            b = Gtk.ToggleButton(label=label)
            b.connect("toggled", self._on_pw_filter, key)
            self.pw_filter_btns[key] = b
            fb.pack_start(b, False, False, 0)
        self.pw_leak_btn = self.button("Cerca tra le password violate", self._pw_check_leaks)
        self.pw_leak_btn.set_tooltip_text("Usa Have I Been Pwned: parte solo un pezzo dell'impronta di ogni password, "
                                          "mai la password; il confronto avviene su questo PC.")
        fb.pack_end(self.pw_leak_btn, False, False, 0)
        c3.pack_start(fb, False, False, 0)

        c4 = self.card(p)
        top = Gtk.Box(spacing=10)
        top.set_margin_top(12)
        self.pw_search = Gtk.SearchEntry(placeholder_text="Cerca per sito o nome utente")
        self.pw_search.connect("search-changed", lambda *_: self._refresh_passwords())
        top.pack_start(self.pw_search, True, True, 0)
        top.pack_end(self.button("+ Aggiungi…", lambda: self._pw_edit(None)), False, False, 0)
        c4.pack_start(top, False, False, 0)
        self.pw_list = Gtk.Box(orientation=Gtk.Orientation.VERTICAL)
        self.pw_list.set_margin_top(6)
        self.pw_list.set_margin_bottom(12)
        c4.pack_start(self.pw_list, False, False, 0)

        c5 = self.card(p)
        c5.pack_start(self.text("Siti per cui non salvare mai", "Aggiunti con \"Mai per questo sito\"."), False, False, 10)
        self.pw_never_list = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=2)
        self.pw_never_list.set_margin_bottom(10)
        c5.pack_start(self.pw_never_list, False, False, 0)

    def _on_passwords_changed(self):
        if self.stack.get_visible_child_name() == "passwords":
            self._refresh_passwords()

    def _on_pw_filter(self, btn, key):
        if self._loading:
            return
        if btn.get_active():
            self.pw_filter = key
        elif self.pw_filter == key:
            self.pw_filter = None
        self._refresh_passwords()

    def _refresh_passwords(self):
        store = self.app.passwords
        ok = store.ensure()
        from .passwords import host_of, site_key
        if ok:
            self.pw_keyring.set_text(f"{len(store.entries)} password salvate nel portachiavi del sistema, cifrate con la "
                                     "password di accesso al PC. Non vengono sincronizzate con gli altri PC.")
        else:
            self.pw_keyring.set_text("Il portachiavi del sistema non è disponibile, quindi le password non si possono salvare. "
                                     "Installa e avvia GNOME Keyring (sudo apt install gnome-keyring) e riapri LightWeb. "
                                     f"Dettagli: {store.error}")
        reused, weak, leaked = store.reused_ids(), store.weak_ids(), store.leaked & {e["Id"] for e in store.entries}
        parts = [f"{len(reused)} riutilizzate su più siti", f"{len(weak)} deboli"]
        if store.leak_checked:
            parts.append(f"{len(leaked)} trovate tra quelle violate (controllo delle {time.strftime('%H:%M', time.localtime(store.leak_checked))})")
        self.pw_check_label.set_text(" · ".join(parts) + "." if store.entries else "Nessuna password salvata.")
        self._loading = True
        for key, b in self.pw_filter_btns.items():
            b.set_active(key == self.pw_filter)
        self._loading = False

        for ch in self.pw_list.get_children():
            self.pw_list.remove(ch)
        q = self.pw_search.get_text().strip().lower()
        only = {"reused": reused, "weak": weak, "leaked": leaked}.get(self.pw_filter)
        rows = sorted(store.entries, key=lambda e: (site_key(host_of(e["Origin"])), e["Username"].lower()))
        n = 0
        for e in rows:
            site = site_key(host_of(e["Origin"]))
            if only is not None and e["Id"] not in only:
                continue
            if q and q not in site and q not in e["Username"].lower() and q not in (e.get("Url") or "").lower():
                continue
            self.pw_list.pack_start(self._pw_row(e, site, e["Id"] in reused, e["Id"] in weak, e["Id"] in leaked), False, False, 0)
            n += 1
            if n >= 500:
                break
        if n == 0:
            l = Gtk.Label(label=("Nessuna password trovata" if (q or only is not None) else "Nessuna password salvata"), xalign=0)
            l.get_style_context().add_class("lw-row-desc")
            self.pw_list.pack_start(l, False, False, 8)
        self.pw_list.show_all()

        for ch in self.pw_never_list.get_children():
            self.pw_never_list.remove(ch)
        if not store.never:
            l = Gtk.Label(label="Nessuno", xalign=0)
            l.get_style_context().add_class("lw-row-desc")
            self.pw_never_list.pack_start(l, False, False, 4)
        for site in store.never:
            r = Gtk.Box(spacing=10)
            r.pack_start(Gtk.Label(label=site, xalign=0), True, True, 0)
            r.pack_end(self.button("Rimuovi", lambda s_=site: store.set_never(s_, False)), False, False, 0)
            self.pw_never_list.pack_start(r, False, False, 2)
        self.pw_never_list.show_all()

    def _pw_row(self, e, site, reused, weak, leaked):
        r = Gtk.Box(spacing=10)
        r.set_margin_top(4)
        r.set_margin_bottom(4)
        pb = self.app.icons.small(site)
        img = Gtk.Image.new_from_pixbuf(pb) if pb else Gtk.Image.new_from_icon_name("dialog-password-symbolic", Gtk.IconSize.MENU)
        img.set_size_request(20, -1)
        r.pack_start(img, False, False, 0)
        warn = [w for w, on in (("violata", leaked), ("riutilizzata", reused), ("debole", weak)) if on]
        shown = e["Id"] in self.pw_shown
        desc = (e["Username"] or "(senza nome utente)") + "  ·  " + (e["Password"] if shown else "••••••••")
        if warn:
            desc += "  ·  ⚠ " + ", ".join(warn)
        col = self.text(site, desc)
        if shown:
            col.get_children()[1].set_selectable(True)
        r.pack_start(col, True, True, 0)
        r.pack_end(self._icon_btn("user-trash-symbolic", "Elimina", lambda: self._pw_delete(e)), False, False, 0)
        r.pack_end(self._icon_btn("document-edit-symbolic", "Modifica", lambda: self._pw_edit(e)), False, False, 0)
        r.pack_end(self._icon_btn("edit-copy-symbolic", "Copia la password", lambda: self._pw_copy(e["Password"], True)), False, False, 0)
        r.pack_end(self._icon_btn("avatar-default-symbolic", "Copia il nome utente", lambda: self._pw_copy(e["Username"])), False, False, 0)
        r.pack_end(self._icon_btn("view-conceal-symbolic" if shown else "view-reveal-symbolic",
                                  "Nascondi la password" if shown else "Mostra la password", lambda: self._pw_toggle(e["Id"])), False, False, 0)
        r.pack_end(self._icon_btn("web-browser-symbolic", "Apri il sito", lambda: self.app.open_url(e.get("Url") or e["Origin"])), False, False, 0)
        return r

    def _pw_toggle(self, eid):
        self.pw_shown ^= {eid}
        self._refresh_passwords()

    def _pw_copy(self, text, secret=False):
        cb = Gtk.Clipboard.get(Gdk.SELECTION_CLIPBOARD)
        cb.set_text(text, -1)
        if secret:
            # Dopo un minuto la password esce dagli appunti (se nel frattempo non hai copiato altro)
            def clear():
                if cb.wait_for_text() == text:
                    cb.set_text("", -1)
                return False
            GLib.timeout_add_seconds(60, clear)

    def _pw_delete(self, e):
        from .passwords import host_of, site_key
        if self._confirm(f"Eliminare la password di {e['Username'] or 'questo account'} per {site_key(host_of(e['Origin']))}?",
                         yes="Elimina"):
            self.pw_shown.discard(e["Id"])
            self.app.passwords.delete(e["Id"])

    def _pw_edit(self, e):
        from .passwords import generate, is_weak, origin_of
        store = self.app.passwords
        if not store.ensure():
            self._info("Portachiavi non disponibile", store.error, error=True)
            return
        dlg = Gtk.Dialog(title="Modifica password" if e else "Aggiungi password", transient_for=self, modal=True)
        dlg.get_style_context().add_class("lw-settings")
        dlg.add_buttons("Annulla", Gtk.ResponseType.CANCEL, "Salva", Gtk.ResponseType.OK)
        dlg.set_default_response(Gtk.ResponseType.OK)
        box = dlg.get_content_area()
        for m in ("top", "bottom", "start", "end"):
            getattr(box, f"set_margin_{m}")(18)
        grid = Gtk.Grid(column_spacing=14, row_spacing=10)
        url = Gtk.Entry(text=(e.get("Url") or e["Origin"]) if e else "", placeholder_text="https://esempio.it")
        url.set_width_chars(40)
        user = Gtk.Entry(text=e["Username"] if e else "")
        pw = Gtk.Entry(text=e["Password"] if e else "", visibility=False)
        pw.set_icon_from_icon_name(Gtk.EntryIconPosition.SECONDARY, "view-reveal-symbolic")
        pw.connect("icon-press", lambda w, *_: w.set_visibility(not w.get_visibility()))
        gen = self.button("Genera", lambda: (pw.set_text(generate()), pw.set_visibility(True)))
        pwrow = Gtk.Box(spacing=6)
        pwrow.pack_start(pw, True, True, 0)
        pwrow.pack_start(gen, False, False, 0)
        note = Gtk.Entry(text=e.get("Note", "") if e else "")
        for w in (url, user, pw, note):
            w.set_activates_default(True)
        hint = Gtk.Label(xalign=0)
        hint.get_style_context().add_class("lw-row-desc")
        pw.connect("changed", lambda w: hint.set_text("Password debole: meglio almeno 12 caratteri misti, oppure \"Genera\"."
                                                      if w.get_text() and is_weak(w.get_text()) else ""))
        for i, (lab, w) in enumerate((("Sito", url), ("Nome utente", user), ("Password", pwrow), ("Nota", note))):
            grid.attach(Gtk.Label(label=lab, xalign=0), 0, i, 1, 1)
            grid.attach(w, 1, i, 1, 1)
        box.pack_start(grid, False, False, 0)
        box.pack_start(hint, False, False, 8)
        dlg.show_all()
        while dlg.run() == Gtk.ResponseType.OK:
            u = url.get_text().strip()
            if u and "://" not in u:
                u = "https://" + u
            if not origin_of(u):
                self._info("Indirizzo del sito non valido", "Scrivi per esempio https://esempio.it", error=True)
                continue
            if not pw.get_text():
                self._info("La password è vuota", error=True)
                continue
            if e:
                store.update(e["Id"], u, user.get_text().strip(), pw.get_text(), note.get_text().strip())
            else:
                store.add(u, user.get_text().strip(), pw.get_text(), note.get_text().strip())
            break
        dlg.destroy()

    def _pw_import(self):
        dlg = Gtk.FileChooserNative.new("Importa password da CSV", self, Gtk.FileChooserAction.OPEN, "_Importa", "_Annulla")
        f = Gtk.FileFilter()
        f.set_name("File CSV")
        f.add_pattern("*.csv")
        f.add_pattern("*.CSV")
        dlg.add_filter(f)
        dlg.set_current_folder(GLib.get_user_special_dir(GLib.UserDirectory.DIRECTORY_DOWNLOAD) or os.path.expanduser("~"))
        if dlg.run() != Gtk.ResponseType.ACCEPT:
            return
        path = dlg.get_filename()
        try:
            added, updated, same, skipped = self.app.passwords.import_csv(path)
        except Exception as ex:
            self._info("Importazione non riuscita", str(ex), error=True)
            return
        lines = [f"Nuove: {added}", f"Aggiornate (password cambiata): {updated}"]
        if same:
            lines.append(f"Già presenti: {same}")
        if skipped:
            lines.append(f"Scartate (app, voci senza sito o senza password): {skipped}")
        self._refresh_passwords()
        self._info("Password importate", "\n".join(lines))
        if self._confirm("Eliminare il file CSV?", f"{path}\n\nContiene le password in chiaro: dopo l'importazione conviene "
                         "cancellarlo (va nel cestino).", yes="Sposta nel cestino"):
            try:
                from gi.repository import Gio
                Gio.File.new_for_path(path).trash(None)
            except Exception as ex:
                self._info("Non sono riuscito a spostarlo nel cestino", str(ex), error=True)

    def _pw_export(self):
        store = self.app.passwords
        if not store.ensure() or not store.entries:
            self._info("Nessuna password da esportare" if store.available else "Portachiavi non disponibile")
            return
        if not self._confirm("Esportare le password?", "Il file conterrà tutte le password in chiaro: chiunque lo apra potrà "
                             "leggerle. Tienilo al sicuro e cancellalo quando non serve più.", yes="Esporta"):
            return
        dlg = Gtk.FileChooserNative.new("Esporta password", self, Gtk.FileChooserAction.SAVE, "_Salva", "_Annulla")
        dlg.set_do_overwrite_confirmation(True)
        dlg.set_current_name("Password LightWeb.csv")
        if dlg.run() != Gtk.ResponseType.ACCEPT:
            return
        try:
            n = store.export_csv(dlg.get_filename())
            self._info("Password esportate", f"{n} password in {dlg.get_filename()}")
        except Exception as ex:
            self._info("Esportazione non riuscita", str(ex), error=True)

    def _pw_check_leaks(self):
        store = self.app.passwords
        if not store.ensure() or not store.entries:
            return
        self.pw_leak_btn.set_sensitive(False)
        self.pw_leak_btn.set_label("Controllo in corso…")

        def done(found, error):
            self.pw_leak_btn.set_sensitive(True)
            self.pw_leak_btn.set_label("Cerca tra le password violate")
            if error:
                self._info("Controllo non riuscito", f"Serve la connessione a Internet. Dettagli: {error}", error=True)
                return
            if found:
                self.pw_filter = "leaked"
            self._refresh_passwords()
            if not found:
                self._info("Nessuna password violata", "Nessuna delle tue password compare tra quelle finite in rete.")
        store.check_leaks(done)

    # ------------------------------------------------------------------ Sincronizzazione
    def _build_sync(self, p):
        c = self.card(p)
        intro = Gtk.Label(xalign=0)
        intro.get_style_context().add_class("lw-row-desc")
        intro.set_line_wrap(True)
        intro.set_max_width_chars(90)
        intro.set_text("Preferiti, scorciatoie, impostazioni, temi e cronologia uguali su tutti i tuoi PC, anche con LightWeb "
                       "per Windows. Scegli una cartella che tieni già sincronizzata (Syncthing, Nextcloud, Dropbox, Google Drive "
                       "con un client come Insync o rclone…) e indica la stessa cartella sugli altri PC. Le password non vengono sincronizzate.")
        intro.set_margin_top(12)
        c.pack_start(intro, False, False, 0)
        self.sync_folder = Gtk.Label(xalign=0)
        self.sync_folder.get_style_context().add_class("lw-row-desc")
        self.sync_folder.set_ellipsize(Pango.EllipsizeMode.MIDDLE)
        btns = Gtk.Box(spacing=8)
        self.sync_off = self.button("Disattiva", self._sync_off)
        btns.pack_start(self.sync_off, False, False, 0)
        btns.pack_start(self.button("Scegli cartella…", self._sync_pick, primary=True), False, False, 0)
        r = self.row(c, "Cartella condivisa", None, btns)
        r.get_children()[0].pack_start(self.sync_folder, False, False, 0)
        self.sep(c)
        self.device_entry = Gtk.Entry(text=self.s["DeviceName"])
        self.device_entry.set_max_length(40)

        def save_name(*_):
            v = self.device_entry.get_text().strip() or "Linux"
            self.device_entry.set_text(v)
            if v != self.s["DeviceName"]:
                self.s["DeviceName"] = v
                self.s.save()
                self.app.sync.sync_now()
            return False
        self.device_entry.connect("focus-out-event", save_name)
        self.device_entry.connect("activate", save_name)
        self.row(c, "Nome di questo PC", "Come appare nell'elenco dei dispositivi sugli altri PC.", self.device_entry)
        self.sep(c)
        self.sync_status = Gtk.Label(xalign=0)
        self.sync_status.get_style_context().add_class("lw-row-desc")
        self.sync_status.set_line_wrap(True)
        self.sync_now_btn = self.button("Sincronizza ora", lambda: self.app.sync.sync_now())
        r = self.row(c, "Stato", None, self.sync_now_btn)
        col = r.get_children()[0]
        col.pack_start(self.sync_status, False, False, 0)
        self.sync_devices = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=2)
        col.pack_start(self.sync_devices, False, False, 6)
        self._refresh_sync()

    def _refresh_sync(self):
        on = bool(self.s["SyncFolder"])
        self.sync_folder.set_text(self.s["SyncFolder"] if on else "Nessuna: la sincronizzazione è spenta.")
        self.sync_off.set_visible(on)
        self.sync_now_btn.set_visible(on)
        for ch in self.sync_devices.get_children():
            self.sync_devices.remove(ch)
        sy = self.app.sync
        if not on:
            self.sync_status.set_text("Spenta.")
        elif not sy.enabled:
            self.sync_status.set_text("La cartella non esiste più (disco scollegato o servizio di sincronizzazione chiuso?).")
        elif sy.last_error:
            self.sync_status.set_text("Errore: " + sy.last_error)
        elif sy.last_sync:
            self.sync_status.set_text("Ultima sincronizzazione alle " + sy.last_sync.format("%H:%M:%S") + ".")
        else:
            self.sync_status.set_text("Sincronizzazione in corso…")
        if on and sy.enabled:
            for _id, name, platform, updated, this in sy.devices:
                t = time.localtime(updated / 1000)
                when = "questo PC" if this else time.strftime("aggiornato il %d/%m alle %H:%M", t)
                l = Gtk.Label(xalign=0)
                l.set_markup(f"{'🐧' if platform == 'linux' else '🖥'}  <b>{GLib.markup_escape_text(name)}</b>  ·  "
                             f"{'Linux' if platform == 'linux' else 'Windows'}  ·  {when}")
                self.sync_devices.pack_start(l, False, False, 0)
        self.sync_devices.show_all()

    def _sync_pick(self):
        dlg = Gtk.FileChooserNative.new("Scegli la cartella condivisa", self, Gtk.FileChooserAction.SELECT_FOLDER, "_Scegli", "_Annulla")
        if os.path.isdir(self.s["SyncFolder"]):
            dlg.set_current_folder(self.s["SyncFolder"])
        if dlg.run() == Gtk.ResponseType.ACCEPT:
            self.s["SyncFolder"] = dlg.get_filename()
            self.s.save()
            self.app.sync.restart()
            self._refresh_sync()

    def _sync_off(self):
        d = Gtk.MessageDialog(transient_for=self, modal=True, message_type=Gtk.MessageType.QUESTION, buttons=Gtk.ButtonsType.YES_NO,
                              text="Spegnere la sincronizzazione su questo PC?",
                              secondary_text="I dati restano qui; gli altri PC non riceveranno più le modifiche fatte da questo.")
        r = d.run()
        d.destroy()
        if r != Gtk.ResponseType.YES:
            return
        self.app.sync.remove_this_device(self.s["SyncFolder"])
        self.s["SyncFolder"] = ""
        self.s.save()
        self.app.sync.restart()
        self._refresh_sync()

    # ------------------------------------------------------------------ Privacy e dati
    def _build_privacy(self, p):
        c = self.card(p)
        c.pack_start(self.text("Cancella dati di navigazione"), False, False, 10)
        self.chk_history = Gtk.CheckButton(label="Cronologia")
        self.chk_cookies = Gtk.CheckButton(label="Cookie e dati dei siti (verrai disconnesso dai siti)")
        self.chk_cache = Gtk.CheckButton(label="Immagini e file nella cache")
        self.chk_downloads = Gtk.CheckButton(label="Elenco dei download (i file restano)")
        self.chk_passwords = Gtk.CheckButton(label="Password salvate")
        for w in (self.chk_history, self.chk_cache):
            w.set_active(True)
        for w in (self.chk_history, self.chk_cookies, self.chk_cache, self.chk_downloads, self.chk_passwords):
            c.pack_start(w, False, False, 2)
        self.clear_status = Gtk.Label(xalign=0)
        self.clear_status.get_style_context().add_class("lw-row-desc")
        b = self.button("Cancella dati", self._clear_data, primary=True)
        b.set_halign(Gtk.Align.START)
        b.set_margin_top(8)
        b.set_margin_bottom(12)
        c.pack_start(b, False, False, 0)
        c.pack_start(self.clear_status, False, False, 0)

    def _clear_data(self):
        if self.chk_passwords.get_active():
            if not self._confirm("Eliminare tutte le password salvate?", "Non si possono recuperare, a meno di averle esportate."):
                return
            self.app.passwords.clear()
            self.chk_passwords.set_active(False)
        if self.chk_history.get_active():
            self.app.history.clear()
        if self.chk_downloads.get_active():
            self.app.downloads.clear_finished()
        types = 0
        if self.chk_cookies.get_active():
            types |= (WebKit2.WebsiteDataTypes.COOKIES | WebKit2.WebsiteDataTypes.LOCAL_STORAGE |
                      WebKit2.WebsiteDataTypes.INDEXEDDB_DATABASES | WebKit2.WebsiteDataTypes.SESSION_STORAGE)
        if self.chk_cache.get_active():
            types |= (WebKit2.WebsiteDataTypes.MEMORY_CACHE | WebKit2.WebsiteDataTypes.DISK_CACHE)
        if types:
            self.app.context.get_website_data_manager().clear(WebKit2.WebsiteDataTypes(types), 0, None, None, None)
        self.clear_status.set_text("Dati cancellati.")

    # ------------------------------------------------------------------ Informazioni
    def _build_about(self, p):
        c = self.card(p)
        v = WebKit2.get_major_version(), WebKit2.get_minor_version(), WebKit2.get_micro_version()
        self.row(c, f"LightWeb {VERSION} per Linux", f"Motore WebKitGTK {v[0]}.{v[1]}.{v[2]}  ·  Compagno di LightWeb per Windows.")
        self.sep(c)
        from . import paths
        self.row(c, "Cartella dei dati", str(paths.DATA), self.button("Apri", lambda: Gtk.show_uri_on_window(self, GLib.filename_to_uri(str(paths.DATA), None), Gdk.CURRENT_TIME)))
