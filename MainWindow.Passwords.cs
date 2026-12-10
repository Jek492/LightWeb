using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using LightWeb.Data;

namespace LightWeb;

/// <summary>
/// Gestore delle password: menu degli account sotto il campo di accesso e proposta di salvataggio dopo l'invio.
/// La pagina (PasswordScript) segnala solo "sono in un campo di accesso" e "è stato inviato un modulo";
/// l'elenco degli account lo vede solo l'utente, e i campi si compilano solo dopo un suo clic.
/// </summary>
public partial class MainWindow
{
    Popup? _pwMenu;
    readonly List<(Border Row, Action Act)> _pwItems = new();
    int _pwSel = -1;
    BrowserTab? _pwTab;
    Popup? _pwPrompt;

    /// <summary>Messaggio dello script delle password. Restituisce false se il messaggio non è suo.</summary>
    bool OnPasswordMessage(BrowserTab tab, string json, string source)
    {
        JsonElement m;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("lw", out var lw) || lw.GetString() != "pw") return false;
            m = doc.RootElement.Clone();
        }
        catch { return false; }
        var origin = PasswordStore.OriginOf(source); // l'origine la dà il motore, non la pagina
        if (origin.Length == 0) return true;
        string Str(string k) => m.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        double Num(string k) => m.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
        switch (Str("t"))
        {
            case "focus":
                ShowPasswordMenu(tab, origin, new Rect(Num("x"), Num("y"), Num("w"), Num("h")),
                    Str("kind") == "pw", m.TryGetProperty("isNew", out var n) && n.ValueKind == JsonValueKind.True);
                break;
            case "blur":
                // Un attimo di attesa: cliccando sul menu la pagina perde il focus prima del clic
                Dispatcher.BeginInvoke(async () =>
                {
                    await Task.Delay(200);
                    if (_pwMenu is { IsOpen: true } p && !(p.Child?.IsMouseOver ?? false)) HidePasswordMenu();
                });
                break;
            case "typing": HidePasswordMenu(); break;
            case "key": PasswordMenuKey(Str("key")); break;
            case "username":
                tab.PendingLogin = (origin, Str("username"), DateTime.Now);
                break;
            case "submit":
                OnPasswordSubmitted(tab, origin, Str("username"), Str("password"));
                break;
        }
        return true;
    }

    // ================================================================== Menu sotto il campo

    void ShowPasswordMenu(BrowserTab tab, string origin, Rect field, bool isPwField, bool isNew)
    {
        HidePasswordMenu();
        if (!tab.View.IsVisible || tab.View.CoreWebView2 == null) return;
        var logins = App.Passwords.For(origin);
        bool offerNew = isPwField && isNew;
        if (logins.Count == 0 && !offerNew) return;

        _pwItems.Clear();
        _pwSel = -1;
        var list = new StackPanel();
        Border Item(string glyph, string title, string sub, bool mono, Action act, string? tip = null)
        {
            var row = new Border { Padding = new Thickness(8, 6, 8, 6), CornerRadius = new CornerRadius(7), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = tip };
            var dock = new DockPanel();
            var badge = new Border
            {
                Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Background = Themes.Brush("Subtle"), Margin = new Thickness(0, 0, 10, 0),
                Child = new TextBlock
                {
                    Text = glyph, FontSize = glyph.Length == 1 && char.IsLetterOrDigit(glyph[0]) ? 13 : 14, FontWeight = FontWeights.SemiBold,
                    FontFamily = glyph.Length == 1 && char.IsLetterOrDigit(glyph[0]) ? FontFamily : (FontFamily)FindResource("Icons"),
                    Foreground = Themes.Brush("TextMain"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                },
            };
            dock.Children.Add(badge);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Themes.Brush("TextStrong"), TextTrimming = TextTrimming.CharacterEllipsis });
            if (sub.Length > 0)
                text.Children.Add(new TextBlock
                {
                    Text = sub, FontSize = 12, Foreground = Themes.Brush("TextDim"), TextTrimming = TextTrimming.CharacterEllipsis,
                    FontFamily = mono ? new FontFamily("Cascadia Mono, Consolas") : FontFamily,
                });
            dock.Children.Add(text);
            row.Child = dock;
            int index = _pwItems.Count;
            row.MouseEnter += (_, _) => SelectPasswordItem(index);
            row.MouseLeave += (_, _) => { if (_pwSel == index) SelectPasswordItem(-1); };
            row.MouseLeftButtonUp += (_, _) => act();
            _pwItems.Add((row, act));
            return row;
        }

        if (offerNew)
        {
            var pw = PasswordStore.Generate();
            list.Children.Add(Item("", "Usa una password sicura", pw, true, () => { HidePasswordMenu(); FillGenerated(tab, origin, pw); },
                "LightWeb la propone a caso; dopo l'invio ti chiederà di salvarla"));
        }
        foreach (var (l, related) in logins.Take(8))
        {
            var name = l.Username.Length > 0 ? l.Username : "(senza nome utente)";
            list.Children.Add(Item(l.Username.Length > 0 ? l.Username[..1].ToUpperInvariant() : "?", name,
                "••••••••" + (related ? "  ·  " + l.Host : ""), false, () => { HidePasswordMenu(); FillLogin(tab, origin, l); }));
        }
        list.Children.Add(new Border { Height = 1, Background = Themes.Brush("Line"), Margin = new Thickness(4, 4, 4, 4) });
        list.Children.Add(Item("", "Gestisci le password…", "", false, () => { HidePasswordMenu(); App.ShowSettings("passwords", this); }));

        double zoom = tab.View.ZoomFactor;
        _pwTab = tab;
        _pwMenu = new Popup
        {
            PlacementTarget = tab.View, Placement = PlacementMode.Relative,
            HorizontalOffset = Math.Max(0, field.X * zoom - 10), VerticalOffset = (field.Y + field.Height) * zoom + 2,
            AllowsTransparency = true, StaysOpen = true,
            Child = new Border
            {
                Child = list, Width = Math.Max(300, Math.Min(440, field.Width * zoom)), Padding = new Thickness(5), Margin = new Thickness(10, 0, 10, 14),
                CornerRadius = new CornerRadius(10), Background = Themes.Brush("PanelBg"), BorderBrush = Themes.Brush("Line"), BorderThickness = new Thickness(1),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 16, ShadowDepth = 3, Opacity = 0.4, Color = Colors.Black },
            },
        };
        _pwMenu.IsOpen = true;
        SendPasswordState();
    }

    void SelectPasswordItem(int i)
    {
        _pwSel = i;
        for (int k = 0; k < _pwItems.Count; k++)
            _pwItems[k].Row.Background = k == i ? Themes.Brush("Subtle") : Brushes.Transparent;
        SendPasswordState();
    }

    void PasswordMenuKey(string key)
    {
        if (_pwMenu is not { IsOpen: true } || _pwItems.Count == 0) return;
        int n = _pwItems.Count;
        switch (key)
        {
            case "ArrowDown": SelectPasswordItem(_pwSel < 0 ? 0 : (_pwSel + 1) % n); break;
            case "ArrowUp": SelectPasswordItem(_pwSel < 0 ? n - 1 : (_pwSel + n - 1) % n); break;
            case "Enter": if (_pwSel >= 0) _pwItems[_pwSel].Act(); break;
            case "Escape": HidePasswordMenu(); break;
        }
    }

    void HidePasswordMenu()
    {
        if (_pwMenu == null) return;
        _pwMenu.IsOpen = false;
        _pwMenu = null;
        _pwItems.Clear();
        _pwSel = -1;
        SendPasswordState();
    }

    /// <summary>La pagina deve sapere se il menu è aperto (frecce e Invio vanno al menu, non alla pagina).</summary>
    void SendPasswordState()
    {
        if (_pwTab?.View.CoreWebView2 is not { } c) return;
        bool open = _pwMenu is { IsOpen: true };
        try { _ = c.ExecuteScriptAsync($"window.__lwPwState&&window.__lwPwState({(open ? "true" : "false")},{(open && _pwSel >= 0 ? "true" : "false")})"); } catch { }
        if (!open) _pwTab = null;
    }

    async void FillLogin(BrowserTab tab, string origin, SavedLogin l)
    {
        // Solo se la pagina è ancora quella del sito per cui si è aperto il menu
        if (tab.View.CoreWebView2 is not { } c || PasswordStore.OriginOf(c.Source) != origin) return;
        try
        {
            await c.ExecuteScriptAsync($"window.__lwPwFill&&window.__lwPwFill({JsonSerializer.Serialize(l.Username)},{JsonSerializer.Serialize(l.Password)},false)");
            App.Passwords.MarkUsed(l);
        }
        catch (Exception ex) { App.Log(ex); }
    }

    async void FillGenerated(BrowserTab tab, string origin, string pw)
    {
        if (tab.View.CoreWebView2 is not { } c || PasswordStore.OriginOf(c.Source) != origin) return;
        try
        {
            await c.ExecuteScriptAsync($"window.__lwPwFill&&window.__lwPwFill('',{JsonSerializer.Serialize(pw)},true)");
            Clipboard.SetText(pw); // per sicurezza anche negli appunti, finché non la si salva
        }
        catch (Exception ex) { App.Log(ex); }
    }

    // ================================================================== Salvare la password?

    void OnPasswordSubmitted(BrowserTab tab, string origin, string username, string password)
    {
        HidePasswordMenu();
        if (tab.IsPrivate || !App.Settings.OfferToSavePasswords || password.Length == 0 || App.Passwords.IsNever(origin)) return;
        // Accesso in due passaggi: il nome utente era nella pagina precedente
        if (username.Length == 0 && tab.PendingLogin is { } p && (DateTime.Now - p.At).TotalMinutes < 10 &&
            PasswordStore.BaseDomain(PasswordStore.HostOf(p.Origin)) == PasswordStore.BaseDomain(PasswordStore.HostOf(origin)))
            username = p.User;

        var same = App.Passwords.Find(origin, username);
        if (same != null && same.Password == password) { App.Passwords.MarkUsed(same); return; }
        SavedLogin? update = same;
        // Cambio password senza nome utente nel modulo: se il sito ha un solo account, è quello
        if (update == null && username.Length == 0)
        {
            var mine = App.Passwords.For(origin).Where(x => !x.Related).Select(x => x.Login).ToList();
            if (mine.Count == 1) update = mine[0];
        }
        ShowSavePrompt(tab, origin, username, password, update);
    }

    void ShowSavePrompt(BrowserTab tab, string origin, string username, string password, SavedLogin? update)
    {
        ClosePasswordPrompt();
        var panel = new StackPanel { Width = 330 };
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var close = new Button { Content = "", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 10, Width = 26, Height = 26, Style = (Style)FindResource("IconButton"), ToolTip = "Non ora" };
        close.Click += (_, _) => ClosePasswordPrompt();
        DockPanel.SetDock(close, Dock.Right);
        head.Children.Add(close);
        head.Children.Add(new TextBlock
        {
            Text = update != null ? "Aggiornare la password?" : "Salvare la password?", FontSize = 15, FontWeight = FontWeights.SemiBold,
            Foreground = Themes.Brush("TextStrong"), VerticalAlignment = VerticalAlignment.Center,
        });
        panel.Children.Add(head);
        panel.Children.Add(new TextBlock
        {
            Text = update != null ? $"Per {(update.Username.Length > 0 ? update.Username : "l'account")} su {PasswordStore.HostOf(origin)}" : PasswordStore.HostOf(origin),
            FontSize = 12, Foreground = Themes.Brush("TextDim"), Margin = new Thickness(0, 0, 0, 12), TextTrimming = TextTrimming.CharacterEllipsis,
        });

        TextBox Field(string text)
        {
            return new TextBox
            {
                Text = text, FontSize = 13, Padding = new Thickness(8, 6, 8, 6), BorderThickness = new Thickness(1),
                Background = Themes.Brush("FieldBg"), Foreground = Themes.Brush("TextMain"), BorderBrush = Themes.Brush("Line"), CaretBrush = Themes.Brush("TextStrong"),
            };
        }
        TextBlock Label(string t) => new() { Text = t, FontSize = 12, Foreground = Themes.Brush("TextDim"), Margin = new Thickness(0, 0, 0, 4) };

        var user = Field(update?.Username ?? username);
        if (update == null)
        {
            panel.Children.Add(Label("Nome utente"));
            panel.Children.Add(user);
        }
        panel.Children.Add(Label(update != null ? "Nuova password" : "Password"));
        bool shown = false;
        var pwText = new TextBlock { Text = new string('•', Math.Min(password.Length, 16)), FontSize = 13, Foreground = Themes.Brush("TextMain"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var eye = new Button { Content = "", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 13, Width = 30, Height = 28, Style = (Style)FindResource("IconButton"), ToolTip = "Mostra la password" };
        eye.Click += (_, _) =>
        {
            shown = !shown;
            pwText.Text = shown ? password : new string('•', Math.Min(password.Length, 16));
            pwText.FontFamily = shown ? new FontFamily("Cascadia Mono, Consolas") : FontFamily;
            eye.ToolTip = shown ? "Nascondi la password" : "Mostra la password";
        };
        var pwRow = new DockPanel();
        DockPanel.SetDock(eye, Dock.Right);
        pwRow.Children.Add(eye);
        pwRow.Children.Add(pwText);
        panel.Children.Add(new Border
        {
            Child = pwRow, Padding = new Thickness(8, 2, 2, 2), CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1),
            BorderBrush = Themes.Brush("Line"), Background = Themes.Brush("FieldBg"),
        });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        Button Btn(string text, bool primary, Action act)
        {
            var b = new Button { Content = text, Style = (Style)FindResource(primary ? "PrimaryButton" : "FlatButton"), Margin = new Thickness(8, 0, 0, 0) };
            b.Click += (_, _) => { ClosePasswordPrompt(); act(); };
            return b;
        }
        if (update == null)
            buttons.Children.Add(Btn("Mai per questo sito", false, () =>
            {
                App.Passwords.SetNever(origin, true);
                ShowToast("Per questo sito non ti chiederò più di salvare la password", "");
            }));
        buttons.Children.Add(Btn(update != null ? "Aggiorna" : "Salva", true, () =>
        {
            if (update != null) App.Passwords.Update(update, update.Origin, update.Username, password, update.Note);
            else
            {
                var u = user.Text.Trim();
                if (App.Passwords.Find(origin, u) is { } existing) App.Passwords.Update(existing, origin, u, password, existing.Note);
                else App.Passwords.Add(origin, u, password);
            }
            ShowToast(update != null ? "Password aggiornata" : "Password salvata", "", () => App.ShowSettings("passwords", this));
        }));
        panel.Children.Add(buttons);

        _pwPrompt = new Popup
        {
            PlacementTarget = AddressBar, Placement = PlacementMode.Bottom, VerticalOffset = 6,
            HorizontalOffset = Math.Max(0, AddressBar.ActualWidth - 330 - 40), AllowsTransparency = true, StaysOpen = true,
            Child = new Border
            {
                Child = panel, Padding = new Thickness(16, 12, 16, 16), Margin = new Thickness(10, 0, 10, 14), CornerRadius = new CornerRadius(12),
                Background = Themes.Brush("PanelBg"), BorderBrush = Themes.Brush("Line"), BorderThickness = new Thickness(1),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 4, Opacity = 0.45, Color = Colors.Black },
            },
            Tag = tab,
        };
        // Il nome utente si può correggere: il campo deve poter ricevere la tastiera (vedi ShowGroupEditor)
        user.PreviewMouseDown += (_, _) =>
        {
            if (PresentationSource.FromVisual(user) is HwndSource src) SetFocus(src.Handle);
        };
        _pwPrompt.IsOpen = true;
    }

    void ClosePasswordPrompt()
    {
        if (_pwPrompt != null) _pwPrompt.IsOpen = false;
        _pwPrompt = null;
    }

    /// <summary>Cambiando scheda o finestra i popup delle password si chiudono (i popup WPF stanno sopra a tutto).</summary>
    void ClosePasswordPopups(bool keepPromptFor = false)
    {
        HidePasswordMenu();
        if (!keepPromptFor || (_pwPrompt?.Tag is BrowserTab t && t != _active)) ClosePasswordPrompt();
    }
}
