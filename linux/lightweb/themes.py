"""Temi: stesse tavolozze della versione Windows (Themes.cs), applicate all'interfaccia GTK con un foglio CSS."""
from collections import namedtuple

Palette = namedtuple("Palette", "id name dark TitleBg ToolbarBg PanelBg WindowBg Line Hover Pressed Subtle TabHover "
                                "FieldBg FieldHover FieldFocus Track TextStrong TextMain TextDim TextFaint Link "
                                "CaptionHover PrivateBg")


def _rgb(h):
    h = h.lstrip("#")
    if len(h) == 8:  # #AARRGGBB
        h = h[2:]
    return tuple(int(h[i:i + 2], 16) for i in (0, 2, 4))


def _hex(c):
    return "#%02X%02X%02X" % tuple(max(0, min(255, int(x))) for x in c)


def mix(a, b, t):
    a, b = _rgb(a), _rgb(b)
    return _hex(tuple(a[i] + (b[i] - a[i]) * t for i in range(3)))


def luma(h):
    r, g, b = _rgb(h)
    return (0.299 * r + 0.587 * g + 0.114 * b) / 255


def valid_hex(h):
    try:
        h = h.strip()
        if not h.startswith("#"):
            h = "#" + h
        _rgb(h)
        return len(h) == 7 and _hex(_rgb(h))
    except Exception:
        return None


def derive(id_, name, bg):
    """Tavolozza completa da un solo colore di sfondo (identica a Themes.Derive in C#)."""
    bg = valid_hex(bg) or "#1F2023"
    W, B = "#FFFFFF", "#000000"
    if luma(bg) < 0.5:
        return Palette(id_, name, True,
                       mix(bg, B, .22), mix(bg, W, .06), mix(bg, W, .06), bg,
                       mix(bg, W, .13), mix(bg, W, .13), mix(bg, W, .19), mix(bg, W, .09), mix(bg, W, .03),
                       mix(bg, B, .22), mix(bg, B, .08), mix(bg, B, .4), mix(bg, W, .22),
                       "#FFFFFF", mix("#E8EAED", bg, .04), mix("#9AA0A6", bg, .1), mix("#6B6F75", bg, .15), "#8AB4F8",
                       "#33FFFFFF", mix(bg, "#4A2C80", .3))
    return Palette(id_, name, False,
                   mix(bg, B, .09), mix(bg, W, .7), mix(bg, W, .7), bg,
                   mix(bg, B, .12), mix(bg, B, .06), mix(bg, B, .12), mix(bg, B, .03), mix(bg, B, .05),
                   mix(bg, B, .03), mix(bg, B, .07), mix(bg, W, .7), mix(bg, B, .2),
                   "#000000", mix("#202124", bg, .05), mix("#5F6368", bg, .1), mix("#80868B", bg, .1), "#1A73E8",
                   "#1A000000", mix(bg, "#7B4FD0", .2))


PRESETS = [
    Palette("dark", "Scuro", True, "#1B1C1F", "#2A2B30", "#2A2B30", "#1F2023", "#3A3B41", "#3A3B41", "#45464D", "#34353B",
            "#24252A", "#1B1C1F", "#202125", "#151619", "#4A4B52", "#FFFFFF", "#E8EAED", "#9AA0A6", "#6B6F75", "#8AB4F8",
            "#33FFFFFF", "#221B30"),
    Palette("light", "Chiaro", False, "#DEE1E6", "#FFFFFF", "#FFFFFF", "#F3F4F6", "#DADCE0", "#E8EAED", "#DADCE0", "#F1F3F4",
            "#E9EBEE", "#F1F3F4", "#E8EAED", "#FFFFFF", "#C4C7CC", "#000000", "#202124", "#5F6368", "#80868B", "#1A73E8",
            "#1A000000", "#E6DDF7"),
    Palette("midnight", "Mezzanotte", True, "#0F1724", "#1A2333", "#1A2333", "#131B29", "#2A3548", "#2A3548", "#34405A",
            "#222C3F", "#182131", "#0F1724", "#151E2D", "#0B111B", "#3A465C", "#FFFFFF", "#E3E8F0", "#93A0B4", "#64718A",
            "#8AB4F8", "#33FFFFFF", "#1D1730"),
    Palette("black", "Nero (OLED)", True, "#000000", "#0E0E10", "#141416", "#0A0A0B", "#26262A", "#26262A", "#323238",
            "#1C1C1F", "#121214", "#000000", "#0A0A0B", "#000000", "#3A3A40", "#FFFFFF", "#E8EAED", "#9AA0A6", "#6B6F75",
            "#8AB4F8", "#33FFFFFF", "#160F22"),
    derive("graphite", "Grafite", "#26282C"),
    derive("forest", "Foresta", "#16211B"),
    derive("ocean", "Oceano", "#0E2127"),
    derive("wine", "Vinaccia", "#24151B"),
    derive("coffee", "Caffè", "#221B16"),
    derive("plum", "Prugna", "#1E1726"),
    derive("sand", "Sabbia", "#F3ECE0"),
    derive("mint", "Menta", "#E6F2EC"),
    derive("lavender", "Lavanda", "#EDE9F6"),
    derive("sky", "Cielo", "#E7EFF8"),
]

