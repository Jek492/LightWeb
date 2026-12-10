using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LightWeb.Data;
using Microsoft.Win32;

namespace LightWeb;

/// <summary>Impostazioni → Password: elenco, ricerca, modifica, import/export CSV e controllo delle password.</summary>
public partial class SettingsWindow
{
    static readonly HttpClient PwnedHttp = CreatePwnedClient();
    static HttpClient CreatePwnedClient()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("LightWeb");
        h.DefaultRequestHeaders.Add("Add-Padding", "true"); // risposte di lunghezza uniforme
        return h;
    }

    /// <summary>Esito dell'ultimo controllo, per accesso (id → avvisi).</summary>
    readonly Dictionary<string, List<string>> _pwIssues = new();
    readonly HashSet<string> _pwShown = new();
    string? _pwEditing; // id dell'accesso in modifica ("" = nuovo)
    bool _pwSelf;      // modifica fatta da qui: niente ridisegno dall'evento Changed

    void InitPasswords()
    {
        OfferSaveCheck.IsChecked = S.OfferToSavePasswords;
        App.Passwords.Changed += OnPasswordsChanged;
        Closed += (_, _) => App.Passwords.Changed -= OnPasswordsChanged;
    }

    void OnPasswordsChanged()
    {
        if (_pwSelf || SecPasswords.Visibility != Visibility.Visible || _pwEditing != null) return;
        Dispatcher.BeginInvoke(RefreshPasswords);
    }

    void OfferSave_Click(object sender, RoutedEventArgs e)
    {
        S.OfferToSavePasswords = OfferSaveCheck.IsChecked == true;
        Save();
    }

    void PasswordSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        PasswordSearchHint.Visibility = PasswordSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshPasswords();
    }

    void RefreshPasswords()
    {
        PasswordsPanel.Children.Clear();
        var q = PasswordSearch.Text.Trim();
        var all = App.Passwords.Logins;
        var list = all
            .Where(l => q.Length == 0 || l.Origin.Contains(q, StringComparison.OrdinalIgnoreCase) || l.Username.Contains(q, StringComparison.OrdinalIgnoreCase) || l.Note.Contains(q, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(l => _pwIssues.ContainsKey(l.Id)).ThenBy(l => l.Site, StringComparer.OrdinalIgnoreCase).ThenBy(l => l.Username)
            .ToList();
        if (_pwEditing == "") PasswordsPanel.Children.Add(PasswordEditor(null));
        foreach (var l in list) PasswordsPanel.Children.Add(l.Id == _pwEditing ? PasswordEditor(l) : PasswordRow(l));
        PasswordsEmpty.Visibility = all.Count == 0 && _pwEditing != "" ? Visibility.Visible : Visibility.Collapsed;
        PasswordsEmpty.Text = all.Count == 0
            ? "Nessuna password salvata. Quando accedi a un sito, LightWeb ti chiederà se salvarla; puoi anche importarle da un file CSV."
            : "";
        if (all.Count > 0 && list.Count == 0 && _pwEditing != "")
        {
            PasswordsEmpty.Text = "Nessun risultato.";
            PasswordsEmpty.Visibility = Visibility.Visible;
        }

        NeverPanel.Children.Clear();
        foreach (var o in App.Passwords.Never.OrderBy(x => x))
        {
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            var del = SmallButton("", "Togli dall'elenco: LightWeb tornerà a proporre di salvare");
            del.Click += (_, _) => { App.Passwords.SetNever(o, false); RefreshPasswords(); };
            DockPanel.SetDock(del, Dock.Right);
            row.Children.Add(del);
            row.Children.Add(new TextBlock { Text = PasswordStore.HostOf(o), FontSize = 13, Foreground = (Brush)FindResource("TextMain"), VerticalAlignment = VerticalAlignment.Center });
            NeverPanel.Children.Add(row);
        }
        NeverCard.Visibility = App.Passwords.Never.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    Button SmallButton(string glyph, string tip)
    {
        return new Button
        {
            Content = glyph, FontFamily = (FontFamily)FindResource("Icons"), Style = (Style)FindResource("IconButton"),
            Width = 30, Height = 30, FontSize = 12, ToolTip = tip, Margin = new Thickness(2, 0, 0, 0),
        };
    }

    FrameworkElement PasswordRow(SavedLogin l)
    {
        var row = new Border { Style = (Style)FindResource("ListRow") };
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        var site = new StackPanel { Orientation = Orientation.Horizontal };
        site.Children.Add(new TextBlock { Text = l.Host, FontSize = 13, Foreground = (Brush)FindResource("TextMain"), TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = l.Origin });
        if (_pwIssues.TryGetValue(l.Id, out var issues))
            site.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0x33, 0xE0, 0x5A, 0x4F)), CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 0, 6, 1), Margin = new Thickness(8, 0, 0, 0),
                Child = new TextBlock { Text = string.Join(" · ", issues), FontSize = 11, Foreground = new SolidColorBrush(Color.FromRgb(0xF0, 0x7A, 0x70)) },
            });
        left.Children.Add(site);
        left.Children.Add(new TextBlock
        {
            Text = (l.Username.Length > 0 ? l.Username : "(senza nome utente)") + (l.Note.Length > 0 ? "  ·  " + l.Note : ""),
            FontSize = 12, Foreground = (Brush)FindResource("TextDim"), TextTrimming = TextTrimming.CharacterEllipsis,
        });
        g.Children.Add(left);

        bool shown = _pwShown.Contains(l.Id);
        var pw = new TextBlock
        {
            Text = shown ? l.Password : "••••••••••", FontSize = 13, Foreground = (Brush)FindResource("TextMain"), VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, FontFamily = shown ? new FontFamily("Cascadia Mono, Consolas") : FontFamily,
        };
        Grid.SetColumn(pw, 1);
        g.Children.Add(pw);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        var eye = SmallButton(shown ? "" : "", shown ? "Nascondi la password" : "Mostra la password");
        eye.Click += (_, _) => { if (!_pwShown.Remove(l.Id)) _pwShown.Add(l.Id); RefreshPasswords(); };
        var copy = SmallButton("", "Copia la password");
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(l.Password); copy.ToolTip = "Copiata"; } catch { }
        };
        var copyUser = SmallButton("", "Copia il nome utente");
        copyUser.Click += (_, _) => { try { Clipboard.SetText(l.Username); } catch { } };
        copyUser.IsEnabled = l.Username.Length > 0;
        var edit = SmallButton("", "Modifica");
        edit.Click += (_, _) => { _pwEditing = l.Id; RefreshPasswords(); };
        var del = SmallButton("", "Elimina");
        del.Click += (_, _) =>
        {
            if (MessageBox.Show(this, $"Eliminare la password di {(l.Username.Length > 0 ? l.Username : "questo account")} su {l.Host}?", "Password",
                    MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
            _pwSelf = true;
            App.Passwords.Remove(l);
            _pwSelf = false;
            _pwIssues.Remove(l.Id);
            RefreshPasswords();
        };
        foreach (var b in new[] { eye, copy, copyUser, edit, del }) buttons.Children.Add(b);
        Grid.SetColumn(buttons, 2);
        g.Children.Add(buttons);
        row.Child = g;
        return row;
    }

    /// <summary>Modifica (o aggiunta, con <paramref name="l"/> null) di un accesso.</summary>
    FrameworkElement PasswordEditor(SavedLogin? l)
    {
        var box = new Border
        {
            Padding = new Thickness(12), CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 2, 0, 6),
            Background = (Brush)FindResource("Subtle"),
        };
        var p = new StackPanel();
        TextBox Field(string label, string text, bool mono = false)
        {
            p.Children.Add(new TextBlock { Text = label, FontSize = 12, Foreground = (Brush)FindResource("TextDim"), Margin = new Thickness(0, 6, 0, 4) });
            var t = new TextBox { Text = text, Style = (Style)FindResource("Field") };
            if (mono) t.FontFamily = new FontFamily("Cascadia Mono, Consolas");
            p.Children.Add(t);
            return t;
        }
        var site = Field("Sito", l != null ? l.Origin : "https://");
        var user = Field("Nome utente", l?.Username ?? "");
        var pass = Field("Password", l?.Password ?? "", mono: true);
        var gen = new Button { Content = "Genera una password sicura", Style = (Style)FindResource("FlatButton"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) };
        gen.Click += (_, _) => pass.Text = PasswordStore.Generate();
        p.Children.Add(gen);
        var note = Field("Nota (facoltativa)", l?.Note ?? "");
        var error = new TextBlock { Foreground = new SolidColorBrush(Color.FromRgb(0xF0, 0x7A, 0x70)), FontSize = 12, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
        p.Children.Add(error);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var cancel = new Button { Content = "Annulla", Style = (Style)FindResource("FlatButton") };
        cancel.Click += (_, _) => { _pwEditing = null; RefreshPasswords(); };
        var ok = new Button { Content = "Salva", Style = (Style)FindResource("PrimaryButton"), Margin = new Thickness(8, 0, 0, 0) };
        ok.Click += (_, _) =>
        {
            var s = site.Text.Trim();
            if (!s.Contains("://")) s = "https://" + s;
            var origin = PasswordStore.OriginOf(s);
            string? problem = origin.Length == 0 ? "Scrivi l'indirizzo del sito, es. https://example.com"
                : pass.Text.Length == 0 ? "La password è vuota"
                : App.Passwords.Find(origin, user.Text.Trim()) is { } other && other != l ? "Per questo sito c'è già una password con questo nome utente"
                : null;
            if (problem != null) { error.Text = problem; error.Visibility = Visibility.Visible; return; }
            _pwSelf = true;
            if (l != null) App.Passwords.Update(l, origin, user.Text.Trim(), pass.Text, note.Text.Trim());
            else App.Passwords.Add(origin, user.Text.Trim(), pass.Text, note.Text.Trim());
            _pwSelf = false;
            if (l != null) _pwIssues.Remove(l.Id);
            _pwEditing = null;
            RefreshPasswords();
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        p.Children.Add(buttons);
        box.Child = p;
        box.Loaded += (_, _) => { var first = l == null ? site : pass; first.Focus(); first.CaretIndex = first.Text.Length; };
        box.KeyDown += (_, e) => { if (e.Key == Key.Escape) { _pwEditing = null; RefreshPasswords(); e.Handled = true; } };
        return box;
    }

    void PasswordAdd_Click(object sender, RoutedEventArgs e)
    {
        _pwEditing = "";
        PasswordSearch.Text = "";
        RefreshPasswords();
    }

    void PasswordImport_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "Importa password", Filter = "File CSV (*.csv)|*.csv|Tutti i file|*.*" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            _pwSelf = true;
            int n = App.Passwords.ImportCsv(dlg.FileName);
            _pwSelf = false;
            RefreshPasswords();
            if (MessageBox.Show(this,
                    (n == 0 ? "Nessuna password nuova da importare." : n == 1 ? "Importata 1 password." : $"Importate {n} password.") +
                    "\n\nIl file contiene le password in chiaro: vuoi eliminarlo adesso?",
                    "Password", MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
                System.IO.File.Delete(dlg.FileName);
        }
        catch (Exception ex)
        {
            _pwSelf = false;
            MessageBox.Show(this, "Il file non si può importare: " + ex.Message, "Password", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    void PasswordExport_Click(object sender, RoutedEventArgs e)
    {
        if (App.Passwords.Logins.Count == 0) return;
        if (MessageBox.Show(this,
                "Il file conterrà tutte le password in chiaro: chiunque lo apra può leggerle. Tienilo in un posto sicuro e cancellalo appena hai finito.",
                "Esporta password", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
        var dlg = new SaveFileDialog { Title = "Esporta password", FileName = "LightWeb Password.csv", Filter = "File CSV (*.csv)|*.csv" };
        if (dlg.ShowDialog(this) != true) return;
        try { App.Passwords.ExportCsv(dlg.FileName); }
        catch (Exception ex) { MessageBox.Show(this, "Esportazione non riuscita: " + ex.Message, "Password", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    /// <summary>Password deboli, usate su più siti e trovate nelle violazioni note (Have I Been Pwned, senza inviare la password).</summary>
    async void PasswordCheck_Click(object sender, RoutedEventArgs e)
    {
        var logins = App.Passwords.Logins.ToList();
        if (logins.Count == 0) return;
        var button = (Button)sender;
        button.IsEnabled = false;
        PasswordCheckCard.Visibility = Visibility.Visible;
        PasswordCheckTitle.Text = "Controllo in corso…";
        PasswordCheckText.Text = "";
        _pwIssues.Clear();
        void Flag(SavedLogin l, string what)
        {
            if (!_pwIssues.TryGetValue(l.Id, out var list)) _pwIssues[l.Id] = list = new();
            list.Add(what);
        }

        int weak = 0, reused = 0, pwned = 0;
        bool offline = false;
        foreach (var grp in logins.GroupBy(l => l.Password).Where(g => g.Select(l => l.Site).Distinct().Count() > 1))
            foreach (var l in grp) { Flag(l, "usata su più siti"); reused++; }
        foreach (var l in logins.Where(l => PasswordStore.IsWeak(l.Password))) { Flag(l, "debole"); weak++; }
        foreach (var grp in logins.GroupBy(l => l.Password))
        {
            try
            {
                int n = await PasswordStore.PwnedCount(PwnedHttp, grp.Key);
                if (n > 0) foreach (var l in grp) { Flag(l, "trovata in violazioni"); pwned++; }
            }
            catch { offline = true; break; }
        }

        button.IsEnabled = true;
        int problems = _pwIssues.Count;
        PasswordCheckTitle.Text = problems == 0 ? "Tutto a posto" : problems == 1 ? "1 password da cambiare" : $"{problems} password da cambiare";
        var parts = new List<string>();
        if (pwned > 0) parts.Add(pwned == 1 ? "1 trovata in violazioni di dati note: cambiala per prima" : $"{pwned} trovate in violazioni di dati note: cambiale per prime");
        if (reused > 0) parts.Add($"{reused} usate su più siti");
        if (weak > 0) parts.Add(weak == 1 ? "1 debole (corta o facile da indovinare)" : $"{weak} deboli (corte o facili da indovinare)");
        PasswordCheckText.Text = (problems == 0 ? "Nessuna password debole, ripetuta o trovata nelle violazioni note." : string.Join(" · ", parts) + (problems == 1 ? ". È in cima all'elenco." : ". Sono in cima all'elenco."))
            + (offline ? "\nIl controllo delle violazioni non è riuscito (sei offline?)." : "")
            + "\nPer il controllo delle violazioni si inviano solo i primi 5 caratteri dell'impronta della password, mai la password.";
        PasswordSearch.Text = "";
        RefreshPasswords();
    }
}
