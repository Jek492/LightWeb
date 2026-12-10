using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;

namespace LightWeb;

/// <summary>
/// Clic sul lucchetto: connessione, autorizzazioni del sito (fotocamera, microfono, posizione, notifiche…)
/// e cookie. Le autorizzazioni le salva il motore nel profilo (le stesse decise con la sua richiesta);
/// i popup li decide LightWeb (Settings.PopupsAllowed).
/// </summary>
public partial class MainWindow
{
    static readonly (CoreWebView2PermissionKind Kind, string Name, string Glyph)[] SitePermissions =
    {
        (CoreWebView2PermissionKind.Camera, "Fotocamera", ""),
        (CoreWebView2PermissionKind.Microphone, "Microfono", ""),
        (CoreWebView2PermissionKind.Geolocation, "Posizione", ""),
        (CoreWebView2PermissionKind.Notifications, "Notifiche", ""),
        (CoreWebView2PermissionKind.ClipboardRead, "Lettura degli appunti", ""),
        (CoreWebView2PermissionKind.MultipleAutomaticDownloads, "Più download insieme", ""),
        (CoreWebView2PermissionKind.Autoplay, "Video in automatico", ""),
    };

    static string SiteOf(string url) => HostOf(url) is { Length: > 0 } h ? AppSettings.SiteKey(h) : "";

    static bool PopupsAllowedFor(string url) =>
        SiteOf(url) is { Length: > 0 } s && Settings.PopupsAllowed.Contains(s, StringComparer.OrdinalIgnoreCase);

    static void SetPopupsAllowed(string site, bool allowed)
    {
        Settings.PopupsAllowed.RemoveAll(x => string.Equals(x, site, StringComparison.OrdinalIgnoreCase));
        if (allowed) Settings.PopupsAllowed.Add(site);
        Settings.Save();
    }

    void ShowPopupBlocked(BrowserTab tab, string url)
    {
        var site = SiteOf(CurrentUrl(tab));
        if (site.Length == 0) return;
        ShowToast($"Popup bloccato su {site} · clic per aprirlo e consentirli sempre su questo sito", "", () =>
        {
            SetPopupsAllowed(site, true);
            if (_tabs.Contains(tab) && url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                _ = NewTab(url, true, _tabs.IndexOf(tab) + 1, incognito: tab.IsPrivate);
        });
    }

    async void SiteInfo_Click(object sender, MouseButtonEventArgs e)
    {
        if (_active?.View.CoreWebView2 is not { } core) return;
        var url = CurrentUrl(_active);
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return;
        var origin = uri.GetLeftPart(UriPartial.Authority);
        var site = SiteOf(url);
        var tab = _active;

        // Stato attuale delle autorizzazioni (solo quelle diverse da "chiedi")
        var states = new Dictionary<CoreWebView2PermissionKind, CoreWebView2PermissionState>();
        try
        {
            foreach (var p in await core.Profile.GetNonDefaultPermissionSettingsAsync())
                if (string.Equals(p.PermissionOrigin.TrimEnd('/'), origin, StringComparison.OrdinalIgnoreCase))
                    states[p.PermissionKind] = p.PermissionState;
        }
        catch (Exception ex) { App.Log(ex); }
        int cookies = 0;
        try { cookies = (await core.CookieManager.GetCookiesAsync(url)).Count; } catch { }

        var popup = new Popup
        {
            PlacementTarget = SiteInfoBtn, Placement = PlacementMode.Bottom, VerticalOffset = 6, HorizontalOffset = -14,
            AllowsTransparency = true, StaysOpen = false,
        };
        var panel = new StackPanel { Width = 380 };
        TextBlock Text(string s, double size = 13, string brush = "TextMain", FontWeight? weight = null) =>
            new() { Text = s, FontSize = size, Foreground = Themes.Brush(brush), FontWeight = weight ?? FontWeights.Normal, TextWrapping = TextWrapping.Wrap };

        panel.Children.Add(Text(uri.Host, 15, "TextStrong", FontWeights.SemiBold));
        bool secure = uri.Scheme == "https";
        var conn = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        conn.Children.Add(new TextBlock
        {
            Text = secure ? "" : "", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center,
            Foreground = secure ? Themes.Brush("TextDim") : new SolidColorBrush(Color.FromRgb(0xF2, 0x8B, 0x82)), Margin = new Thickness(0, 0, 8, 0),
        });
        conn.Children.Add(Text(secure ? "Connessione sicura" : "Connessione non sicura", 13, "TextMain"));
        panel.Children.Add(conn);
        panel.Children.Add(Text(secure
            ? "Le informazioni che invii (password, carte) sono cifrate e non possono essere lette da altri."
            : "Non inserire password o dati di pagamento: chi è sulla stessa rete può leggerli.", 12, "TextDim"));
        panel.Children.Add(new Border { Height = 1, Background = Themes.Brush("Line"), Margin = new Thickness(0, 12, 0, 8) });
        panel.Children.Add(Text("Autorizzazioni", 12, "TextDim", FontWeights.SemiBold));

        // Una riga per autorizzazione: Chiedi · Consenti · Blocca
        foreach (var (kind, name, glyph) in SitePermissions)
        {
            var cur = states.TryGetValue(kind, out var st) ? st : CoreWebView2PermissionState.Default;
            panel.Children.Add(PermissionRow(name, glyph, new[] { ("Chiedi", 0), ("Consenti", 1), ("Blocca", 2) },
                cur switch { CoreWebView2PermissionState.Allow => 1, CoreWebView2PermissionState.Deny => 2, _ => 0 },
                async v =>
                {
                    var state = v switch { 1 => CoreWebView2PermissionState.Allow, 2 => CoreWebView2PermissionState.Deny, _ => CoreWebView2PermissionState.Default };
                    try { await core.Profile.SetPermissionStateAsync(kind, origin, state); } catch (Exception ex) { App.Log(ex); }
                }));
        }
        bool popupsOk = PopupsAllowedFor(url);
        panel.Children.Add(PermissionRow("Popup e finestre", "", new[] { ("Blocca", 0), ("Consenti", 1) }, popupsOk ? 1 : 0,
            v => SetPopupsAllowed(site, v == 1)));

        panel.Children.Add(new Border { Height = 1, Background = Themes.Brush("Line"), Margin = new Thickness(0, 10, 0, 8) });
        var cookieRow = new DockPanel { Margin = new Thickness(0, 2, 0, 0) };
        var del = new Button { Content = "Elimina", Style = (Style)FindResource("BookmarkButton"), Padding = new Thickness(12, 4, 12, 4), IsEnabled = cookies > 0 };
        DockPanel.SetDock(del, Dock.Right);
        var cookieText = Text(cookies == 0 ? "Nessun cookie salvato da questo sito" : cookies == 1 ? "1 cookie salvato da questo sito" : $"{cookies} cookie salvati da questo sito", 13);
        cookieText.VerticalAlignment = VerticalAlignment.Center;
        del.Click += async (_, _) =>
        {
            try
            {
                foreach (var c in await core.CookieManager.GetCookiesAsync(url)) core.CookieManager.DeleteCookie(c);
                cookieText.Text = "Cookie eliminati: potresti dover rifare l'accesso";
                del.IsEnabled = false;
            }
            catch (Exception ex) { App.Log(ex); }
        };
        cookieRow.Children.Add(del);
        cookieRow.Children.Add(cookieText);
        panel.Children.Add(cookieRow);
        panel.Children.Add(Text("Le modifiche valgono da subito; alcune pagine vanno ricaricate.", 11, "TextFaint"));
        ((TextBlock)panel.Children[^1]).Margin = new Thickness(0, 10, 0, 0);

        popup.Child = new Border
        {
            Child = panel, Padding = new Thickness(16), Margin = new Thickness(10, 0, 10, 14), CornerRadius = new CornerRadius(12),
            Background = Themes.Brush("PanelBg"), BorderBrush = Themes.Brush("Line"), BorderThickness = new Thickness(1),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 16, ShadowDepth = 4, Opacity = 0.45, Color = Colors.Black },
        };
        if (tab == _active) popup.IsOpen = true;
    }