ACCENTS = [
    ("orange", "Arancione", "#F28C38"), ("blue", "Blu", "#4C8DF6"), ("green", "Verde", "#3DBE7A"),
    ("purple", "Viola", "#A57CF5"), ("pink", "Rosa", "#EC6A9C"), ("teal", "Turchese", "#2BB5B8"),
    ("red", "Rosso", "#E5534B"), ("yellow", "Giallo", "#E8B931"), ("lime", "Lime", "#9BCB3C"),
    ("indigo", "Indaco", "#6C7BF2"),
]


def custom_palettes(settings):
    return [derive(c.get("Id", ""), c.get("Name", "Tema"), c.get("Background", "#1F2023"))
            for c in settings["CustomThemes"] if c.get("Id")]


def find(settings, theme_id):
    for p in PRESETS + custom_palettes(settings):
        if p.id == theme_id:
            return p
    return PRESETS[0]


def accent_hex(accent_id):
    """Un accento libero si salva come "#RRGGBB" (come su Windows)."""
    if accent_id.startswith("#") and valid_hex(accent_id):
        return valid_hex(accent_id)
    for aid, _n, h in ACCENTS:
        if aid == accent_id:
            return h
    return ACCENTS[0][2]


def on_accent(accent):
    return "#1B1C1F" if luma(accent) > 0.42 else "#FFFFFF"


def colors(settings):
    """Colori correnti, anche per la pagina Nuova scheda."""
    p = find(settings, settings["Theme"])
    a = accent_hex(settings["Accent"])
    return p, a


def page_loading_color(settings):
    p, _ = colors(settings)
    return "#1B1C1F" if settings["NightMode"] else p.WindowBg


