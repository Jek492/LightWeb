using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using LightWeb.Data;
using Microsoft.Web.WebView2.Core;

namespace LightWeb;

public partial class SettingsWindow : Window
{
    static AppSettings S => App.Settings;
    bool _loading;
    string? _importPath;

    public SettingsWindow()
    {
        InitializeComponent();
        if (AppIcon.Current != null) Icon = AppIcon.Current;
        LoadValues();
        Nav.SelectedIndex = 0;
        RefreshDefaultBrowser();
        InitPasswords();
        App.Filters.Updated += OnFiltersUpdated;
        Closed += (_, _) => App.Filters.Updated -= OnFiltersUpdated;
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Themes.ApplyTitleBar(this); // barra del titolo chiara o scura come il tema
    }

    void OnFiltersUpdated() => Dispatcher.BeginInvoke(RefreshRuleCount);

    // ================================================================== Navigazione tra le sezioni

    IEnumerable<FrameworkElement> Sections => new FrameworkElement[]
        { SecGeneral, SecAppearance, SecSearch, SecShields, SecDownloads, SecBookmarks, SecExtensions, SecPasswords, SecHistory, SecImport, SecPrivacy, SecAbout };

    public void ShowSection(string tag)
    {
        var item = Nav.Items.OfType<ListBoxItem>().FirstOrDefault(i => (string)i.Tag == tag);
        if (item != null) Nav.SelectedItem = item;
    }

