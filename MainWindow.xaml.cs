using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using LightWeb.AdBlock;
using LightWeb.Data;
using LightWeb.Downloads;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace LightWeb;

public sealed record Suggestion(string Glyph, string Title, string Sub, string Url);

public partial class MainWindow : Window
{
    readonly ObservableCollection<BrowserTab> _tabs = new();
    readonly ObservableCollection<Suggestion> _suggestions = new();
    readonly Stack<string> _closedTabs = new();
    readonly List<string> _startUrls;
    BrowserTab? _active;
    CoreWebView2Environment? _env;
    WindowState _stateBeforeFullscreen;
    bool _fullscreen, _addressDirty;
    const double ResizeEdge = 6; // uguale a ResizeBorderThickness in MainWindow.xaml
    int _suggestVersion;

    public bool IsPrivate { get; }
    public CoreWebView2? AnyCore => _tabs.Select(t => t.View.CoreWebView2).FirstOrDefault(c => c != null);

    static AppSettings Settings => App.Settings;

    // Colori presi dal tema corrente (cambiano con il tema)
    static Brush ShieldOn => Themes.Brush("Accent");
    static Brush ShieldOff => Themes.Brush("TextFaint");
    static Brush IconDim => Themes.Brush("TextDim");
    static Brush IconMain => Themes.Brush("TextMain");
    static readonly Brush IconWarn = Freeze(new SolidColorBrush(Color.FromRgb(0xE8, 0x6C, 0x5D)));
    static Brush Freeze(SolidColorBrush b) { b.Freeze(); return b; }

    string _appliedTheme = "";
    bool _appliedNight;

    public static readonly DependencyProperty TabWidthProperty =
        DependencyProperty.Register(nameof(TabWidth), typeof(double), typeof(MainWindow), new PropertyMetadata(230.0));

    /// <summary>Le schede si restringono quando sono tante.</summary>
    public double TabWidth { get => (double)GetValue(TabWidthProperty); set => SetValue(TabWidthProperty, value); }

    /// <summary>Scheda spostata da un'altra finestra: la nuova finestra parte con questa.</summary>
    BrowserTab? _adopt;

    public MainWindow(bool isPrivate, IEnumerable<string>? startUrls = null, BrowserTab? adopt = null)
    {
        IsPrivate = isPrivate;
        _adopt = adopt;
        _startUrls = startUrls?.ToList() ?? new();
        InitializeComponent();
        if (AppIcon.Current != null) Icon = AppIcon.Current; // icona del colore d'accento

        TabStrip.ItemsSource = _tabs;
        SuggestList.ItemsSource = _suggestions;
        DownloadsList.ItemsSource = App.Downloads.Items;
        _tabs.CollectionChanged += (_, _) => RecomputeTabWidth();
        InitTabDrag();
        StateChanged += (_, _) => { ApplyWindowState(); ApplyMemoryLevel(); };

        // Ogni minuto: sospende e mette a riposo le schede in background.
        var memoryTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        memoryTimer.Tick += (_, _) => ManageBackgroundTabs();
        memoryTimer.Start();
        Closed += (_, _) => memoryTimer.Stop();

        App.Filters.Updated += OnFiltersUpdated;
        App.Bookmarks.Changed += OnBookmarksChanged;
        App.Downloads.Changed += UpdateDownloadsIndicator;
        App.SettingsChanged += OnSettingsChanged;
        Updater.Ready += ShowUpdateButton;
        NewTabPage.Changed += OnQuickLinksChanged;
        Closed += (_, _) =>
        {
            App.Filters.Updated -= OnFiltersUpdated;
            App.Bookmarks.Changed -= OnBookmarksChanged;
            App.Downloads.Changed -= UpdateDownloadsIndicator;
            App.SettingsChanged -= OnSettingsChanged;
            Updater.Ready -= ShowUpdateButton;
            NewTabPage.Changed -= OnQuickLinksChanged;
        };
        UpdateNightButton();
        if (Updater.IsReady) ShowUpdateButton();

        _appliedTheme = Settings.Theme + "/" + Settings.Accent;
        _appliedNight = Settings.NightMode;
        if (isPrivate)
        {
            TabBar.SetResourceReference(Panel.BackgroundProperty, "PrivateBg");
            SetResourceReference(BackgroundProperty, "PrivateBg");
            PrivateBadge.Visibility = Visibility.Visible;
            Title = "LightWeb – Navigazione privata";
        }

        ApplyChromeSettings();
        ApplyWindowState();
        RebuildBookmarksBar();
        UpdateDownloadsIndicator();
    }