    /// <summary>Riga "icona · nome · [scelta][scelta][scelta]" con la scelta attuale evidenziata.</summary>
    FrameworkElement PermissionRow(string name, string glyph, (string Label, int Value)[] choices, int current, Action<int> onChange)
    {
        var row = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        var seg = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(seg, Dock.Right);
        var cells = new List<(Border B, TextBlock T, int V)>();
        void Paint(int sel)
        {
            foreach (var (b, t, v) in cells)
            {
                b.Background = v == sel ? Themes.Brush("Accent") : Themes.Brush("FieldBg");
                t.Foreground = v == sel ? Themes.Brush("OnAccent") : Themes.Brush("TextMain");
            }
        }
        for (int i = 0; i < choices.Length; i++)
        {
            var (label, value) = choices[i];
            var t = new TextBlock { Text = label, FontSize = 12 };
            var b = new Border
            {
                Child = t, Padding = new Thickness(9, 4, 9, 4), Cursor = Cursors.Hand, Margin = new Thickness(i == 0 ? 0 : 1, 0, 0, 0),
                CornerRadius = new CornerRadius(i == 0 ? 7 : 0, i == choices.Length - 1 ? 7 : 0, i == choices.Length - 1 ? 7 : 0, i == 0 ? 7 : 0),
            };
            b.MouseLeftButtonUp += (_, _) => { Paint(value); onChange(value); };
            cells.Add((b, t, value));
            seg.Children.Add(b);
        }
        Paint(current);
        row.Children.Add(seg);
        var label2 = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        label2.Children.Add(new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("Icons"), FontSize = 13, Width = 24, Foreground = Themes.Brush("TextDim"), VerticalAlignment = VerticalAlignment.Center });
        label2.Children.Add(new TextBlock { Text = name, FontSize = 13, Foreground = Themes.Brush("TextMain"), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(label2);
        return row;
    }
}