    void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Nav.SelectedItem is not ListBoxItem { Tag: string tag }) return;
        foreach (var s in Sections) s.Visibility = (string)s.Tag == tag ? Visibility.Visible : Visibility.Collapsed;
        ContentScroll.ScrollToTop();
        switch (tag)
        {
            case "general": RefreshDefaultBrowser(); break;
            case "search": RefreshKeywords(); break;
            case "shields": RefreshRuleCount(); RefreshShieldsDown(); break;
            case "downloads": DownloadDirText.Text = S.DownloadDir; break;
            case "bookmarks": RefreshBookmarks(); break;
            case "history": RefreshHistory(); break;
            case "passwords": _pwEditing = null; RefreshPasswords(); break;
            case "extensions": RefreshExtensions(); break;
            case "import": RefreshProfiles(); break;
            case "about": RefreshAbout(); break;
        }
    }

    void LoadValues()
    {
        _loading = true;
        HomePageBox.Text = S.HomePage;
        StartHomeRadio.IsChecked = S.Startup == StartupMode.HomePage;
        StartRestoreRadio.IsChecked = S.Startup == StartupMode.Restore;
        BookmarksBarCheck.IsChecked = S.ShowBookmarksBar;
        foreach (var rb in SleepPanel.Children.OfType<RadioButton>())
            rb.IsChecked = (string)rb.Tag == S.SleepTabsAfterMinutes.ToString();
        BuildAppearance();
        NightCheck.IsChecked = S.NightMode;
        NewTabShortcutsRadio.IsChecked = S.NewTabShortcuts;
        NewTabHomeRadio.IsChecked = !S.NewTabShortcuts;

        EnginesPanel.Children.Clear();
        foreach (var eng in SearchEngines.All)
        {
            var rb = new RadioButton { Content = eng.Name, GroupName = "engine", Tag = eng.Id, IsChecked = S.SearchEngine == eng.Id };
            rb.Checked += Engine_Checked;
            EnginesPanel.Children.Add(rb);
        }
        CustomEngineRadio.IsChecked = S.SearchEngine == "custom";
        CustomSearchBox.Text = S.CustomSearchUrl;
        CustomSearchBox.IsEnabled = S.SearchEngine == "custom";

        AdblockCheck.IsChecked = S.AdblockEnabled;
        CosmeticCheck.IsChecked = S.CosmeticFiltering;
        StrictTrackingCheck.IsChecked = S.StrictTracking;
        CookieRejectCheck.IsChecked = S.AutoRejectCookies;
        DownloadDirText.Text = S.DownloadDir;
        AskDownloadCheck.IsChecked = S.AskDownloadLocation;
        _loading = false;
    }

    static void Save() => App.NotifySettingsChanged();

    // ================================================================== Scorciatoie di ricerca

    void RefreshKeywords()
    {
        KeywordsPanel.Children.Clear();
        foreach (var k in S.SearchKeywords.ToList()) KeywordsPanel.Children.Add(KeywordRow(k));
    }

    FrameworkElement KeywordRow(SearchKeyword k)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        foreach (var w in new[] { new GridLength(70), new GridLength(150), new GridLength(1, GridUnitType.Star), new GridLength(36) })
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        TextBox Box(string text, int col, int max)
        {
            var b = new TextBox { Text = text, Style = (Style)FindResource("Field"), MaxLength = max, Margin = new Thickness(col == 0 ? 0 : 8, 0, 0, 0) };
            Grid.SetColumn(b, col);
            g.Children.Add(b);
            return b;
        }
        var key = Box(k.Keyword, 0, 12);
        var name = Box(k.Name, 1, 40);
        var url = Box(k.Url, 2, 500);
        void Commit()
        {
            k.Keyword = key.Text.Trim().Replace(" ", "");
            k.Name = name.Text.Trim().Length > 0 ? name.Text.Trim() : k.Keyword;
            k.Url = url.Text.Trim();
            url.ToolTip = k.Url.Contains("%s") ? null : "Manca %s: la scorciatoia non funziona finché non lo aggiungi";
            url.BorderBrush = k.Url.Contains("%s") || k.Url.Length == 0 ? (Brush)FindResource("Line") : Brushes.IndianRed;
            Save();
        }
        key.LostKeyboardFocus += (_, _) => Commit();
        name.LostKeyboardFocus += (_, _) => Commit();
        url.LostKeyboardFocus += (_, _) => Commit();
        var del = new Button { Content = "", FontFamily = (FontFamily)FindResource("Icons"), Style = (Style)FindResource("FlatButton"), Margin = new Thickness(6, 0, 0, 0), ToolTip = "Elimina", Padding = new Thickness(6) };
        del.Click += (_, _) => { S.SearchKeywords.Remove(k); Save(); RefreshKeywords(); };
        Grid.SetColumn(del, 3);
        g.Children.Add(del);
        return g;
    }

    void KeywordAdd_Click(object sender, RoutedEventArgs e)
    {
        var k = new SearchKeyword { Url = "https://" };
        S.SearchKeywords.Add(k);
        RefreshKeywords();
        if (KeywordsPanel.Children[^1] is Grid g && g.Children[0] is TextBox box) box.Focus();
    }

    void KeywordReset_Click(object sender, RoutedEventArgs e)
    {
        S.SearchKeywords = SearchKeyword.Defaults();
        Save();
        RefreshKeywords();
    }

    // ================================================================== Generale

    void RefreshDefaultBrowser()
    {
        bool isDefault = DefaultBrowser.IsDefault;
        DefaultBrowserText.Text = isDefault
            ? "LightWeb è il tuo browser predefinito: i link delle altre app si aprono qui."
            : "I link di posta, chat e documenti si aprono in un altro browser. Windows ti farà scegliere LightWeb per i link (HTTP e HTTPS) e i file .html.";
        DefaultBrowserButton.Visibility = isDefault ? Visibility.Collapsed : Visibility.Visible;
    }

    void DefaultBrowser_Click(object sender, RoutedEventArgs e)
    {
        DefaultBrowser.MakeDefault();
        // Quando si torna qui da Impostazioni di Windows, lo stato si aggiorna
        Activated -= OnBackFromWindows;
        Activated += OnBackFromWindows;
    }

    void OnBackFromWindows(object? sender, EventArgs e) => RefreshDefaultBrowser();

    void HomePage_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        var v = HomePageBox.Text.Trim();
        if (v.Length == 0) v = "https://www.google.com";
        if (!v.Contains("://")) v = "https://" + v;
        HomePageBox.Text = v;
        if (v == S.HomePage) return;
        S.HomePage = v;
        Save();
    }

    void Startup_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        S.Startup = StartRestoreRadio.IsChecked == true ? StartupMode.Restore : StartupMode.HomePage;
        Save();
    }

    // ================================================================== Aspetto

    void BuildAppearance()
    {
        ThemePanel.Children.Clear();
        foreach (var t in Themes.All.Concat(Themes.Custom))
        {
            // Anteprima: barra del titolo e barra degli strumenti del tema
            var preview = new Border
            {
                Width = 120, Height = 64, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
                BorderBrush = Themes.Brush("Line"), Background = Hex(t.ToolbarBg), ClipToBounds = true,
                Child = new StackPanel
                {
                    Children =
                    {
                        new Border { Height = 18, Background = Hex(t.TitleBg), CornerRadius = new CornerRadius(7, 7, 0, 0) },
                        new Border { Height = 10, Margin = new Thickness(10, 8, 10, 0), CornerRadius = new CornerRadius(5), Background = Hex(t.FieldBg) },
                        new Border { Height = 4, Width = 44, Margin = new Thickness(10, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left,
                                     CornerRadius = new CornerRadius(2), Background = Themes.Brush("Accent") },
                    },
                },
            };
            var rb = new RadioButton
            {
                GroupName = "theme", Tag = t.Id, IsChecked = S.Theme == t.Id, Margin = new Thickness(0, 4, 18, 4),
                Content = new StackPanel { Children = { preview, new TextBlock { Text = t.Name, Margin = new Thickness(0, 6, 0, 0) } } },
            };
            rb.Checked += Theme_Checked;
            if (t.Id.StartsWith("custom-"))
            {
                rb.ToolTip = "Tema personalizzato · doppio clic per modificarlo";
                rb.MouseDoubleClick += (_, _) => EditCustomTheme(t.Id);
            }
            ThemePanel.Children.Add(rb);
        }
        bool isCustom = S.CustomThemes.Any(c => c.Id == S.Theme);
        CustomThemeEditButton.Visibility = CustomThemeDeleteButton.Visibility = isCustom ? Visibility.Visible : Visibility.Collapsed;

        AccentPanel.Children.Clear();
        var accents = Themes.Accents.ToList();
        // Il colore libero compare come voce in più ("Personalizzato"), sempre ultima
        accents.Add(Themes.IsCustomAccent(S.Accent) ? Themes.FindAccent(S.Accent) with { Id = S.Accent } : new Themes.AccentColor("pick", "Personalizzato…", "#808080"));
        foreach (var a in accents)
        {
            var rb = new RadioButton
            {
                GroupName = "accent", Tag = a.Id, IsChecked = S.Accent == a.Id, Margin = new Thickness(0, 4, 18, 4),
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        new System.Windows.Shapes.Ellipse { Width = 16, Height = 16, Fill = Hex(a.Hex), Margin = new Thickness(0, 0, 7, 0) },
                        new TextBlock { Text = a.Name, VerticalAlignment = VerticalAlignment.Center },
                    },
                },
            };
            if (a.Id == "pick" || Themes.IsCustomAccent(a.Id))
            {
                rb.ToolTip = "Scegli un colore qualsiasi";
                rb.Click += (_, _) => PickCustomAccent(); // anche se è già selezionato: si cambia colore
            }
            else rb.Checked += Accent_Checked;
            AccentPanel.Children.Add(rb);
        }
    }

    static Brush Hex(string hex) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));

    void Theme_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not RadioButton { Tag: string id } || S.Theme == id) return;
        S.Theme = id;
        // Un tema personalizzato porta con sé il suo colore d'accento
        if (S.CustomThemes.FirstOrDefault(c => c.Id == id) is { } ct) S.Accent = ct.Accent;
        Save();
        Dispatcher.BeginInvoke(RebuildAppearance); // anteprime con i nuovi colori
    }

    void Accent_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not RadioButton { Tag: string id } || S.Accent == id) return;
        S.Accent = id;
        Save();
        Dispatcher.BeginInvoke(RebuildAppearance);
    }

    void PickCustomAccent()
    {
        if (_loading) return;
        var start = Themes.FindAccent(S.Accent).Hex;
        if (ColorPicker.Pick(this, start) is { } hex && hex != S.Accent)
        {
            S.Accent = hex;
            if (S.CustomThemes.FirstOrDefault(c => c.Id == S.Theme) is { } ct) ct.Accent = hex;
            Save();
        }
        Dispatcher.BeginInvoke(RebuildAppearance); // anche se annullato: la selezione torna giusta
    }

    void CustomThemeNew_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new CustomThemeDialog(this, null);
        if (dlg.ShowDialog() != true) return;
        S.CustomThemes.Add(dlg.Result);
        S.Theme = dlg.Result.Id;
        S.Accent = dlg.Result.Accent;
        Save();
        RebuildAppearance();
    }

    void CustomThemeEdit_Click(object sender, RoutedEventArgs e) => EditCustomTheme(S.Theme);

    void EditCustomTheme(string id)
    {
        var i = S.CustomThemes.FindIndex(c => c.Id == id);
        if (i < 0) return;
        var dlg = new CustomThemeDialog(this, S.CustomThemes[i]);
        if (dlg.ShowDialog() != true) return;
        S.CustomThemes[i] = dlg.Result;
        if (S.Theme == id) S.Accent = dlg.Result.Accent;
        Save();
        Dispatcher.BeginInvoke(RebuildAppearance);
    }

    void CustomThemeDelete_Click(object sender, RoutedEventArgs e)
    {
        var ct = S.CustomThemes.FirstOrDefault(c => c.Id == S.Theme);
        if (ct == null) return;
        if (MessageBox.Show(this, $"Eliminare il tema \"{ct.Name}\"?", "LightWeb", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        S.CustomThemes.Remove(ct);
        S.Theme = Themes.Current.Dark ? "dark" : "light";
        Save();
        RebuildAppearance();
    }

    void RebuildAppearance()
    {
        _loading = true;
        BuildAppearance();
        _loading = false;
    }

    void Night_Click(object sender, RoutedEventArgs e)
    {
        S.NightMode = NightCheck.IsChecked == true;
        Save();
    }

    void NewTab_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        S.NewTabShortcuts = NewTabShortcutsRadio.IsChecked == true;
        Save();
    }

    void Sleep_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not RadioButton { Tag: string tag }) return;
        S.SleepTabsAfterMinutes = int.Parse(tag);
        Save();
    }

    void BookmarksBar_Click(object sender, RoutedEventArgs e)
    {
        S.ShowBookmarksBar = BookmarksBarCheck.IsChecked == true;
        Save();
    }

    // ================================================================== Motore di ricerca

    void Engine_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not RadioButton { Tag: string id }) return;
        S.SearchEngine = id;
        CustomSearchBox.IsEnabled = id == "custom";
        if (id == "custom") CustomSearchBox.Focus();
        Save();
    }

    void CustomSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        var v = CustomSearchBox.Text.Trim();
        bool ok = v.Contains("%s") && Uri.TryCreate(v.Replace("%s", "x"), UriKind.Absolute, out var u) && u.Scheme is "http" or "https";
        CustomSearchHint.Foreground = ok || v.Length == 0 ? (Brush)FindResource("TextDim") : Brushes.IndianRed;
        if (!ok) return;
        S.CustomSearchUrl = v;
        Save();
    }

    // ================================================================== Protezione

    void Shields_Click(object sender, RoutedEventArgs e)
    {
        S.AdblockEnabled = AdblockCheck.IsChecked == true;
        S.CosmeticFiltering = CosmeticCheck.IsChecked == true;
        S.StrictTracking = StrictTrackingCheck.IsChecked == true;
        S.AutoRejectCookies = CookieRejectCheck.IsChecked == true;
        Save();
    }

    void RefreshRuleCount() =>
        RuleCountText.Text = App.Filters.IsLoading ? "Aggiornamento in corso…" : $"{App.Filters.RuleCount:N0} regole attive · si aggiornano da sole ogni 4 giorni";

    async void UpdateLists_Click(object sender, RoutedEventArgs e)
    {
        RuleCountText.Text = "Aggiornamento in corso…";
        await App.Filters.LoadAsync(forceUpdate: true);
        RefreshRuleCount();
    }

    void RefreshShieldsDown()
    {
        var sites = S.ShieldsDownSites.OrderBy(x => x).ToList();
        ShieldsDownList.ItemsSource = sites;
        ShieldsDownEmpty.Visibility = sites.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void ShieldsDownRemove_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string site) return;
        S.ShieldsDownSites.Remove(site);
        Save();
        RefreshShieldsDown();
    }

    // ================================================================== Download

    void DownloadDirChange_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Scegli la cartella dei download",
            InitialDirectory = Directory.Exists(S.DownloadDir) ? S.DownloadDir : KnownFolders.Downloads,
        };
        if (dlg.ShowDialog(this) != true) return;
        S.DownloadDir = dlg.FolderName;
        DownloadDirText.Text = S.DownloadDir;
        Save();
    }

    void DownloadDirOpen_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(S.DownloadDir);
        Shell(S.DownloadDir);
    }

    void AskDownload_Click(object sender, RoutedEventArgs e)
    {
        S.AskDownloadLocation = AskDownloadCheck.IsChecked == true;
        Save();
    }

    // ================================================================== Preferiti

    void RefreshBookmarks()
    {
        var q = BookmarkSearch.Text.Trim();
        BookmarkSearchHint.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var all = App.Bookmarks.Rows()
            .Where(r => q.Length == 0 || r.Title.Contains(q, StringComparison.OrdinalIgnoreCase) || (r.Node.Url ?? "").Contains(q, StringComparison.OrdinalIgnoreCase))
            .ToList();
        BookmarkList.ItemsSource = all.Take(400).ToList();
        BookmarksEmpty.Visibility = all.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        BookmarksMore.Text = all.Count > 400 ? $"Mostrati 400 di {all.Count}: usa la ricerca per trovare gli altri." : "";
        BookmarksMore.Visibility = all.Count > 400 ? Visibility.Visible : Visibility.Collapsed;
    }

    void BookmarkSearch_TextChanged(object sender, TextChangedEventArgs e) => RefreshBookmarks();

    void BookmarkRow_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is BookmarkRow r && r.Node.Url != null) App.OpenUrl(r.Node.Url);
    }

    void BookmarkDelete_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not BookmarkRow r) return;
        App.Bookmarks.Remove(r.Node, r.Parent);
        RefreshBookmarks();
    }

    void BookmarksImportHtml_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Importa preferiti", Filter = "Preferiti HTML|*.html;*.htm|Tutti i file|*.*" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            int n = BraveImporter.ImportHtml(dlg.FileName, App.Bookmarks);
            MessageBox.Show(this, $"Importati {n} preferiti.", "LightWeb", MessageBoxButton.OK, MessageBoxImage.Information);
            RefreshBookmarks();
        }
        catch (Exception ex)
        {
            App.Log(ex);
            MessageBox.Show(this, "Il file non sembra un file di preferiti valido.", "LightWeb", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    void BookmarksExport_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Esporta preferiti",
            FileName = $"preferiti_lightweb_{DateTime.Now:yyyy-MM-dd}.html",
            Filter = "Preferiti HTML|*.html",
        };
        if (dlg.ShowDialog(this) != true) return;
        App.Bookmarks.ExportHtml(dlg.FileName);
    }

    // ================================================================== Cronologia

    async void RefreshHistory()
    {
        var q = HistorySearch.Text.Trim();
        HistorySearchHint.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var items = await Task.Run(() => App.History.Recent(q, 300));
        if (q != HistorySearch.Text.Trim()) return;
        HistoryList.ItemsSource = items;
        HistoryEmpty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void HistorySearch_TextChanged(object sender, TextChangedEventArgs e) => RefreshHistory();

    void HistoryRow_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is HistoryEntry h) App.OpenUrl(h.Url);
    }

    void HistoryDelete_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not HistoryEntry h) return;
        App.History.Delete(h.Url);
        RefreshHistory();
    }

    void HistoryClear_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Cancellare tutta la cronologia?", "LightWeb", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        App.History.Clear();
        RefreshHistory();
    }

    // ================================================================== Importa da Brave

    void RefreshProfiles(string? select = null)
    {
        ProfilesPanel.Children.Clear();
        var profiles = BraveImporter.FindProfiles();
        if (select != null && !profiles.Any(p => p.Path == select))
            profiles.Insert(0, new BraveProfile($"Backup: {select}", select));

        NoBraveText.Visibility = profiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var p in profiles)
        {
            var rb = new RadioButton { Content = p.Name, GroupName = "profile", Tag = p.Path, ToolTip = p.Path };
            rb.Checked += (_, _) => _importPath = p.Path;
            ProfilesPanel.Children.Add(rb);
        }
        var toSelect = ProfilesPanel.Children.OfType<RadioButton>()
            .FirstOrDefault(r => (string)r.Tag == (select ?? _importPath)) ?? ProfilesPanel.Children.OfType<RadioButton>().FirstOrDefault();
        if (toSelect != null) toSelect.IsChecked = true;
        else _importPath = null;
        ImportBtn.IsEnabled = _importPath != null;
    }

    void ImportPickFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Scegli la cartella del profilo Brave (o la cartella User Data)" };
        if (dlg.ShowDialog(this) != true) return;
        var dir = dlg.FolderName;

        if (BraveImporter.IsProfileFolder(dir)) { RefreshProfiles(dir); return; }

        // È stata scelta una cartella "User Data": si cerca il profilo dentro.
        var inner = BraveImporter.FindProfiles(dir);
        if (inner.Count > 0) { RefreshProfiles(inner[0].Path); return; }

        MessageBox.Show(this, "In questa cartella non ci sono i file di un profilo Brave (Bookmarks o History).",
            "LightWeb", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    async void Import_Click(object sender, RoutedEventArgs e)
    {
        if (_importPath == null) return;
        var path = _importPath;
        ImportBtn.IsEnabled = false;
        ImportStatus.Foreground = (Brush)FindResource("TextDim");
        ImportStatus.Text = "Importazione in corso…";
        var parts = new List<string>();
        try
        {
            if (ImportBookmarksCheck.IsChecked == true)
                parts.Add($"{BraveImporter.ImportBookmarks(path, App.Bookmarks)} preferiti");
            if (ImportHistoryCheck.IsChecked == true)
                parts.Add($"{await Task.Run(() => BraveImporter.ImportHistory(path, App.History))} pagine della cronologia");
            ImportStatus.Foreground = (Brush)FindResource("Accent");
            ImportStatus.Text = parts.Count > 0 ? "Fatto: importati " + string.Join(" e ", parts) + "." : "Scegli cosa importare.";
        }
        catch (IOException ex)
        {
            App.Log(ex);
            ImportStatus.Foreground = Brushes.IndianRed;
            ImportStatus.Text = "Non riesco a leggere i file del profilo: chiudi Brave e riprova.";
        }
        catch (Exception ex)
        {
            App.Log(ex);
            ImportStatus.Foreground = Brushes.IndianRed;
            ImportStatus.Text = "Importazione non riuscita: " + ex.Message;
        }
        finally { ImportBtn.IsEnabled = true; }
    }

    // ================================================================== Privacy

    async void ClearData_Click(object sender, RoutedEventArgs e)
    {
        CoreWebView2BrowsingDataKinds kinds = 0;
        if (ClearHistoryCheck.IsChecked == true) { kinds |= CoreWebView2BrowsingDataKinds.BrowsingHistory; App.History.Clear(); }
        if (ClearCookiesCheck.IsChecked == true) kinds |= CoreWebView2BrowsingDataKinds.AllSite;
        if (ClearCacheCheck.IsChecked == true) kinds |= CoreWebView2BrowsingDataKinds.DiskCache | CoreWebView2BrowsingDataKinds.CacheStorage;
        if (ClearDownloadsCheck.IsChecked == true) { kinds |= CoreWebView2BrowsingDataKinds.DownloadHistory; App.Downloads.ClearFinished(); }
        if (ClearPasswordsCheck.IsChecked == true) kinds |= CoreWebView2BrowsingDataKinds.PasswordAutosave;

        if (kinds != 0)
        {
            var profile = App.GetProfile();
            if (profile == null) { ClearStatus.Text = "Apri una finestra di LightWeb e riprova."; return; }
            ClearStatus.Text = "Cancellazione in corso…";
            try { await profile.ClearBrowsingDataAsync(kinds); }
            catch (Exception ex) { App.Log(ex); ClearStatus.Text = "Non riuscito: " + ex.Message; return; }
        }
        ClearStatus.Text = "Dati cancellati.";
    }

    void OpenPrivate_Click(object sender, RoutedEventArgs e) => App.OpenWindow(true);

    // ================================================================== Informazioni

    async void RefreshAbout()
    {
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        VersionText.Text = $"Versione {v?.ToString(3)}";
        DataDirText.Text = "Dati: " + AppSettings.Dir;
        if (Updater.IsReady) ShowUpdateReady();
        try
        {
            var env = await App.GetEnvironmentAsync();
            EngineText.Text = $"Motore Chromium (Microsoft WebView2) {env.BrowserVersionString}";
        }
        catch { EngineText.Text = "Motore WebView2 non disponibile"; }
    }

    void OpenDataDir_Click(object sender, RoutedEventArgs e) => Shell(AppSettings.Dir);

    async void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        CheckUpdateBtn.IsEnabled = false;
        UpdateStatusText.Text = "Controllo in corso…";
        var progress = new Progress<int>(p => UpdateStatusText.Text = $"Download della nuova versione… {p}%");
        var result = await Updater.CheckNowAsync(progress);
        CheckUpdateBtn.IsEnabled = true;
        switch (result)
        {
            case Updater.Result.Ready: ShowUpdateReady(); break;
            case Updater.Result.UpToDate:
                UpdateStatusText.Text = $"LightWeb è aggiornato (versione {Updater.CurrentVersion})."; break;
            case Updater.Result.NotInstalled:
                UpdateStatusText.Text = "Questa copia non è installata con l'installer (per esempio è la cartella publish): gli aggiornamenti automatici non sono disponibili."; break;
            default:
                UpdateStatusText.Text = "Controllo non riuscito: verifica la connessione e riprova."; break;
        }
    }

    void ShowUpdateReady()
    {
        UpdateStatusText.Text = $"È pronta la versione {Updater.PendingVersion}. Riavvia per installarla (le schede vengono riaperte), " +
                                "oppure verrà installata alla chiusura di LightWeb.";
        RestartUpdateBtn.Visibility = Visibility.Visible;
        CheckUpdateBtn.Visibility = Visibility.Collapsed;
    }

    void RestartUpdate_Click(object sender, RoutedEventArgs e) => Updater.RestartNow();

    static void Shell(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { App.Log(ex); }
    }
}