def css(settings):
    """Foglio di stile GTK dell'interfaccia (schede, barre, menu) dai colori del tema."""
    p, a = colors(settings)
    soft = mix(p.TitleBg, a, .18)
    return f"""
    .lw-window, .lw-window.background {{ background-color: {p.WindowBg}; color: {p.TextMain}; }}
    .lw-titlebar, headerbar.lw-titlebar {{ background: {p.TitleBg}; border: none; box-shadow: none; min-height: 40px; padding: 0 4px; }}
    .lw-private headerbar.lw-titlebar {{ background: {p.PrivateBg}; }}
    headerbar.lw-titlebar button.titlebutton {{ color: {p.TextMain}; background: transparent; border: none; box-shadow: none; }}
    headerbar.lw-titlebar button.titlebutton:hover {{ background: {p.Hover}; }}
    .lw-tab {{ background: transparent; color: {p.TextDim}; border-radius: 8px 8px 0 0; padding: 0 6px 0 10px; margin-top: 6px; min-height: 32px; }}
    .lw-tab:hover {{ background: {p.TabHover}; }}
    .lw-tab.active {{ background: {p.ToolbarBg}; color: {p.TextMain}; }}
    .lw-tab label {{ color: inherit; }}
    .lw-tab button, .lw-flat {{ background: transparent; border: none; box-shadow: none; color: {p.TextDim}; min-width: 20px; min-height: 20px; padding: 0; border-radius: 10px; }}
    .lw-tab button:hover, .lw-flat:hover {{ background: {p.Hover}; color: {p.TextMain}; }}
    .lw-toolbar {{ background: {p.ToolbarBg}; padding: 6px 8px; }}
    .lw-toolbar.nobar {{ border-bottom: 1px solid {p.Subtle}; }}
    button.lw-icon {{ background: transparent; border: none; box-shadow: none; color: {p.TextMain}; min-width: 32px; min-height: 32px; padding: 0; border-radius: 16px; }}
    button.lw-icon:hover, button.lw-icon:checked {{ background: {p.Hover}; }}
    button.lw-icon:disabled {{ color: {p.TextFaint}; }}
    button.lw-icon.on {{ color: {a}; }}
    entry.lw-address {{ background: {p.FieldBg}; color: {p.TextMain}; caret-color: {p.TextMain}; border: 1.5px solid transparent; border-radius: 17px; min-height: 32px; padding: 0 14px; box-shadow: none; }}
    entry.lw-address:hover {{ background: {p.FieldHover}; }}
    entry.lw-address:focus {{ background: {p.FieldFocus}; border-color: {a}; }}
    entry.lw-address selection {{ background: {a}; color: {on_accent(a)}; }}
    .lw-bookmarks {{ background: {p.ToolbarBg}; padding: 0 8px 5px 8px; border-bottom: 1px solid {p.Subtle}; }}
    .lw-bookmarks button {{ background: transparent; border: none; box-shadow: none; color: {p.TextMain}; padding: 2px 8px; border-radius: 12px; min-height: 24px; }}
    .lw-bookmarks button:hover {{ background: {p.Hover}; }}
    .lw-findbar {{ background: {p.PanelBg}; padding: 4px 8px; border-bottom: 1px solid {p.Line}; }}
    .lw-findbar entry {{ background: {p.FieldBg}; color: {p.TextMain}; border: 1px solid {p.Line}; border-radius: 8px; }}
    .lw-findbar label {{ color: {p.TextDim}; }}
    .lw-pwbar {{ background: {p.PanelBg}; color: {p.TextMain}; border-bottom: 1px solid {p.Line}; }}
    .lw-pwbar entry {{ background: {p.FieldBg}; color: {p.TextMain}; border: 1px solid {p.Line}; border-radius: 8px; }}
    .lw-pwbar button {{ border-radius: 8px; }}
    .lw-pwbar button.lw-primary {{ background: {a}; color: {on_accent(a)}; font-weight: 600; }}
    .lw-status {{ background: {p.PanelBg}; color: {p.TextDim}; padding: 2px 8px; border-radius: 0 6px 0 0; font-size: 12px; }}
    popover, popover.background, menu, .menu, .context-menu {{ background-color: {p.PanelBg}; color: {p.TextMain}; border: 1px solid {p.Line}; }}
    popover modelbutton, menu menuitem {{ color: {p.TextMain}; padding: 6px 10px; }}
    popover modelbutton:hover, menu menuitem:hover {{ background: {p.Hover}; }}
    popover separator {{ background: {p.Line}; }}
    popover label {{ color: {p.TextMain}; }}
    .lw-dim {{ color: {p.TextDim}; }}
    .lw-badge {{ background: {a}; color: {on_accent(a)}; border-radius: 8px; padding: 0 5px; font-size: 10px; font-weight: bold; }}
    progressbar.lw-slim trough {{ min-height: 3px; background: {p.Track}; border: none; }}
    progressbar.lw-slim progress {{ min-height: 3px; background: {a}; border: none; }}
    /* Impostazioni */
    .lw-settings, .lw-settings.background {{ background: {p.WindowBg}; color: {p.TextMain}; }}
    .lw-settings stacksidebar, .lw-settings stacksidebar list {{ background: {p.TitleBg}; border: none; }}
    .lw-settings stacksidebar row {{ padding: 9px 14px; color: {p.TextMain}; border-radius: 8px; margin: 1px 8px; }}
    .lw-settings stacksidebar row:selected {{ background: {soft}; color: {a}; }}
    .lw-settings stacksidebar row:selected label {{ color: {a}; }}
    .lw-card {{ background: {p.PanelBg}; border-radius: 12px; padding: 6px 18px; }}
    .lw-section-title {{ font-size: 20px; font-weight: 600; color: {p.TextStrong}; }}
    .lw-row-title {{ font-weight: 600; color: {p.TextMain}; }}
    .lw-row-desc {{ color: {p.TextDim}; font-size: 12px; }}
    .lw-settings separator {{ background: {p.Line}; min-height: 1px; }}
    .lw-settings entry {{ background: {p.FieldBg}; color: {p.TextMain}; border: 1px solid {p.Line}; border-radius: 8px; min-height: 32px; }}
    .lw-settings entry:focus {{ border-color: {a}; }}
    .lw-settings button {{ background: {p.Hover}; color: {p.TextMain}; border: none; box-shadow: none; border-radius: 8px; padding: 4px 14px; min-height: 30px; }}
    .lw-settings button:hover {{ background: {p.Pressed}; }}
    .lw-settings button.lw-primary {{ background: {a}; color: {on_accent(a)}; font-weight: 600; }}
    .lw-settings checkbutton, .lw-settings radiobutton {{ color: {p.TextMain}; }}
    .lw-settings check:checked, .lw-settings radio:checked {{ background: {a}; color: {on_accent(a)}; border-color: {a}; }}
    .lw-settings list, .lw-settings row {{ background: transparent; color: {p.TextMain}; }}
    .lw-settings row:hover {{ background: {p.Subtle}; }}
    .lw-settings scrolledwindow {{ background: transparent; }}
    .lw-theme-tile {{ border-radius: 8px; border: 1px solid {p.Line}; }}
    """
