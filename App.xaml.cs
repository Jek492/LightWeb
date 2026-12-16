using System.IO;
using System.Windows;
using LightWeb.AdBlock;
using LightWeb.Data;
using LightWeb.Downloads;
using Microsoft.Web.WebView2.Core;

namespace LightWeb;

public partial class App : Application
{
    public static AppSettings Settings { get; private set; } = new();
    public static FilterEngine Filters { get; } = new();
    public static HistoryStore History { get; private set; } = null!;
    public static BookmarkStore Bookmarks { get; private set; } = null!;
    /// <summary>Password salvate (cifrate, mai sincronizzate).</summary>
    public static PasswordStore Passwords { get; private set; } = null!;
    public static DownloadManager Downloads { get; } = new();

    /// <summary>Le impostazioni sono cambiate (da qualsiasi finestra): le finestre del browser si aggiornano.</summary>
    public static event Action? SettingsChanged;

    /// <summary>
    /// Prove automatiche (variabile LIGHTWEB_OFFSCREEN): le finestre sono invisibili e non si attivano,
    /// così le prove non disturbano chi sta usando il PC.
    /// </summary>
    public static bool Offscreen { get; } = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("LIGHTWEB_OFFSCREEN"));

    static Task<CoreWebView2Environment>? _envTask;
    static SettingsWindow? _settingsWindow;

    /// <summary>Un solo ambiente WebView2 per tutta l'app: tutte le finestre condividono lo stesso processo browser.</summary>
    public static Task<CoreWebView2Environment> GetEnvironmentAsync()
    {
        if (_envTask == null)
        {
            // Le pagine nascono già del colore del tema (niente lampo bianco quando si crea una scheda).
            var c = Themes.PageLoadingColor;
            Environment.SetEnvironmentVariable("WEBVIEW2_DEFAULT_BACKGROUND_COLOR", $"FF{c.R:X2}{c.G:X2}{c.B:X2}");
        }
        return _envTask ??= CoreWebView2Environment.CreateAsync(null, Path.Combine(AppSettings.Dir, "Profile"),
            new CoreWebView2EnvironmentOptions
            {
                AreBrowserExtensionsEnabled = true, // estensioni di Chrome (vedi Data/Extensions.cs)
                // Le schede in background non si fermano: video, musica e timer continuano anche quando
                // la scheda non è quella visibile.
                AdditionalBrowserArguments = "--disable-background-media-suspend --disable-renderer-backgrounding " +
                                             "--disable-background-timer-throttling --disable-backgrounding-occluded-windows " +
                                             // le schede inattive stanno sotto quella attiva: non vanno considerate "coperte"
                                             "--disable-features=CalculateNativeWinOcclusion,IntensiveWakeUpThrottling," +
                                             // i video senza audio non vanno in pausa quando la scheda è in background
                                             "BackgroundVideoPauseOptimization,BackgroundVideoTrackOptimization",
            });
    }

    /// <summary>Il motore si è fermato: il prossimo GetEnvironmentAsync ne crea uno nuovo.</summary>
    public static void ResetEnvironment() => _envTask = null;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, args) =>
        {
            Log(args.Exception);
            args.Handled = true; // un errore non deve chiudere il browser
        };

        Directory.CreateDirectory(AppSettings.Dir);
        Settings = AppSettings.Load();
        History = new HistoryStore(Path.Combine(AppSettings.Dir, "history.db"));
        Bookmarks = BookmarkStore.Load();
        Passwords = PasswordStore.Load();
        Passwords.ImportFromEngine(Path.Combine(AppSettings.Dir, "Profile")); // una volta sola
        Downloads.Load();
        Themes.Apply(Settings.Theme, Settings.Accent);
        _appliedTheme = ThemeKey;
        AppIcon.Apply(Settings.Accent);
        NewTabPage.EnsureFiles();
        _contentScriptKey = ContentScriptKey;

        Filters.Updated += () =>
        {
            InvalidateContentScript(); // nuove regole: nuovo script cosmetico
            // Dopo aver letto le liste dell'ad-block restano in memoria solo le regole: si restituisce il resto a Windows.
            Current.Dispatcher.BeginInvoke(TrimMemory, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        };
        _ = Filters.LoadAsync(forceUpdate: false);

        StartupTrace.Mark("dati caricati");
        var urls = UrlArgs(e.Args);
        if (urls.Count == 0 && Settings.Startup == StartupMode.Restore && Settings.LastSession.Count > 0)
            urls = Settings.LastSession.ToList();
        // I gruppi valgono per le schede dell'ultima sessione (anche al riavvio dopo un aggiornamento, che le passa come argomenti)
        var groups = urls.Count > 0 && urls.SequenceEqual(Settings.LastSession) ? Settings.LastSessionGroups : null;
        new MainWindow(isPrivate: false, urls, pinnedUrls: Settings.PinnedTabs, groups: groups).Show();

        // I LightWeb avviati dopo (link da altre app, icona cliccata di nuovo) passano i loro argomenti a questo
        SingleInstance.Listen(args => Current.Dispatcher.BeginInvoke(() => OnSecondLaunch(args)));
        // La copia installata si registra in Windows come browser (compare tra le app predefinite)
        if (DefaultBrowser.IsInstalledCopy && !DefaultBrowser.IsRegistered) DefaultBrowser.Register();

        Updater.Start();
        StartIdleTrim();
    }

    /// <summary>Argomenti che sono link o file (non opzioni): i file diventano indirizzi file:///.</summary>
    static List<string> UrlArgs(IEnumerable<string> args) =>
        args.Where(a => !a.StartsWith('-') && a.Trim().Length > 0)
            .Select(a => File.Exists(a) ? new Uri(Path.GetFullPath(a)).AbsoluteUri : a)
            .ToList();

    static void OnSecondLaunch(string[] args)
    {
        var urls = UrlArgs(args);
        if (urls.Count == 0) { OpenWindow(false); return; } // icona cliccata con LightWeb già aperto: nuova finestra
        foreach (var u in urls) OpenUrl(u); // porta anche la finestra in primo piano
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Updater.ApplyOnExit();
        base.OnExit(e);
    }

    public static void NotifySettingsChanged()
    {
        Settings.Save();
        var theme = ThemeKey;
        if (theme != _appliedTheme)
        {
            _appliedTheme = theme;
            Themes.Apply(Settings.Theme, Settings.Accent);
            NewTabPage.EnsureFiles(); // la pagina Nuova scheda nasce già con i colori del tema
            AppIcon.Apply(Settings.Accent); // icona dell'app del colore d'accento
        }
        // Lo script delle pagine (centinaia di KB) si rigenera e si reinstalla nelle schede
        // solo se è cambiato qualcosa che lo riguarda, non per un tema o la barra dei preferiti.
        var scriptKey = ContentScriptKey;
        if (scriptKey != _contentScriptKey)
        {
            _contentScriptKey = scriptKey;
            InvalidateContentScript();
        }
        SettingsChanged?.Invoke();
    }

    static string _contentScriptKey = "";

    static string ContentScriptKey =>
        $"{Settings.AdblockEnabled}|{Settings.CosmeticFiltering}|{Settings.AutoRejectCookies}|{Settings.NightMode}|" +
        string.Join(",", Settings.ShieldsDownSites.Order(StringComparer.OrdinalIgnoreCase));

    static string _appliedTheme = "";
    // Un tema personalizzato modificato (stesso id, sfondo nuovo) va riapplicato.
    static string ThemeKey => Settings.Theme + "/" + Settings.Accent + "/" + Settings.CustomThemes.FirstOrDefault(c => c.Id == Settings.Theme)?.Background;

    // ================================================================== Script delle pagine

    static string? _contentScript;
    static int _contentScriptVersion;

    /// <summary>Cambia quando lo script delle pagine va rigenerato (regole, protezione, modalità notturna).</summary>
    public static int ContentScriptVersion => _contentScriptVersion;

    public static void InvalidateContentScript()
    {
        _contentScript = null;
        Interlocked.Increment(ref _contentScriptVersion);
    }

    /// <summary>
    /// Script eseguito alla nascita di ogni pagina: filtri cosmetici, blocco degli spot di YouTube
    /// e modalità notturna, secondo le impostazioni.
    /// </summary>
    public static string ContentScript => _contentScript ??= BuildContentScript();

    /// <summary>
    /// Regole di un solo sito (scriptlet come gli spot di Netflix, CSS del sito): si registrano sulla scheda
    /// quando ci si naviga. Vuoto se il sito non ne ha o la protezione è spenta.
    /// </summary>
    public static string SiteScript(string host) =>
        Settings.AdblockEnabled && Filters.IsReady
            ? Filters.BuildSiteScript(host, Settings.ShieldsDownSites, Settings.CosmeticFiltering)
            : "";

    static string BuildContentScript()
    {
        var sb = new System.Text.StringBuilder();
        if (Settings.AdblockEnabled && Filters.IsReady)
        {
            // Gli scriptlet e i CSS dei singoli siti stanno negli script per sito (SiteScript), non qui.
            if (Settings.CosmeticFiltering) sb.Append(Filters.BuildCosmeticScript(Settings.ShieldsDownSites));
            if (!Settings.IsShieldDown("youtube.com")) sb.Append(FilterEngine.YouTubeScript);
        }
        if (Settings.AutoRejectCookies) sb.Append(CookieReject.BuildScript(Settings.ShieldsDownSites));
        if (Settings.NightMode) sb.Append(NightMode.Script);
        sb.Append(LinkScript);
        sb.Append(PasswordScript.Script);
        sb.Append(KeepPlayingScript);
        return sb.ToString();
    }

    /// <summary>
    /// Le schede in background restano vive:
    /// - la pagina risulta sempre "visibile" (alcuni siti mettono in pausa i video quando la scheda è nascosta);
    /// - se un video senza audio (o silenziato) viene fermato mentre la scheda è in background senza che
    ///   l'utente abbia fatto nulla, riparte da solo. LightWeb comunica alla pagina se la scheda è in background
    ///   con __lwSetBg(true/false); la pagina lo passa ai riquadri incorporati (iframe).
    /// </summary>
    const string KeepPlayingScript = """
        (()=>{try{
        const d=document,def=(k,v)=>Object.defineProperty(d,k,{get:()=>v,configurable:true});
        def('hidden',false);def('webkitHidden',false);def('visibilityState','visible');def('webkitVisibilityState','visible');
        const stop=e=>e.stopImmediatePropagation();
        d.addEventListener('visibilitychange',stop,true);d.addEventListener('webkitvisibilitychange',stop,true);
        window.addEventListener('visibilitychange',stop,true);
        let bg=false,input=0;
        const kids=v=>{for(let i=0;i<frames.length;i++){try{frames[i].postMessage({__lwbg:v},'*');}catch(e){}}};
        const set=v=>{bg=!!v;kids(bg);if(!bg)return;for(const el of d.querySelectorAll('video'))resume(el);};
        if(window===window.top)Object.defineProperty(window,'__lwSetBg',{value:set,configurable:true});
        addEventListener('message',e=>{const m=e.data;if(!m||typeof m!=='object')return;
          if('__lwbg' in m&&e.source===parent&&window!==window.top)set(m.__lwbg);
          else if(m.__lwq&&e.source)try{e.source.postMessage({__lwbg:bg},'*');}catch(x){}},true);
        if(window!==window.top)try{parent.postMessage({__lwq:1},'*');}catch(e){}
        for(const t of['pointerdown','keydown','touchstart'])addEventListener(t,()=>{input=Date.now();},true);
        const tries=new WeakMap();
        const silent=v=>v.muted||v.volume===0||(v.mozHasAudio===false)||(v.webkitAudioDecodedByteCount===0&&v.currentTime>1);
        function resume(v){if(!(v instanceof HTMLVideoElement)||!bg||!v.paused||v.ended||!v.__lwWasPlaying||!silent(v))return;
          if(Date.now()-input<2000)return;const n=(tries.get(v)||0)+1;tries.set(v,n);if(n>30)return;
          setTimeout(()=>{if(bg&&v.paused&&!v.ended)v.play().catch(()=>{});},100);}
        d.addEventListener('playing',e=>{if(e.target instanceof HTMLVideoElement)e.target.__lwWasPlaying=true;},true);
        d.addEventListener('pause',e=>{const v=e.target;if(!(v instanceof HTMLVideoElement))return;
          if(!bg&&Date.now()-input<2000)v.__lwWasPlaying=false;resume(v);},true);
        }catch(e){}})();
        """;

    /// <summary>
    /// Clic con la rotellina o Ctrl+clic su un link: invece di aprire e mostrare una nuova scheda,
    /// la pagina chiede a LightWeb di aprirla in background.
    /// </summary>
    const string LinkScript = """
        (()=>{if(window!==window.top||!window.chrome||!chrome.webview)return;
        const link=e=>{for(const n of e.composedPath()){if(n.tagName==='A'&&n.href)return /^https?:/i.test(n.href)?n.href:null;}return null;};
        const bg=(e,u)=>{e.preventDefault();e.stopImmediatePropagation();chrome.webview.postMessage({lw:'openbg',url:u});};
        addEventListener('auxclick',e=>{if(e.button!==1)return;const u=link(e);if(u)bg(e,u);},true);
        addEventListener('click',e=>{if(e.button!==0||!(e.ctrlKey||e.metaKey))return;const u=link(e);if(u)bg(e,u);},true);
        })();
        """;

    public static void OpenWindow(bool isPrivate, string? url = null) =>
        new MainWindow(isPrivate, url == null ? null : new[] { url }).Show();

    static IEnumerable<MainWindow> BrowserWindows => Current.Windows.OfType<MainWindow>();

    /// <summary>Estensioni aggiunte o tolte: il pulsante nella barra compare o sparisce.</summary>
    public static void RefreshExtensionButtons()
    {
        foreach (var w in BrowserWindows) w.RefreshExtensionsButton();
    }

    /// <summary>Apre un indirizzo in una nuova scheda della finestra normale più recente.</summary>
    public static void OpenUrl(string url)
    {
        var w = BrowserWindows.FirstOrDefault(x => x.IsActive && !x.IsPrivate)
                ?? BrowserWindows.LastOrDefault(x => !x.IsPrivate);
        if (w == null) { OpenWindow(false, url); return; }
        _ = w.OpenInNewTab(url);
        if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
        if (!Offscreen) w.Activate();
    }

    public static CoreWebView2Profile? GetProfile() =>
        BrowserWindows.Where(w => !w.IsPrivate).Select(w => w.AnyCore?.Profile).FirstOrDefault(p => p != null);

    public static void ShowSettings(string section, Window? owner)
    {
        if (_settingsWindow == null)
        {
            _settingsWindow = new SettingsWindow();
            if (owner != null) { _settingsWindow.Owner = owner; _settingsWindow.WindowStartupLocation = WindowStartupLocation.CenterOwner; }
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            _settingsWindow.Show();
        }
        if (_settingsWindow.WindowState == WindowState.Minimized) _settingsWindow.WindowState = WindowState.Normal;
        _settingsWindow.ShowSection(section);
        _settingsWindow.Activate();
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern bool SetProcessWorkingSetSize(IntPtr process, nint min, nint max);

    /// <summary>
    /// Compatta la memoria di .NET e restituisce a Windows le pagine non usate.
    /// La modalità Aggressive libera anche la memoria che il GC tiene da parte senza usarla:
    /// misurato, ~60 MB in meno (gli oggetti vivi sono ~35 MB, il GC ne teneva impegnati ~90).
    /// </summary>
    public static void TrimMemory()
    {
        try
        {
            GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            SetProcessWorkingSetSize(System.Diagnostics.Process.GetCurrentProcess().Handle, -1, -1);
        }
        catch { }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct LastInputInfo { public uint Size; public uint Time; }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool GetLastInputInfo(ref LastInputInfo info);

    /// <summary>Da quanto tempo l'utente non tocca mouse e tastiera (in tutto Windows).</summary>
    static TimeSpan UserIdleTime()
    {
        var li = new LastInputInfo { Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<LastInputInfo>() };
        return GetLastInputInfo(ref li) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - li.Time)) : TimeSpan.Zero;
    }

    /// <summary>
    /// Ogni tanto, se LightWeb non è in uso (finestre in secondo piano o utente fermo) e il GC tiene da parte
    /// molta memoria che non usa, la si restituisce. Mai mentre si sta usando il browser: la pulizia
    /// ferma la finestra per qualche decina di millisecondi.
    /// </summary>
    static void StartIdleTrim()
    {
        var timer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.ApplicationIdle)
        { Interval = TimeSpan.FromSeconds(45) };
        timer.Tick += (_, _) =>
        {
            bool inUse = BrowserWindows.Any(w => w.IsActive && w.WindowState != WindowState.Minimized);
            if (inUse && UserIdleTime() < TimeSpan.FromSeconds(30)) return;
            long unused = GC.GetGCMemoryInfo().TotalCommittedBytes - GC.GetTotalMemory(false);
            if (unused < 24L * 1024 * 1024) return;
            TrimMemory();
        };
        timer.Start();
    }

    /// <summary>Se tutte le finestre sono ridotte a icona, LightWeb non è in uso: si libera la memoria.</summary>
    public static void TrimMemoryIfIdle()
    {
        if (BrowserWindows.All(w => w.WindowState == WindowState.Minimized)) TrimMemory();
    }

    public static void Log(Exception ex)
    {
        try { File.AppendAllText(Path.Combine(AppSettings.Dir, "error.log"), $"[{DateTime.Now}] {ex}\n\n"); } catch { }
    }
}