    // ================================================================== Finestra

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        int round = 2;
        Themes.ApplyTitleBar(this);                               // bordo chiaro o scuro come il tema
        DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int)); // angoli arrotondati (Windows 11)
    }

    async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            _env = await App.GetEnvironmentAsync();
        }
        catch (WebView2RuntimeNotFoundException)
        {
            MessageBox.Show("Serve il runtime Microsoft Edge WebView2.\nScaricalo da https://go.microsoft.com/fwlink/p/?LinkId=2124703",
                "LightWeb", MessageBoxButton.OK, MessageBoxImage.Error);
            Close();
            return;
        }

        if (_adopt is { } adopted)
        {
            _adopt = null;
            AdoptTab(adopted, 0);
            return;
        }

        var urls = _startUrls.Count > 0 ? _startUrls : new List<string> { Settings.HomePage };
        // Si carica solo la prima scheda: le altre partono quando vengono aperte.
        for (int i = 0; i < urls.Count; i++)
            await NewTab(ToUrl(urls[i]), activate: i == 0, lazy: true);
    }

    // ================================================================== Memoria

    /// <summary>
    /// Le schede in background restano attive (niente pausa): solo dopo il tempo scelto nelle impostazioni,
    /// se non riproducono audio o video, vanno a riposo per liberare la RAM.
    /// </summary>
    async void ManageBackgroundTabs()
    {
        var now = DateTime.UtcNow;
        int sleepAfter = Settings.SleepTabsAfterMinutes;
        if (sleepAfter <= 0) return;
        foreach (var t in _tabs.ToList())
        {
            if (t == _active || t.IsAsleep || t.IsPrivate || t.View.CoreWebView2 is not { } core) continue;
            // Musica o caricamento in corso: la scheda resta attiva.
            if (core.IsDocumentPlayingAudio || t.IsLoading) { t.HiddenSince = now; continue; }
            if ((now - t.HiddenSince).TotalMinutes < sleepAfter) continue;

            // Anche un video senza audio (o silenziato) tiene la scheda attiva.
            bool playingVideo = false;
            try
            {
                playingVideo = await core.ExecuteScriptAsync(
                    "[...document.querySelectorAll('video')].some(v=>!v.paused&&!v.ended)") == "true";
            }
            catch { }
            if (playingVideo) { t.HiddenSince = now; continue; }
            if (t != _active && _tabs.Contains(t) && !t.IsAsleep) Sleep(t);
        }
    }

    /// <summary>La scheda non si vede: è in background o la finestra è ridotta a icona.</summary>
    bool IsBackground(BrowserTab t) => t != _active || WindowState == WindowState.Minimized;

    /// <summary>
    /// Dice alla pagina se è in background: lì un video senza audio fermato dal motore riparte da solo
    /// (vedi KeepPlayingScript in App.xaml.cs).
    /// </summary>
    static void SetBackgroundState(BrowserTab t, bool background)
    {
        if (t.View.CoreWebView2 is not { } c) return;
        try { _ = c.ExecuteScriptAsync($"window.__lwSetBg&&window.__lwSetBg({(background ? "true" : "false")})"); } catch { }
    }

    /// <summary>Finestra ridotta a icona: anche la scheda attiva chiede al motore di usare meno memoria.</summary>
    void ApplyMemoryLevel()
    {
        bool minimized = WindowState == WindowState.Minimized;
        if (_active != null) SetBackgroundState(_active, minimized);
        if (_active?.View.CoreWebView2 is { } c)
            c.MemoryUsageTargetLevel = minimized ? CoreWebView2MemoryUsageTargetLevel.Low : CoreWebView2MemoryUsageTargetLevel.Normal;
        if (minimized) App.TrimMemoryIfIdle();
    }

    bool _closing;

    void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _closing = true;
        if (IsPrivate) return;
        // Ricorda le schede aperte per "Riprendi da dove avevi lasciato" (non quelle in incognito).
        var urls = _tabs.Where(t => !t.IsPrivate).Select(CurrentUrl).Where(u => u.Length > 0).ToList();
        if (urls.Count > 0) { Settings.LastSession = urls; Settings.Save(); }
    }

    void ApplyWindowState()
    {
        // Con la barra del titolo personalizzata la finestra ingrandita sborda: si compensa col margine.
        RootBorder.Margin = WindowState == WindowState.Maximized && !_fullscreen
            ? SystemParameters.WindowResizeBorderThickness
            : new Thickness(0);
        // La pagina web (WebView2) è una finestra nativa e "si prende" il mouse: senza questo bordo
        // non si potrebbe ridimensionare la finestra dai lati, dal basso e dagli angoli.
        bool free = WindowState == WindowState.Normal && !_fullscreen;
        WebHost.Margin = free ? new Thickness(ResizeEdge, 0, ResizeEdge, ResizeEdge) : new Thickness(0);
        MaxRestoreBtn.Content = WindowState == WindowState.Maximized ? "" : "";
        MaxRestoreBtn.ToolTip = WindowState == WindowState.Maximized ? "Ripristina" : "Ingrandisci";
    }

    void ShowUpdateButton()
    {
        UpdateBtn.ToolTip = $"È pronta la versione {Updater.PendingVersion}.\n" +
                            "Clicca per riavviare ora (le schede vengono riaperte),\n" +
                            "altrimenti verrà installata alla chiusura di LightWeb.";
        UpdateBtn.Visibility = Visibility.Visible;
    }

    void Update_Click(object sender, RoutedEventArgs e) => Updater.RestartNow();

    void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void MaxRestore_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    void CloseWindow_Click(object sender, RoutedEventArgs e) => Close();

    void TabBar_SizeChanged(object sender, SizeChangedEventArgs e) => RecomputeTabWidth();

    void RecomputeTabWidth()
    {
        if (_tabs.Count == 0) return;
        double reserved = 138 + 40 + 60 + (IsPrivate ? 90 : 0); // pulsanti finestra, "+", zona di trascinamento, badge
        TabWidth = Math.Clamp((TabBar.ActualWidth - reserved) / _tabs.Count - 2, 56, 230);
    }

    void SetFullscreen(bool on)
    {
        if (on == _fullscreen) return;
        _fullscreen = on;
        var vis = on ? Visibility.Collapsed : Visibility.Visible;
        TabBar.Visibility = ToolBar.Visibility = vis;
        BookmarksBar.Visibility = on || !Settings.ShowBookmarksBar ? Visibility.Collapsed : Visibility.Visible;
        if (on)
        {
            _stateBeforeFullscreen = WindowState;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Normal;
            WindowState = WindowState.Maximized;
        }
        else
        {
            ResizeMode = ResizeMode.CanResize;
            WindowState = _stateBeforeFullscreen;
        }
        ApplyWindowState();
    }

    // ================================================================== Impostazioni applicate alla finestra

    void OnSettingsChanged()
    {
        ApplyChromeSettings();
        bool night = Settings.NightMode, nightChanged = night != _appliedNight;
        _appliedNight = night;
        var theme = Settings.Theme + "/" + Settings.Accent;
        bool themeChanged = theme != _appliedTheme;
        _appliedTheme = theme;

        foreach (var t in _tabs)
        {
            UpdateRequestFilter(t);
            if (t.View.CoreWebView2 is not { } c) { t.View.DefaultBackgroundColor = LoadingBackground; continue; }
            t.View.DefaultBackgroundColor = t.IsLoading ? LoadingBackground : PageBackground(c.Source);
            ApplyProfileSettings(c);
            _ = ApplyContentScripts(t);
            if (nightChanged)
            {
                NightMode.ApplyToProfile(c, night);
                // Le pagine già aperte cambiano subito, senza ricaricarle.
                try { _ = c.ExecuteScriptAsync(night ? NightMode.Script : NightMode.RemoveScript); } catch { }
            }
            if (themeChanged || nightChanged) PostNewTabState(t);
        }
        UpdateNightButton();
        UpdateUi();
        UpdateShield();
    }

    /// <summary>Colore di fondo mentre una pagina nasce: quello del tema (niente lampi bianchi).</summary>
    static System.Drawing.Color LoadingBackground
    {
        get { var c = Themes.PageLoadingColor; return System.Drawing.Color.FromArgb(c.R, c.G, c.B); }
    }

    /// <summary>Colore di fondo di una pagina caricata: bianco come negli altri browser (scuro in modalità notturna).</summary>
    static System.Drawing.Color PageBackground(string? url) =>
        Settings.NightMode || NewTabPage.Is(url) || url is null or "" or "about:blank" ? LoadingBackground : System.Drawing.Color.White;

    // ================================================================== Script delle pagine (ad-block cosmetico, YouTube, notturna)

    /// <summary>Registra sulla scheda lo script corrente (se è cambiato). Le chiamate sono messe in fila.</summary>
    Task ApplyContentScripts(BrowserTab tab)
    {
        if (tab.ScriptVersion == App.ContentScriptVersion) return tab.ScriptTask ?? Task.CompletedTask;
        tab.ScriptVersion = App.ContentScriptVersion;
        return tab.ScriptTask = ApplyContentScriptsCore(tab, tab.ScriptTask);
    }

    static async Task ApplyContentScriptsCore(BrowserTab tab, Task? previous)
    {
        if (previous != null) { try { await previous; } catch { } }
        if (tab.View.CoreWebView2 is not { } core) return;
        if (tab.ScriptId != null)
        {
            try { core.RemoveScriptToExecuteOnDocumentCreated(tab.ScriptId); } catch { }
            tab.ScriptId = null;
        }
        var script = App.ContentScript;
        if (script.Length == 0) return;
        try { tab.ScriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(script); }
        catch (Exception ex) { App.Log(ex); }
    }

    // ================================================================== Nuova scheda e modalità notturna

    void PostNewTabState(BrowserTab t)
    {
        if (t.View.CoreWebView2 is { } c && NewTabPage.Is(c.Source))
            try { c.PostWebMessageAsJson(NewTabPage.StateJson()); } catch { }
    }

    void OnQuickLinksChanged()
    {
        foreach (var t in _tabs) PostNewTabState(t);
    }

    void Night_Click(object sender, RoutedEventArgs e) => ToggleNightMode();

    void ToggleNightMode()
    {
        Settings.NightMode = !Settings.NightMode;
        App.NotifySettingsChanged();
    }

    void UpdateNightButton()
    {
        NightBtn.Foreground = Settings.NightMode ? ShieldOn : IconMain;
        NightBtn.Content = Settings.NightMode ? "" : ""; // luna piena / sole
        NightBtn.ToolTip = Settings.NightMode
            ? "Modalità notturna attiva (Alt+N)\nClicca per tornare alle pagine normali"
            : "Modalità notturna (Alt+N)\nScurisce le pagine web";
    }

    string NewTabUrl => Settings.NewTabShortcuts ? NewTabPage.Url : Settings.HomePage;

    void ApplyChromeSettings()
    {
        Placeholder.Text = $"Cerca con {SearchEngines.Name(Settings)} o inserisci un indirizzo";
        bool bar = Settings.ShowBookmarksBar && !_fullscreen;
        BookmarksBar.Visibility = bar ? Visibility.Visible : Visibility.Collapsed;
        ToolBar.BorderThickness = new Thickness(0, 0, 0, bar ? 0 : 1);
    }

    void ApplyProfileSettings(CoreWebView2 core)
    {
        try
        {
            core.Profile.PreferredTrackingPreventionLevel = Settings.StrictTracking
                ? CoreWebView2TrackingPreventionLevel.Strict
                : CoreWebView2TrackingPreventionLevel.Balanced;
            Directory.CreateDirectory(Settings.DownloadDir);
            core.Profile.DefaultDownloadFolderPath = Settings.DownloadDir;
        }
        catch (Exception ex) { App.Log(ex); }
    }

    void Settings_Click(object sender, RoutedEventArgs e) => App.ShowSettings("general", this);

    // ================================================================== Menu principale (☰)

    void MainMenu_Click(object sender, RoutedEventArgs e) => ShowMainMenu();

    /// <summary>
    /// Menu a tendina in alto a destra: download, preferiti e cronologia a portata di clic
    /// (con gli ultimi elementi già dentro), e per ultime le impostazioni.
    /// </summary>
    void ShowMainMenu()
    {
        // Allineato al bordo destro del pulsante: il menu si apre verso l'interno della finestra
        var menu = new ContextMenu
        {
            PlacementTarget = MenuBtn, Placement = PlacementMode.Custom,
            CustomPopupPlacementCallback = (popup, target, _) => new[]
            {
                new CustomPopupPlacement(new Point(target.Width - popup.Width, target.Height + 2), PopupPrimaryAxis.Horizontal),
            },
        };

        // --- Download: gli ultimi file, poi il pannello completo
        var dl = MenuEntry("Download", "", "Ctrl+J", () => { });
        var recent = App.Downloads.Items.OrderByDescending(d => d.Started).Take(8).ToList();
        if (recent.Count == 0) dl.Items.Add(new MenuItem { Header = "Nessun download", IsEnabled = false });
        foreach (var d in recent)
        {
            var item = new MenuItem
            {
                Header = d.FileName.Replace("_", "__"),
                InputGestureText = d.InProgress ? $"{d.Progress:0}%" : d.State == DownloadState.Failed ? "non riuscito" : "",
                Icon = Glyph(d.InProgress ? "" : ""),
                ToolTip = d.FilePath,
                IsEnabled = d.State == DownloadState.Completed && d.Exists,
            };
            var path = d.FilePath;
            item.Click += (_, _) => Shell(path);
            dl.Items.Add(item);
        }
        dl.Items.Add(new Separator { Background = Themes.Brush("Line"), Margin = new Thickness(4) });
        dl.Items.Add(MenuEntry("Mostra tutti i download", "", "Ctrl+J", ShowDownloadsPopup));
        dl.Items.Add(MenuEntry("Apri la cartella dei download", "", "", () =>
        {
            Directory.CreateDirectory(Settings.DownloadDir);
            Shell(Settings.DownloadDir);
        }));
        menu.Items.Add(dl);

        // --- Preferiti: la barra, gli altri preferiti e le azioni
        var bm = MenuEntry("Preferiti", "", "", () => { });
        var url = _active == null ? "" : CurrentUrl(_active);
        bool starred = IsWeb(url) && App.Bookmarks.Contains(url);
        var add = MenuEntry(starred ? "Rimuovi questa pagina dai preferiti" : "Aggiungi questa pagina ai preferiti",
                            starred ? "" : "", "Ctrl+D", ToggleBookmark);
        add.IsEnabled = IsWeb(url);
        bm.Items.Add(add);
        bm.Items.Add(MenuEntry("Gestisci i preferiti", "", "", () => App.ShowSettings("bookmarks", this)));
        bm.Items.Add(new Separator { Background = Themes.Brush("Line"), Margin = new Thickness(4) });
        FillMenu(bm.Items, App.Bookmarks.Bar);
        if (App.Bookmarks.Other.Children is { Count: > 0 })
        {
            var other = new MenuItem { Header = BookmarkStore.OtherName, Icon = Glyph("") };
            FillMenu(other.Items, App.Bookmarks.Other);
            bm.Items.Add(other);
        }
        menu.Items.Add(bm);

        // --- Cronologia: gli ultimi siti visitati
        var hi = MenuEntry("Cronologia", "", "Ctrl+H", () => { });
        List<HistoryEntry> last;
        try { last = App.History.Recent(null, 12); } catch { last = new(); }
        if (last.Count == 0) hi.Items.Add(new MenuItem { Header = "Cronologia vuota", IsEnabled = false });
        foreach (var h in last)
        {
            var title = string.IsNullOrWhiteSpace(h.Title) ? h.Url : h.Title;
            if (title.Length > 60) title = title[..57] + "…";
            var hu = h.Url;
            var host = HostOf(hu);
            var img = FaviconCache.Get(host);
            var item = new MenuItem
            {
                Header = title.Replace("_", "__"), ToolTip = hu,
                Icon = img != null ? new Image { Source = img, Width = 16, Height = 16 } : Glyph(""),
                InputGestureText = h.LastVisit.Date == DateTime.Today ? h.LastVisit.ToString("HH:mm") : h.LastVisit.ToString("dd/MM"),
            };
            item.Click += (_, _) => Navigate(hu);
            item.PreviewMouseUp += (_, ev) => { if (ev.ChangedButton == MouseButton.Middle) _ = NewTab(hu, activate: false); };
            hi.Items.Add(item);
        }
        hi.Items.Add(new Separator { Background = Themes.Brush("Line"), Margin = new Thickness(4) });
        hi.Items.Add(MenuEntry("Mostra tutta la cronologia", "", "Ctrl+H", () => App.ShowSettings("history", this)));
        if (_closedTabs.Count > 0)
            hi.Items.Add(MenuEntry("Riapri la scheda chiusa", "", "Ctrl+Maiusc+T",
                () => { if (_closedTabs.Count > 0) _ = NewTab(_closedTabs.Pop()); }));
        menu.Items.Add(hi);

        // --- Impostazioni: sempre l'ultima voce
        menu.Items.Add(new Separator { Background = Themes.Brush("Line"), Margin = new Thickness(4) });
        menu.Items.Add(MenuEntry("Impostazioni", "", "", () => App.ShowSettings("general", this)));

        menu.IsOpen = true;
    }

    // ================================================================== Schede

    public Task<BrowserTab> OpenInNewTab(string url) => NewTab(ToUrl(url), activate: true);

    /// <param name="lazy">Scheda in background che non si carica finché non viene aperta (per le schede ripristinate).</param>
    /// <param name="incognito">Scheda in incognito anche in una finestra normale.</param>
    async Task<BrowserTab> NewTab(string? url, bool activate = true, int? index = null, bool focusAddress = false,
                                  bool lazy = false, bool incognito = false)
    {
        var tab = new BrowserTab(CreateView()) { IsPrivate = IsPrivate || incognito, Owner = this };
        if (index is int i && i >= 0 && i <= _tabs.Count) _tabs.Insert(i, tab); else _tabs.Add(tab);

        if (lazy && !activate && _active != null && url != null)
        {
            SetAsleep(tab, url);
            return tab;
        }

        if (activate || _active == null) Activate(tab, focusAddress);
        await InitCore(tab, url);
        return tab;
    }

    WebView2 CreateView()
    {
        // Un WebView2 senza motore inizializzato non occupa quasi nulla: il motore parte con EnsureCoreWebView2Async.
        var view = new WebView2 { Visibility = Visibility.Collapsed, DefaultBackgroundColor = LoadingBackground };
        WebHost.Children.Add(view);
        return view;
    }

    static void SetAsleep(BrowserTab tab, string url)
    {
        tab.SleepingUrl = url;
        tab.PendingUri = url;
        tab.IsLoading = false;
        tab.Suspended = false;
        var host = HostOf(url);
        if (tab.Title == "Nuova scheda" && host.Length > 0) tab.Title = AppSettings.SiteKey(host);
        if (tab.Favicon == null && host.Length > 0) tab.Favicon = FaviconCache.Get(host);
    }

    /// <summary>Mette a riposo una scheda: chiude il suo motore (libera la RAM) e ricorda l'indirizzo.</summary>
    void Sleep(BrowserTab tab)
    {
        var url = CurrentUrl(tab);
        if (url.Length == 0) return;
        var old = tab.View;
        tab.View = CreateView();
        SetAsleep(tab, url);
        WebHost.Children.Remove(old);
        old.Dispose();
    }

    async Task Wake(BrowserTab tab)
    {
        var url = tab.SleepingUrl;
        tab.SleepingUrl = null;
        await InitCore(tab, url);
    }

    async Task InitCore(BrowserTab tab, string? url)
    {
        var view = tab.View;
        try
        {
            _env ??= await App.GetEnvironmentAsync();
            CoreWebView2ControllerOptions? options = null;
            if (tab.IsPrivate)
            {
                // Tutte le schede in incognito condividono una sessione separata, cancellata quando si chiudono.
                options = _env.CreateCoreWebView2ControllerOptions();
                options.IsInPrivateModeEnabled = true;
            }
            await view.EnsureCoreWebView2Async(_env, options);
        }
        catch (Exception ex)
        {
            if (_tabs.Contains(tab) && tab.View == view) App.Log(ex); // scheda chiusa o messa a riposo nel frattempo: non è un errore
            return;
        }
        if (tab.View != view) return;
        ShowView(tab);

        var core = view.CoreWebView2;
        ApplyProfileSettings(core);
        NightMode.ApplyToProfile(core, Settings.NightMode);
        NewTabPage.Attach(core);
        core.Settings.IsStatusBarEnabled = true;
        core.Settings.IsPasswordAutosaveEnabled = !tab.IsPrivate;
        core.Settings.IsGeneralAutofillEnabled = !tab.IsPrivate;
        core.MemoryUsageTargetLevel = tab == _active ? CoreWebView2MemoryUsageTargetLevel.Normal : CoreWebView2MemoryUsageTargetLevel.Low;

        // Gli eventi passano sempre dalla finestra che contiene la scheda in quel momento (tab.Owner):
        // la scheda può essere spostata in un'altra finestra.

        // Messaggi dalla pagina Nuova scheda (scorciatoie e ricerca)
        core.WebMessageReceived += (_, e) =>
        {
            var w = tab.Owner;
            var json = e.WebMessageAsJson;
            // Clic con la rotellina o Ctrl+clic su un link: nuova scheda in background (vedi LinkScript)
            if (TryGetBackgroundLink(json) is { } link)
            {
                _ = w.NewTab(link, activate: false, index: w._tabs.IndexOf(tab) + 1, incognito: tab.IsPrivate);
                return;
            }
            if (!NewTabPage.Is(e.Source)) return;
            var search = NewTabPage.Handle(json, reply => core.PostWebMessageAsJson(reply));
            if (!string.IsNullOrEmpty(search)) core.Navigate(ToUrl(search));
        };

        // Audio: altoparlante sulla scheda e possibilità di silenziarla
        core.IsDocumentPlayingAudioChanged += (_, _) => tab.IsPlayingAudio = core.IsDocumentPlayingAudio;
        core.IsMutedChanged += (_, _) => tab.IsMuted = core.IsMuted;

        tab.RequestFilterOn = false;
        core.WebResourceRequested += (_, e) => tab.Owner.OnResourceRequested(tab, e);

        core.NavigationStarting += (_, e) =>
        {
            tab.PendingUri = e.Uri;
            tab.Host = HostOf(e.Uri);
            UpdateRequestFilter(tab); // sui siti con la protezione spenta le richieste non passano più di qui
            tab.Blocked = 0;
            tab.IsLoading = true;
            if (tab == tab.Owner._active) tab.Owner.UpdateUi();
        };
        // Niente lampi bianchi: mentre la nuova pagina nasce lo sfondo è del colore del tema;
        // quando la pagina è pronta torna bianco (lo sfondo "normale" del web, per i siti che non ne hanno uno).
        core.ContentLoading += (_, _) => { if (tab.View == view) view.DefaultBackgroundColor = LoadingBackground; };
        core.DOMContentLoaded += (_, _) =>
        {
            if (tab.View != view) return;
            view.DefaultBackgroundColor = PageBackground(core.Source);
            var w = tab.Owner;
            if (w.IsBackground(tab)) SetBackgroundState(tab, true); // la pagina nuova parte "in primo piano"
        };
        core.NavigationCompleted += (_, e) =>
        {
            tab.IsLoading = false;
            if (tab.View == view) view.DefaultBackgroundColor = PageBackground(core.Source);
            if (e.IsSuccess) RecordHistory(tab);
            if (tab == tab.Owner._active) tab.Owner.UpdateUi();
        };
        core.SourceChanged += (_, _) => { if (tab == tab.Owner._active) tab.Owner.UpdateUi(); };
        core.HistoryChanged += (_, _) => { if (tab == tab.Owner._active) tab.Owner.UpdateUi(); };
        core.DocumentTitleChanged += (_, _) =>
        {
            tab.Title = core.DocumentTitle;
            if (!tab.IsPrivate && IsWeb(core.Source))
            {
                string src = core.Source, title = core.DocumentTitle;
                _ = Task.Run(() => App.History.UpdateTitle(src, title));
            }
            if (tab == tab.Owner._active) tab.Owner.UpdateUi();
        };
        core.FaviconChanged += async (_, _) =>
        {
            var bytes = await GetFaviconBytes(core);
            tab.Favicon = bytes == null ? null : FaviconCache.FromBytes(bytes);
            if (bytes != null && !tab.IsPrivate && tab.Host.Length > 0) FaviconCache.Save(tab.Host, bytes);
        };
        core.ContainsFullScreenElementChanged += (_, _) => tab.Owner.SetFullscreen(core.ContainsFullScreenElement);
        core.DownloadStarting += (_, e) => tab.Owner.OnDownloadStarting(e);

        // target=_blank, window.open, "Apri link in una nuova scheda" -> nuova scheda accanto
        core.NewWindowRequested += async (_, e) =>
        {
            var deferral = e.GetDeferral();
            e.Handled = true;
            var w = tab.Owner;
            // Un link aperto da una scheda in incognito resta in incognito.
            var nt = await w.NewTab(null, true, w._tabs.IndexOf(tab) + 1, incognito: tab.IsPrivate);
            if (nt.View.CoreWebView2 != null) e.NewWindow = nt.View.CoreWebView2;
            deferral.Complete();
        };

        // Lo script delle pagine deve essere registrato prima della prima navigazione.
        tab.ScriptId = null;
        tab.ScriptVersion = -1;
        tab.ScriptTask = null;
        await ApplyContentScripts(tab);
        if (tab.View != view) return;

        if (url != null) core.Navigate(url);
    }

    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    const uint SwpKeep = 0x0001 | 0x0002 | 0x0010; // NOSIZE | NOMOVE | NOACTIVATE

    static void PlaceView(WebView2 view, bool top)
    {
        var h = ((System.Windows.Interop.HwndHost)view).Handle;
        if (h != IntPtr.Zero) SetWindowPos(h, top ? IntPtr.Zero : new IntPtr(1), 0, 0, 0, 0, SwpKeep); // HWND_TOP / HWND_BOTTOM
    }

    /// <summary>
    /// Le schede caricate restano sempre "visibili" per il motore, impilate una sull'altra: quella attiva sta in cima.
    /// Così le pagine in background continuano a disegnarsi e i video non si fermano, e il cambio di scheda è
    /// istantaneo (niente lampo bianco: la pagina è già pronta).
    /// </summary>
    void ShowView(BrowserTab tab)
    {
        bool active = tab == _active;
        if (!active) PlaceView(tab.View, top: false); // prima di mostrarla va sotto, per non coprire quella attiva
        tab.View.Visibility = Visibility.Visible;
        if (active) PlaceView(tab.View, top: true);
        else if (_active != null) PlaceView(_active.View, top: true);
    }

    void Activate(BrowserTab tab, bool focusAddress = false)
    {
        _active = tab;
        var now = DateTime.UtcNow;

        // Una scheda senza motore resta nascosta finché il motore non è pronto (lo fa ShowView):
        // un controllo vuoto mostrato in anticipo fa un lampo bianco.
        if (tab.View.CoreWebView2 != null)
        {
            tab.View.Visibility = Visibility.Visible;
            PlaceView(tab.View, top: true);
            // la finestra della scheda può non esistere ancora: si porta in cima appena è pronta
            Dispatcher.BeginInvoke(() => { if (_active == tab) PlaceView(tab.View, top: true); },
                                   System.Windows.Threading.DispatcherPriority.Loaded);
        }

        foreach (var t in _tabs)
        {
            bool on = t == tab;
            if (t.IsActive && !on) t.HiddenSince = now;
            SetBackgroundState(t, !on || WindowState == WindowState.Minimized);
            t.IsActive = on;
            // le schede senza motore (a riposo o non ancora caricate) restano nascoste; le altre restano vive sotto
            if (!on && t.View.CoreWebView2 == null) t.View.Visibility = Visibility.Collapsed;
            // Le schede in background chiedono al motore di usare meno memoria.
            if (t.View.CoreWebView2 is { } c)
                c.MemoryUsageTargetLevel = (on || t.IsPlayingAudio) && WindowState != WindowState.Minimized
                    ? CoreWebView2MemoryUsageTargetLevel.Normal : CoreWebView2MemoryUsageTargetLevel.Low;
        }
        tab.Suspended = false; // una scheda sospesa riprende da sola quando torna visibile
        if (tab.IsAsleep) _ = Wake(tab);
        _addressDirty = false;
        UpdateUi();
        if (focusAddress) Dispatcher.BeginInvoke(() => { AddressBar.Focus(); AddressBar.SelectAll(); });
        else tab.View.Focus();
    }

    void CloseTab(BrowserTab tab)
    {
        int idx = _tabs.IndexOf(tab);
        if (idx < 0) return;
        var url = CurrentUrl(tab);
        if (url.Length > 0 && !tab.IsPrivate) _closedTabs.Push(url); // le schede in incognito non si possono riaprire

        _tabs.Remove(tab);
        WebHost.Children.Remove(tab.View);
        tab.View.Dispose();

        if (_tabs.Count == 0) { Close(); return; }
        if (tab == _active) Activate(_tabs[Math.Min(idx, _tabs.Count - 1)]);
    }

    void Tab_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not BrowserTab tab) return;
        if (e.ChangedButton == MouseButton.Middle) CloseTab(tab);
        else if (e.ChangedButton == MouseButton.Left)
        {
            Activate(tab);
            _dragTab = tab; // può diventare un trascinamento (vedi MainWindow.TabDrag.cs)
            _dragging = false;
            _dragStart = e.GetPosition(this);
            _grab = e.GetPosition((IInputElement)sender); // punto della scheda afferrato
        }
        else if (e.ChangedButton == MouseButton.Right) { ShowTabMenu(tab, (UIElement)sender); e.Handled = true; }
    }

    // ================================================================== Spostare le schede (trascinamento e altre finestre)

    [StructLayout(LayoutKind.Sequential)] struct NativePoint { public int X, Y; }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out NativePoint p);

    /// <summary>Posizione del mouse sullo schermo, in pixel.</summary>
    static Point CursorPixels() => GetCursorPos(out var p) ? new Point(p.X, p.Y) : new Point();

    Point PixelsToDip(Point p) =>
        PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice.Transform(p) ?? p;

    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(NativePoint p);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    /// <summary>
    /// Finestra (dello stesso tipo, normale o privata) la cui barra delle schede è sotto il mouse.
    /// Conta solo la finestra che si vede davvero in quel punto: le finestre possono sovrapporsi.
    /// </summary>
    MainWindow? WindowWithTabStripAt(Point pixels)
    {
        var top = GetAncestor(WindowFromPoint(new NativePoint { X = (int)pixels.X, Y = (int)pixels.Y }), 2); // GA_ROOT
        if (top == IntPtr.Zero) return null;
        var w = Application.Current.Windows.OfType<MainWindow>()
            .FirstOrDefault(x => new WindowInteropHelper(x).Handle == top);
        if (w == null || w.IsPrivate != IsPrivate || !w.IsLoaded || w.TabBar.ActualWidth <= 0) return null;
        var tl = w.TabBar.PointToScreen(new Point(0, 0));
        var br = w.TabBar.PointToScreen(new Point(w.TabBar.ActualWidth, w.TabBar.ActualHeight));
        // un po' di margine sotto: non serve mirare con precisione
        return pixels.X >= tl.X && pixels.X <= br.X && pixels.Y >= tl.Y && pixels.Y <= br.Y + 25 ? w : null;
    }

    /// <summary>Posizione nella barra delle schede corrispondente al punto (0 = prima scheda, Count = in fondo).</summary>
    int TabIndexAt(Point pixels)
    {
        var p = TabStrip.PointFromScreen(pixels);
        if (p.X < 0) return 0;
        return Math.Clamp((int)((p.X + TabWidth / 2) / (TabWidth + 2)), 0, _tabs.Count);
    }

    /// <summary>Toglie la scheda da questa finestra senza chiuderla (la pagina resta viva).</summary>
    bool ReleaseTab(BrowserTab tab)
    {
        int idx = _tabs.IndexOf(tab);
        if (idx < 0) return false;
        bool wasActive = tab == _active;
        _tabs.Remove(tab);
        WebHost.Children.Remove(tab.View);
        if (wasActive) _active = null;
        if (_tabs.Count == 0) Close();
        else if (wasActive) Activate(_tabs[Math.Min(idx, _tabs.Count - 1)]);
        return true;
    }

    /// <summary>Accoglie una scheda arrivata da un'altra finestra, con la pagina così com'è (anche video e moduli).</summary>
    void AdoptTab(BrowserTab tab, int index)
    {
        tab.Owner = this;
        tab.IsActive = false;
        _tabs.Insert(Math.Clamp(index, 0, _tabs.Count), tab);
        if (!WebHost.Children.Contains(tab.View)) WebHost.Children.Add(tab.View);
        Activate(tab);
        if (tab.View.CoreWebView2 != null) ShowView(tab);
    }

    void MoveTabTo(BrowserTab tab, MainWindow target, int index)
    {
        if (!ReleaseTab(tab)) return;
        target.AdoptTab(tab, index);
        target.Activate();
    }

    /// <summary>
    /// Sposta la scheda in una nuova finestra. <paramref name="tabTopLeft"/>: dove deve trovarsi la scheda
    /// (la finestra nasce lì, sotto il mouse, se la si è trascinata).
    /// </summary>
    MainWindow? DetachToNewWindow(BrowserTab tab, Point? tabTopLeft)
    {
        if (_tabs.Count < 2 || !_tabs.Contains(tab)) return null;
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        var w = new MainWindow(IsPrivate, adopt: tab)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Width = bounds.Width,
            Height = bounds.Height,
        };
        if (tabTopLeft is Point c)
        {
            w.Left = c.X - FirstTabOffset.X;
            w.Top = c.Y - FirstTabOffset.Y;
        }
        else
        {
            w.Left = bounds.Left + 40;
            w.Top = bounds.Top + 40;
        }
        ReleaseTab(tab);
        tab.Owner = w;
        w.Show();
        return w;
    }

    void CloseTab_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is BrowserTab tab) CloseTab(tab);
    }

    async void NewTab_Click(object sender, RoutedEventArgs e) => await NewTab(NewTabUrl, focusAddress: true);

    async void NewIncognitoTab() => await NewTab(NewTabUrl, focusAddress: true, incognito: true);

    /// <summary>Tasto destro sul "+": scheda normale, in incognito o finestra privata.</summary>
    void NewTabButton_RightClick(object sender, MouseButtonEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = PlacementMode.Bottom };
        menu.Items.Add(MenuEntry("Nuova scheda", "", "Ctrl+T", () => NewTab_Click(this, new RoutedEventArgs())));
        menu.Items.Add(MenuEntry("Nuova scheda in incognito", "", "Ctrl+Maiusc+P", NewIncognitoTab));
        menu.Items.Add(new Separator { Background = Themes.Brush("Line"), Margin = new Thickness(4) });
        menu.Items.Add(MenuEntry("Nuova finestra", "", "Ctrl+N", () => App.OpenWindow(false)));
        menu.Items.Add(MenuEntry("Nuova finestra privata", "", "Ctrl+Maiusc+N", () => App.OpenWindow(true)));
        menu.IsOpen = true;
        e.Handled = true;
    }

    static string? TryGetBackgroundLink(string json)
    {
        if (!json.Contains("\"openbg\"")) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var m = doc.RootElement;
            if (m.ValueKind != System.Text.Json.JsonValueKind.Object ||
                !m.TryGetProperty("lw", out var t) || t.GetString() != "openbg") return null;
            var url = m.GetProperty("url").GetString();
            return Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" ? u.ToString() : null;
        }
        catch { return null; }
    }

    // ================================================================== Audio delle schede

    void ToggleMute(BrowserTab tab)
    {
        if (tab.View.CoreWebView2 is { } c) c.IsMuted = !c.IsMuted;
    }

    void TabAudio_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is BrowserTab tab) ToggleMute(tab);
        e.Handled = true;
    }

    /// <summary>Tasto destro su una scheda.</summary>
    void ShowTabMenu(BrowserTab tab, UIElement target)
    {
        var menu = new ContextMenu { PlacementTarget = target, Placement = PlacementMode.Bottom };
        menu.Items.Add(MenuEntry(tab.IsMuted ? "Riattiva audio della scheda" : "Disattiva audio della scheda",
            tab.IsMuted ? "" : "", "Ctrl+M", () => ToggleMute(tab)));
        menu.Items.Add(MenuEntry("Ricarica", "", "F5", () => { if (tab.IsAsleep) Activate(tab); else tab.View.Reload(); }));
        menu.Items.Add(MenuEntry("Duplica", "", "", () =>
        {
            var url = CurrentUrl(tab);
            if (url.Length > 0) _ = NewTab(url, true, _tabs.IndexOf(tab) + 1, incognito: tab.IsPrivate);
        }));
        var move = MenuEntry("Sposta in una nuova finestra", "", "", () => DetachToNewWindow(tab, null));
        move.ToolTip = "Puoi anche trascinare la scheda fuori dalla barra delle schede";
        move.IsEnabled = _tabs.Count > 1;
        menu.Items.Add(move);
        menu.Items.Add(new Separator { Background = Themes.Brush("Line"), Margin = new Thickness(4) });
        menu.Items.Add(MenuEntry("Chiudi scheda", "", "Ctrl+W", () => CloseTab(tab)));
        var others = MenuEntry("Chiudi le altre schede", "", "", () =>
        {
            foreach (var t in _tabs.Where(t => t != tab).ToList()) CloseTab(t);
            Activate(tab);
        });
        others.IsEnabled = _tabs.Count > 1;
        menu.Items.Add(others);
        menu.IsOpen = true;
    }

    MenuItem MenuEntry(string header, string glyph, string shortcut, Action action)
    {
        var mi = new MenuItem { Header = header, InputGestureText = shortcut, Icon = Glyph(glyph), ToolTip = shortcut };
        mi.Click += (_, _) => action();
        return mi;
    }

    // ================================================================== Blocco annunci

    void OnFiltersUpdated() => Dispatcher.BeginInvoke(() =>
    {
        UpdateShield();
        foreach (var t in _tabs) _ = ApplyContentScripts(t); // nuove regole cosmetiche
    });

    /// <summary>
    /// Tipi di richiesta controllati dal blocco annunci. Video e audio (Media) sono esclusi: ogni richiesta
    /// intercettata fa un giro fino alla finestra e ritorno, e i video ne fanno centinaia (a pezzi, con Range)
    /// rallentando avvio, salti e buffering. Gli annunci video passano comunque da script e XHR, che restano controllati.
    /// </summary>
    static readonly CoreWebView2WebResourceContext[] FilteredContexts =
    {
        CoreWebView2WebResourceContext.Document, CoreWebView2WebResourceContext.Stylesheet,
        // Font esclusi: le liste non ne bloccano quasi mai, e una pagina ne carica molti.
        CoreWebView2WebResourceContext.Image, CoreWebView2WebResourceContext.Script, CoreWebView2WebResourceContext.XmlHttpRequest,
        CoreWebView2WebResourceContext.Fetch, CoreWebView2WebResourceContext.EventSource,
        CoreWebView2WebResourceContext.Websocket, CoreWebView2WebResourceContext.Ping,
        CoreWebView2WebResourceContext.Other,
    };

    /// <summary>
    /// Attiva l'intercettazione delle richieste solo dove serve: con il blocco spento (o la protezione
    /// spenta per il sito) il motore non chiede più nulla alla finestra e la pagina va a piena velocità.
    /// </summary>
    static void UpdateRequestFilter(BrowserTab tab)
    {
        if (tab.View.CoreWebView2 is not { } core) return;
        bool want = Settings.AdblockEnabled && !Settings.IsShieldDown(tab.Host);
        if (want == tab.RequestFilterOn) return;
        tab.RequestFilterOn = want;
        try
        {
            foreach (var ctx in FilteredContexts)
            {
                if (want) core.AddWebResourceRequestedFilter("*", ctx, CoreWebView2WebResourceRequestSourceKinds.All);
                else core.RemoveWebResourceRequestedFilter("*", ctx, CoreWebView2WebResourceRequestSourceKinds.All);
            }
        }
        catch (Exception ex) { App.Log(ex); }
    }

    void OnResourceRequested(BrowserTab tab, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (!Settings.AdblockEnabled || !App.Filters.IsReady || Settings.IsShieldDown(tab.Host)) return;

        var uri = e.Request.Uri;
        // Il documento principale che l'utente ha chiesto di aprire non si blocca mai.
        if (e.ResourceContext == CoreWebView2WebResourceContext.Document && uri == tab.PendingUri) return;

        if (App.Filters.ShouldBlock(uri, tab.Host, TypeOf(e.ResourceContext)))
        {
            e.Response = _env!.CreateWebResourceResponse(null, 403, "Blocked", "");
            tab.Blocked++;
            if (tab == _active) ScheduleShieldUpdate();
        }
    }

    bool _shieldUpdatePending;

    /// <summary>
    /// Una pagina può bloccare centinaia di richieste in un secondo: il contatore si ridisegna
    /// una volta sola quando la finestra è libera, non a ogni richiesta (che resterebbe in attesa).
    /// </summary>
    void ScheduleShieldUpdate()
    {
        if (_shieldUpdatePending) return;
        _shieldUpdatePending = true;
        Dispatcher.BeginInvoke(() => { _shieldUpdatePending = false; UpdateShield(); },
                               System.Windows.Threading.DispatcherPriority.Background);
    }

    static ResourceType TypeOf(CoreWebView2WebResourceContext c) => c switch
    {
        CoreWebView2WebResourceContext.Document => ResourceType.Subdocument, // il documento principale è escluso sopra
        CoreWebView2WebResourceContext.Stylesheet => ResourceType.Stylesheet,
        CoreWebView2WebResourceContext.Image => ResourceType.Image,
        CoreWebView2WebResourceContext.Media => ResourceType.Media,
        CoreWebView2WebResourceContext.Font => ResourceType.Font,
        CoreWebView2WebResourceContext.Script => ResourceType.Script,
        CoreWebView2WebResourceContext.XmlHttpRequest or CoreWebView2WebResourceContext.Fetch
            or CoreWebView2WebResourceContext.EventSource => ResourceType.Xhr,
        CoreWebView2WebResourceContext.Websocket => ResourceType.Websocket,
        CoreWebView2WebResourceContext.Ping => ResourceType.Ping,
        _ => ResourceType.Other,
    };

    void UpdateShield()
    {
        var t = _active;
        bool down = t == null || !Settings.AdblockEnabled || Settings.IsShieldDown(t.Host);
        ShieldIcon.Foreground = down ? ShieldOff : ShieldOn;
        bool showCount = !down && t!.Blocked > 0;
        ShieldBadge.Visibility = showCount ? Visibility.Visible : Visibility.Collapsed;
        ShieldCount.Text = showCount ? (t!.Blocked > 999 ? "999+" : t.Blocked.ToString()) : "";
    }

    void Shield_Click(object sender, RoutedEventArgs e)
    {
        var t = _active;
        var host = t?.Host ?? "";
        PopSite.Text = host.Length > 0 ? AppSettings.SiteKey(host) : "Nessun sito";
        PopCount.Text = (t?.Blocked ?? 0).ToString();
        SiteShieldCheck.IsEnabled = host.Length > 0 && Settings.AdblockEnabled;
        SiteShieldCheck.IsChecked = !Settings.IsShieldDown(host);
        GlobalAdblockCheck.IsChecked = Settings.AdblockEnabled;
        CosmeticCheck.IsChecked = Settings.CosmeticFiltering;
        CookieRejectCheck.IsChecked = Settings.AutoRejectCookies;
        RuleCountText.Text = App.Filters.IsLoading ? "Caricamento liste…" : $"{App.Filters.RuleCount:N0} regole attive";
        PopIcon.Foreground = Settings.AdblockEnabled && !Settings.IsShieldDown(host) ? ShieldOn : ShieldOff;
        ShieldPopup.HorizontalOffset = ShieldBtn.ActualWidth - 312;
        ShieldPopup.IsOpen = true;
    }

    void SiteShield_Click(object sender, RoutedEventArgs e)
    {
        if (_active == null) return;
        Settings.SetShield(_active.Host, SiteShieldCheck.IsChecked == true);
        PopIcon.Foreground = SiteShieldCheck.IsChecked == true ? ShieldOn : ShieldOff;
        App.NotifySettingsChanged();
        ReloadActiveAfterScripts();
    }

    void GlobalAdblock_Click(object sender, RoutedEventArgs e)
    {
        Settings.AdblockEnabled = GlobalAdblockCheck.IsChecked == true;
        SiteShieldCheck.IsEnabled = Settings.AdblockEnabled;
        App.NotifySettingsChanged();
        ReloadActiveAfterScripts();
    }

    void Cosmetic_Click(object sender, RoutedEventArgs e)
    {
        Settings.CosmeticFiltering = CosmeticCheck.IsChecked == true;
        App.NotifySettingsChanged();
        ReloadActiveAfterScripts();
    }

    void CookieReject_Click(object sender, RoutedEventArgs e)
    {
        Settings.AutoRejectCookies = CookieRejectCheck.IsChecked == true;
        App.NotifySettingsChanged();
        ReloadActiveAfterScripts();
    }

    /// <summary>Ricarica la scheda attiva dopo che il nuovo script delle pagine è stato registrato.</summary>
    async void ReloadActiveAfterScripts()
    {
        var t = _active;
        if (t == null) return;
        await ApplyContentScripts(t);
        t.View.Reload();
    }

    void ShieldMore_Click(object sender, RoutedEventArgs e)
    {
        ShieldPopup.IsOpen = false;
        App.ShowSettings("shields", this);
    }

    // ================================================================== Download

    void OnDownloadStarting(CoreWebView2DownloadStartingEventArgs e)
    {
        e.Handled = true; // niente pannello download di Edge: usiamo il nostro
        if (!Settings.AskDownloadLocation)
        {
            TrackDownload(e.DownloadOperation, e.ResultFilePath);
            return;
        }

        var deferral = e.GetDeferral();
        Dispatcher.BeginInvoke(() =>
        {
            try
            {
                var dlg = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "Salva con nome",
                    FileName = Path.GetFileName(e.ResultFilePath),
                    InitialDirectory = Path.GetDirectoryName(e.ResultFilePath),
                };
                if (dlg.ShowDialog(this) == true)
                {
                    e.ResultFilePath = dlg.FileName;
                    TrackDownload(e.DownloadOperation, dlg.FileName);
                }
                else e.Cancel = true;
            }
            finally { deferral.Complete(); }
        });
    }

    void TrackDownload(CoreWebView2DownloadOperation op, string path)
    {
        App.Downloads.Track(op, path);
        ShowDownloadsPopup();
    }

    void UpdateDownloadsIndicator()
    {
        var p = App.Downloads.ActiveProgress;
        DownloadProgress.Visibility = p == null ? Visibility.Collapsed : Visibility.Visible;
        DownloadProgress.Value = p is double v ? (v < 0 ? 35 : v) : 0;
        DownloadIcon.Foreground = p == null ? IconMain : ShieldOn;
        DownloadsEmpty.Visibility = App.Downloads.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void ShowDownloadsPopup()
    {
        UpdateDownloadsIndicator();
        DownloadFolderText.Text = "Cartella: " + Settings.DownloadDir;
        DownloadsPopup.HorizontalOffset = DownloadBtn.ActualWidth - 392;
        DownloadsPopup.IsOpen = true;
    }

    void Downloads_Click(object sender, RoutedEventArgs e) => ShowDownloadsPopup();

    void DownloadRow_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is DownloadEntry d && d.State == DownloadState.Completed && d.Exists)
            Shell(d.FilePath);
    }

    void DownloadShowFolder_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not DownloadEntry d) return;
        if (File.Exists(d.FilePath)) Process.Start("explorer.exe", $"/select,\"{d.FilePath}\"");
        else if (Directory.Exists(Path.GetDirectoryName(d.FilePath))) Shell(Path.GetDirectoryName(d.FilePath)!);
    }

    void DownloadCancel_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is DownloadEntry d) d.Operation?.Cancel();
    }

    void DownloadsOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(Settings.DownloadDir);
        Shell(Settings.DownloadDir);
    }

    void DownloadsClear_Click(object sender, RoutedEventArgs e) => App.Downloads.ClearFinished();

    static void Shell(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { App.Log(ex); }
    }

    // ================================================================== Preferiti

    void OnBookmarksChanged()
    {
        RebuildBookmarksBar();
        UpdateStar();
    }

    void Star_Click(object sender, RoutedEventArgs e) => ToggleBookmark();

    void ToggleBookmark()
    {
        if (_active == null) return;
        var url = CurrentUrl(_active);
        if (!IsWeb(url)) return;
        if (App.Bookmarks.Contains(url)) App.Bookmarks.RemoveUrl(url);
        else App.Bookmarks.Add(_active.Title, url);
    }

    void UpdateStar()
    {
        var url = _active == null ? "" : CurrentUrl(_active);
        StarBtn.Visibility = IsWeb(url) ? Visibility.Visible : Visibility.Collapsed;
        bool on = IsWeb(url) && App.Bookmarks.Contains(url);
        StarBtn.Content = on ? "" : "";
        StarBtn.Foreground = on ? ShieldOn : IconDim;
        StarBtn.ToolTip = on ? "Rimuovi dai preferiti (Ctrl+D)" : "Aggiungi ai preferiti (Ctrl+D)";
    }

    void RebuildBookmarksBar()
    {
        BookmarksPanel.Children.Clear();
        var items = App.Bookmarks.Bar.Children ?? new();
        foreach (var n in items) BookmarksPanel.Children.Add(MakeBookmarkButton(n));
        if (items.Count == 0)
            BookmarksPanel.Children.Add(new TextBlock
            {
                Text = "Per un accesso rapido, premi la stella nella barra degli indirizzi o importa i preferiti da Brave nelle impostazioni.",
                Foreground = IconDim, FontSize = 12, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            });
        OtherBookmarksBtn.Visibility = App.Bookmarks.Other.Children?.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    Button MakeBookmarkButton(BookmarkNode n)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(BookmarkIcon(n));
        sp.Children.Add(new TextBlock
        {
            Text = BookmarkTitle(n), MaxWidth = 160, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0),
        });
        var b = new Button { Style = (Style)FindResource("BookmarkButton"), Content = sp, ToolTip = n.IsFolder ? n.Title : $"{n.Title}\n{n.Url}" };
        if (n.IsFolder) b.Click += (_, _) => OpenFolderMenu(b, n);
        else
        {
            b.Click += (_, _) => Navigate(n.Url!);
            b.PreviewMouseUp += (_, e) => { if (e.ChangedButton == MouseButton.Middle) { _ = NewTab(n.Url, activate: false); e.Handled = true; } };
            var menu = new ContextMenu();
            menu.Items.Add(MenuEntry("Apri in una nuova scheda", "", () => _ = NewTab(n.Url, activate: false)));
            menu.Items.Add(MenuEntry("Apri in una finestra privata", "", () => App.OpenWindow(true, n.Url)));
            menu.Items.Add(MenuEntry("Elimina", "", () => App.Bookmarks.RemoveUrl(n.Url!)));
            b.ContextMenu = menu;
        }
        return b;
    }

    static string BookmarkTitle(BookmarkNode n) =>
        !string.IsNullOrWhiteSpace(n.Title) ? n.Title : HostOf(n.Url ?? "") is { Length: > 0 } h ? AppSettings.SiteKey(h) : n.Url ?? "";

    static FrameworkElement Glyph(string glyph) => new TextBlock
    {
        Text = glyph, FontFamily = (FontFamily)Application.Current.FindResource("Icons"), FontSize = 13,
        Foreground = IconDim, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
    };

    static FrameworkElement BookmarkIcon(BookmarkNode n)
    {
        if (n.IsFolder) return Glyph("");
        var img = FaviconCache.Get(HostOf(n.Url ?? ""));
        return img != null ? new Image { Source = img, Width = 16, Height = 16 } : Glyph("");
    }

    static MenuItem MenuEntry(string header, string glyph, Action click)
    {
        var mi = new MenuItem { Header = header, Icon = Glyph(glyph) };
        mi.Click += (_, _) => click();
        return mi;
    }

    void OtherBookmarks_Click(object sender, RoutedEventArgs e) => OpenFolderMenu(OtherBookmarksBtn, App.Bookmarks.Other);

    void OpenFolderMenu(FrameworkElement target, BookmarkNode folder)
    {
        var menu = new ContextMenu { PlacementTarget = target, Placement = PlacementMode.Bottom };
        FillMenu(menu.Items, folder);
        menu.IsOpen = true;
    }

    void FillMenu(ItemCollection items, BookmarkNode folder)
    {
        var children = folder.Children ?? new();
        if (children.Count == 0) { items.Add(new MenuItem { Header = "(cartella vuota)", IsEnabled = false }); return; }
        foreach (var c in children)
        {
            var mi = new MenuItem { Header = BookmarkTitle(c).Replace("_", "__"), Icon = BookmarkIcon(c), ToolTip = c.Url };
            if (c.IsFolder) FillMenu(mi.Items, c);
            else
            {
                var url = c.Url!;
                mi.Click += (_, _) => Navigate(url);
                mi.PreviewMouseUp += (_, e) => { if (e.ChangedButton == MouseButton.Middle) _ = NewTab(url, activate: false); };
            }
            items.Add(mi);
        }
    }

    // ================================================================== Cronologia

    void RecordHistory(BrowserTab tab)
    {
        if (tab.IsPrivate) return;
        var url = CurrentUrl(tab);
        if (!IsWeb(url)) return;
        var title = tab.Title;
        _ = Task.Run(() => App.History.AddVisit(url, title));
    }

    // ================================================================== Barra indirizzi e navigazione

    void UpdateUi()
    {
        var t = _active;
        if (t == null || _closing) return; // finestra in chiusura: le pagine sono già state chiuse
        var core = t.View.CoreWebView2;
        BackBtn.IsEnabled = core?.CanGoBack ?? false;
        FwdBtn.IsEnabled = core?.CanGoForward ?? false;
        ReloadBtn.Content = t.IsLoading ? "" : "";
        ReloadBtn.ToolTip = t.IsLoading ? "Interrompi" : "Ricarica (F5)";

        var src = CurrentUrl(t);
        if (NewTabPage.Is(src)) src = ""; // pagina Nuova scheda: barra indirizzi vuota, pronta per cercare
        if (t.IsPrivate && !IsPrivate) { SecurityIcon.Text = ""; SecurityIcon.Foreground = IconDim; SecurityIcon.ToolTip = "Scheda in incognito: niente cronologia, cookie cancellati alla chiusura"; }
        else if (src.StartsWith("https://")) { SecurityIcon.Text = ""; SecurityIcon.Foreground = IconDim; SecurityIcon.ToolTip = "Connessione sicura"; }
        else if (src.StartsWith("http://")) { SecurityIcon.Text = ""; SecurityIcon.Foreground = IconWarn; SecurityIcon.ToolTip = "Connessione non sicura"; }
        else { SecurityIcon.Text = ""; SecurityIcon.Foreground = IconDim; SecurityIcon.ToolTip = null; }

        if (!AddressBar.IsKeyboardFocusWithin) AddressBar.Text = PrettyUrl(src);
        else if (!_addressDirty) { AddressBar.Text = src; AddressBar.SelectAll(); }

        Title = IsPrivate ? $"{t.Title} – LightWeb (privata)"
              : t.IsPrivate ? $"{t.Title} – LightWeb (incognito)"
              : $"{t.Title} – LightWeb";
        UpdateShield();
        UpdateStar();
    }

    static string CurrentUrl(BrowserTab t)
    {
        var src = t.View.CoreWebView2?.Source ?? t.PendingUri ?? "";
        return src == "about:blank" ? "" : src;
    }

    static bool IsWeb(string url) => (url.StartsWith("http://") || url.StartsWith("https://")) && !NewTabPage.Is(url);

    /// <summary>Indirizzo "pulito" quando la barra non ha il focus: senza https:// e senza lo slash finale.</summary>
    static string PrettyUrl(string url)
    {
        if (url.StartsWith("https://")) url = url[8..];
        if (url.EndsWith('/') && url.IndexOf('/') == url.Length - 1) url = url[..^1];
        return url;
    }

    void Navigate(string input)
    {
        SuggestPopup.IsOpen = false;
        _addressDirty = false;
        if (_active?.View.CoreWebView2 is not { } core) return;
        core.Navigate(ToUrl(input));
        _active.View.Focus();
    }

    static string ToUrl(string input)
    {
        input = input.Trim();
        if (NewTabPage.Is(input) || NewTabPage.Is("https://" + input)) return NewTabPage.Url;
        if (Uri.TryCreate(input, UriKind.Absolute, out var u) &&
            u.Scheme is "http" or "https" or "file" or "about" or "edge")
            return input;
        if (!input.Contains(' ') && (input.Contains('.') || input.StartsWith("localhost", StringComparison.OrdinalIgnoreCase)))
            return "https://" + input;
        return Settings.SearchUrlFor(input);
    }

    static string HostOf(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" ? u.Host : "";

    static async Task<byte[]?> GetFaviconBytes(CoreWebView2 core)
    {
        try
        {
            using var stream = await core.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
            if (stream == null) return null;
            using var mem = new MemoryStream();
            await stream.CopyToAsync(mem);
            return mem.Length > 0 ? mem.ToArray() : null;
        }
        catch { return null; }
    }

    void AddressBar_TextChanged(object sender, TextChangedEventArgs e)
    {
        Placeholder.Visibility = AddressBar.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (AddressBar.IsKeyboardFocusWithin && _addressDirty) UpdateSuggestions(AddressBar.Text.Trim());
    }

    protected override void OnPreviewTextInput(TextCompositionEventArgs e)
    {
        base.OnPreviewTextInput(e);
        if (AddressBar.IsKeyboardFocusWithin) _addressDirty = true;
    }

    void AddressBar_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Back or Key.Delete:
                _addressDirty = true;
                break;
            case Key.Down when SuggestPopup.IsOpen:
                SuggestList.SelectedIndex = Math.Min(SuggestList.SelectedIndex + 1, _suggestions.Count - 1);
                e.Handled = true;
                break;
            case Key.Up when SuggestPopup.IsOpen:
                SuggestList.SelectedIndex = Math.Max(SuggestList.SelectedIndex - 1, -1);
                e.Handled = true;
                break;
            case Key.Enter:
                e.Handled = true;
                if (SuggestPopup.IsOpen && SuggestList.SelectedItem is Suggestion s) Navigate(s.Url);
                else if (AddressBar.Text.Trim().Length > 0) Navigate(AddressBar.Text);
                break;
            case Key.Escape:
                e.Handled = true;
                if (SuggestPopup.IsOpen) SuggestPopup.IsOpen = false;
                else { _addressDirty = false; UpdateUi(); _active?.View.Focus(); }
                break;
        }
    }

    async void UpdateSuggestions(string text)
    {
        int version = ++_suggestVersion;
        if (text.Length == 0) { SuggestPopup.IsOpen = false; return; }

        var list = new List<Suggestion>();
        var target = ToUrl(text);
        if (target.StartsWith("http") && !target.StartsWith(Settings.SearchUrlFor(text)))
            list.Add(new Suggestion("", text, "", target));
        list.Add(new Suggestion("", text, $"  —  Cerca con {SearchEngines.Name(Settings)}", Settings.SearchUrlFor(text)));

        foreach (var b in App.Bookmarks.Rows()
                     .Where(r => r.Title.Contains(text, StringComparison.OrdinalIgnoreCase) || (r.Node.Url ?? "").Contains(text, StringComparison.OrdinalIgnoreCase))
                     .Take(3))
            list.Add(new Suggestion("", b.Title, "  —  " + PrettyUrl(b.Node.Url!), b.Node.Url!));

        var history = IsPrivate ? new List<HistoryEntry>() : await Task.Run(() => App.History.Search(text, 6));
        if (version != _suggestVersion) return; // l'utente ha già scritto altro
        foreach (var h in history)
        {
            if (list.Count >= 8) break;
            if (list.Any(x => x.Url == h.Url)) continue;
            list.Add(new Suggestion("", h.DisplayTitle, "  —  " + PrettyUrl(h.Url), h.Url));
        }

        _suggestions.Clear();
        foreach (var s in list) _suggestions.Add(s);
        SuggestList.SelectedIndex = -1;
        SuggestPopup.IsOpen = AddressBar.IsKeyboardFocusWithin;
    }

    void Suggestion_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if ((sender as ListBoxItem)?.DataContext is Suggestion s) { e.Handled = true; Navigate(s.Url); }
    }

    void AddressBar_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // Con il focus si mostra l'indirizzo completo, pronto da modificare.
        if (_active != null) AddressBar.Text = CurrentUrl(_active);
        AddressBar.SelectAll();
        _addressDirty = false;
    }

    void AddressBar_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        SuggestPopup.IsOpen = false;
        _addressDirty = false;
        UpdateUi();
    }

    void AddressBar_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!AddressBar.IsKeyboardFocusWithin) { AddressBar.Focus(); e.Handled = true; }
    }

    void Back_Click(object sender, RoutedEventArgs e) { if (_active?.View.CanGoBack == true) _active.View.GoBack(); }
    void Forward_Click(object sender, RoutedEventArgs e) { if (_active?.View.CanGoForward == true) _active.View.GoForward(); }
    void Home_Click(object sender, RoutedEventArgs e) => Navigate(Settings.HomePage);

    void Reload_Click(object sender, RoutedEventArgs e)
    {
        if (_active == null) return;
        if (_active.IsLoading) _active.View.Stop(); else _active.View.Reload();
    }

    // ================================================================== Scorciatoie

    async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        var alt = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (ctrl && shift && key == Key.N) { e.Handled = true; App.OpenWindow(true); }
        else if (ctrl && shift && key == Key.P) { e.Handled = true; NewIncognitoTab(); }
        else if (ctrl && !shift && key == Key.M) { e.Handled = true; if (_active != null) ToggleMute(_active); }
        else if (alt && !ctrl && key == Key.N) { e.Handled = true; ToggleNightMode(); }
        else if (alt && !ctrl && key == Key.F) { e.Handled = true; ShowMainMenu(); }
        else if (ctrl && shift && key == Key.T) { e.Handled = true; if (_closedTabs.Count > 0) await NewTab(_closedTabs.Pop()); }
        else if (ctrl && shift && key == Key.B) { e.Handled = true; Settings.ShowBookmarksBar = !Settings.ShowBookmarksBar; App.NotifySettingsChanged(); }
        else if (ctrl && key == Key.N) { e.Handled = true; App.OpenWindow(false); }
        else if (ctrl && key == Key.T) { e.Handled = true; await NewTab(NewTabUrl, focusAddress: true); }
        else if (ctrl && key == Key.W) { e.Handled = true; if (_active != null) CloseTab(_active); }
        else if (ctrl && key == Key.D) { e.Handled = true; ToggleBookmark(); }
        else if (ctrl && key == Key.H) { e.Handled = true; App.ShowSettings("history", this); }
        else if (ctrl && key == Key.J) { e.Handled = true; ShowDownloadsPopup(); }
        else if ((ctrl && key == Key.L) || (alt && key == Key.D) || key == Key.F6) { e.Handled = true; AddressBar.Focus(); AddressBar.SelectAll(); }
        else if (key == Key.F5 || (ctrl && key == Key.R)) { e.Handled = true; _active?.View.Reload(); }
        else if (ctrl && key == Key.Tab && _active != null && _tabs.Count > 1)
        {
            e.Handled = true;
            int i = _tabs.IndexOf(_active);
            Activate(_tabs[(i + (shift ? _tabs.Count - 1 : 1)) % _tabs.Count]);
        }
        else if (ctrl && key >= Key.D1 && key <= Key.D9 && _tabs.Count > 0)
        {
            e.Handled = true;
            int n = key - Key.D1;
            Activate(key == Key.D9 ? _tabs[^1] : _tabs[Math.Min(n, _tabs.Count - 1)]);
        }
        else if (alt && key == Key.Left) { e.Handled = true; Back_Click(this, e); }
        else if (alt && key == Key.Right) { e.Handled = true; Forward_Click(this, e); }
        else if (alt && key == Key.Home) { e.Handled = true; Home_Click(this, e); }
    }
}
