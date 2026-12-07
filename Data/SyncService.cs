using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Threading;

namespace LightWeb.Data;

/// <summary>
/// Sincronizzazione tra PC (Windows e Linux) attraverso una cartella condivisa: Google Drive, Syncthing,
/// Dropbox, Nextcloud… LightWeb non parla con nessun server: legge e scrive file in quella cartella.
///
/// <para>Formato (uguale nella versione Linux, vedi linux/lightweb/sync.py):</para>
/// <code>
/// &lt;cartella&gt;/LightWeb/devices/&lt;id-del-PC&gt;.json
/// { "format": 1, "device": id, "name": nome, "platform": "windows"|"linux", "updated": ms,
///   "items": { chiave: { "t": ms, "v": valore } },
///   "history": [[url, titolo, visite, ultimaVisitaMs], ...],
///   "historyDeleted": { url: ms }, "historyClearedAt": ms }
/// </code>
/// Ogni PC scrive SOLO il proprio file e legge quelli degli altri: due PC non scrivono mai lo stesso file,
/// quindi i servizi di sincronizzazione non creano copie in conflitto. Per ogni voce vince la modifica più recente.
/// </summary>
public static class SyncService
{
    public const int Format = 1;
    const int HistoryLimit = 3000;

    static string StatePath => Path.Combine(AppSettings.Dir, "sync-state.json");
    static string DevicesDir(string folder) => Path.Combine(folder, "LightWeb", "devices");

    static readonly JsonSerializerOptions Compact = new() { WriteIndented = false };

    /// <summary>Stato locale: per ogni voce l'ultimo valore conosciuto e quando è cambiato.</summary>
    sealed class State
    {
        public Dictionary<string, Entry> Items { get; set; } = new();
        public Dictionary<string, long> HistoryDeleted { get; set; } = new();
        public long HistoryClearedAt { get; set; }
        /// <summary>Per ogni altro PC, l'ultimo "updated" già unito (per non rifare il lavoro).</summary>
        public Dictionary<string, long> Seen { get; set; } = new();
    }

    sealed class Entry
    {
        public long T { get; set; }
        public string V { get; set; } = "";
    }

    public sealed record DeviceInfo(string Id, string Name, string Platform, DateTime Updated, bool IsThis);

    static State _state = new();
    static DispatcherTimer? _debounce, _periodic;
    static FileSystemWatcher? _watcher;
    static bool _running, _again;

    public static DateTime? LastSync { get; private set; }
    public static string LastError { get; private set; } = "";
    public static List<DeviceInfo> Devices { get; private set; } = new();
    public static event Action? StatusChanged;

    public static bool Enabled => App.Settings.SyncFolder is { Length: > 0 } f && Directory.Exists(f);

    static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    // ================================================================== Avvio e trigger

    public static void Start()
    {
        _state = LoadState();
        App.Settings.Save(); // fissa l'id di questo PC se è appena stato creato

        _debounce = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _debounce.Tick += (_, _) => { _debounce.Stop(); _ = SyncNow(); };
        _periodic = new DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
        _periodic.Tick += (_, _) => _ = SyncNow();
        _periodic.Start();

        App.SettingsChanged += Schedule;
        App.Bookmarks.Changed += Schedule;
        NewTabPage.Changed += Schedule;
        App.History.Deleted += OnHistoryDeleted;

        Restart();
    }

    /// <summary>Cartella cambiata (o impostata la prima volta): si osserva quella nuova e si sincronizza subito.</summary>
    public static void Restart()
    {
        _watcher?.Dispose();
        _watcher = null;
        if (!Enabled) { Devices = new(); StatusChanged?.Invoke(); return; }
        try
        {
            var dir = DevicesDir(App.Settings.SyncFolder);
            Directory.CreateDirectory(dir);
            // Gli altri PC aggiornano il loro file: lo si legge poco dopo (il tempo che il servizio finisca di scriverlo).
            _watcher = new FileSystemWatcher(dir, "*.json") { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName };
            FileSystemEventHandler h = (_, e) =>
            {
                if (!Path.GetFileNameWithoutExtension(e.Name ?? "").Equals(App.Settings.DeviceId, StringComparison.OrdinalIgnoreCase))
                    System.Windows.Application.Current?.Dispatcher.BeginInvoke(Schedule);
            };
            _watcher.Changed += h;
            _watcher.Created += h;
            _watcher.Renamed += (_, e) => h(null!, e);
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) { App.Log(ex); }
        _ = SyncNow();
    }

    static void Schedule()
    {
        if (!Enabled || _debounce == null) return;
        _debounce.Stop();
        _debounce.Start();
    }

    static void OnHistoryDeleted(string? url)
    {
        if (url == null) { _state.HistoryClearedAt = Now; _state.HistoryDeleted.Clear(); }
        else _state.HistoryDeleted[url] = Now;
        SaveState();
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(Schedule);
    }

    // ================================================================== Le voci sincronizzate

    sealed record Item(string Key, Func<JsonNode?> Get, Action<JsonNode?> Set);

    static AppSettings S => App.Settings;

    static JsonNode? Str(string s) => JsonValue.Create(s);
    static JsonNode? Bool(bool b) => JsonValue.Create(b);
    static string AsStr(JsonNode? n, string def) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : def;
    static bool AsBool(JsonNode? n, bool def) => n is JsonValue v && v.TryGetValue<bool>(out var b) ? b : def;

    static readonly Item[] Items =
    {
        new("settings.theme", () => Str(S.Theme), n => S.Theme = AsStr(n, S.Theme)),
        new("settings.accent", () => Str(S.Accent), n => S.Accent = AsStr(n, S.Accent)),
        new("settings.customThemes",
            () => new JsonArray(S.CustomThemes.Select(c => (JsonNode)new JsonObject
                { ["id"] = c.Id, ["name"] = c.Name, ["background"] = c.Background, ["accent"] = c.Accent }).ToArray()),
            n => S.CustomThemes = (n as JsonArray)?.OfType<JsonObject>().Select(o => new CustomTheme
            {
                Id = AsStr(o["id"], ""), Name = AsStr(o["name"], "Tema"),
                Background = AsStr(o["background"], "#1F2023"), Accent = AsStr(o["accent"], "#4C8DF6"),
            }).Where(c => c.Id.Length > 0).ToList() ?? new()),
        new("settings.searchEngine", () => Str(S.SearchEngine), n => S.SearchEngine = AsStr(n, S.SearchEngine)),
        new("settings.customSearchUrl", () => Str(S.CustomSearchUrl), n => S.CustomSearchUrl = AsStr(n, S.CustomSearchUrl)),
        new("settings.homePage", () => Str(S.HomePage), n => S.HomePage = AsStr(n, S.HomePage)),
        new("settings.nightMode", () => Bool(S.NightMode), n => S.NightMode = AsBool(n, S.NightMode)),
        new("settings.showBookmarksBar", () => Bool(S.ShowBookmarksBar), n => S.ShowBookmarksBar = AsBool(n, S.ShowBookmarksBar)),
        new("settings.newTabShortcuts", () => Bool(S.NewTabShortcuts), n => S.NewTabShortcuts = AsBool(n, S.NewTabShortcuts)),
        new("settings.adblock", () => Bool(S.AdblockEnabled), n => S.AdblockEnabled = AsBool(n, S.AdblockEnabled)),
        new("settings.cosmetic", () => Bool(S.CosmeticFiltering), n => S.CosmeticFiltering = AsBool(n, S.CosmeticFiltering)),
        new("settings.strictTracking", () => Bool(S.StrictTracking), n => S.StrictTracking = AsBool(n, S.StrictTracking)),
        new("settings.autoRejectCookies", () => Bool(S.AutoRejectCookies), n => S.AutoRejectCookies = AsBool(n, S.AutoRejectCookies)),
        new("settings.shieldsDownSites",
            () => new JsonArray(S.ShieldsDownSites.Order(StringComparer.OrdinalIgnoreCase).Select(s => (JsonNode?)JsonValue.Create(s)).ToArray()),
            n => S.ShieldsDownSites = new HashSet<string>((n as JsonArray)?.Select(x => AsStr(x, "")).Where(x => x.Length > 0) ?? [],
                                                         StringComparer.OrdinalIgnoreCase)),
        new("quickLinks",
            () => new JsonArray((S.QuickLinks ?? new()).Select(q => (JsonNode)new JsonObject { ["title"] = q.Title, ["url"] = q.Url }).ToArray()),
            n => S.QuickLinks = (n as JsonArray)?.OfType<JsonObject>()
                .Select(o => new QuickLink { Title = AsStr(o["title"], ""), Url = AsStr(o["url"], "") })
                .Where(q => q.Url.Length > 0).ToList() ?? new()),
        new("bookmarks",
            () => new JsonObject { ["bar"] = Nodes(App.Bookmarks.Bar.Children), ["other"] = Nodes(App.Bookmarks.Other.Children) },
            n =>
            {
                App.Bookmarks.Bar.Children = FromNodes(n?["bar"] as JsonArray);
                App.Bookmarks.Other.Children = FromNodes(n?["other"] as JsonArray);
            }),
    };

    static JsonArray Nodes(List<BookmarkNode>? list) => new((list ?? new()).Select(b => (JsonNode)(b.IsFolder
        ? new JsonObject { ["title"] = b.Title, ["children"] = Nodes(b.Children) }
        : new JsonObject { ["title"] = b.Title, ["url"] = b.Url })).ToArray());

    static List<BookmarkNode> FromNodes(JsonArray? arr) => arr?.OfType<JsonObject>().Select(o =>
        o["url"] is { } u
            ? new BookmarkNode { Title = AsStr(o["title"], ""), Url = AsStr(u, "") }
            : new BookmarkNode { Title = AsStr(o["title"], ""), Children = FromNodes(o["children"] as JsonArray) }).ToList() ?? new();

    // ================================================================== Sincronizzazione

    public static async Task SyncNow()
    {
        if (!Enabled) return;
        if (_running) { _again = true; return; }
        _running = true;
        try
        {
            do
            {
                _again = false;
                await SyncOnce();
            } while (_again);
            LastError = "";
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            App.Log(ex);
        }
        finally
        {
            _running = false;
            StatusChanged?.Invoke();
        }
    }

    static async Task SyncOnce()
    {
        var folder = S.SyncFolder;
        var dir = DevicesDir(folder);
        var me = S.DeviceId;
        long now = Now;

        // 1. File degli altri PC (letti in background)
        var remotes = await Task.Run(() => ReadDevices(dir, me));

        // 2. Modifiche fatte qui dall'ultima volta.
        // Primo ingresso di questo PC in una cartella dove ci sono già altri PC: i suoi valori contano
        // come "vecchissimi", così prende quelli degli altri invece di sovrascriverli con i propri default.
        bool joining = _state.Items.Count == 0 && remotes.Count > 0;
        var current = Items.ToDictionary(i => i.Key, i => i.Get()?.ToJsonString(Compact) ?? "null");
        foreach (var (key, v) in current)
            if (!_state.Items.TryGetValue(key, out var e) || e.V != v)
                _state.Items[key] = new Entry { T = joining ? 0 : now, V = v };

        // 3. Per ogni voce vince la più recente
        bool settingsChanged = false, bookmarksChanged = false, linksChanged = false;
        foreach (var item in Items)
        {
            var local = _state.Items[item.Key];
            JsonObject? best = null;
            long bestT = local.T;
            foreach (var r in remotes)
                if (r.Doc["items"]?[item.Key] is JsonObject e && e["t"]?.GetValue<long>() is long t && t > bestT)
                { best = e; bestT = t; }
            if (best == null) continue;

            var remoteValue = best["v"]?.ToJsonString(Compact) ?? "null";
            if (remoteValue != local.V)
            {
                item.Set(best["v"]?.DeepClone());
                if (item.Key == "bookmarks") bookmarksChanged = true;
                else if (item.Key == "quickLinks") linksChanged = true;
                else settingsChanged = true;
            }
            // Salvato con il valore come lo scrive questo PC (così non sembra una modifica locale) e l'ora dell'altro.
            _state.Items[item.Key] = new Entry { T = bestT, V = item.Get()?.ToJsonString(Compact) ?? "null" };
        }

        // 4. Cronologia: cancellazioni e visite degli altri PC
        var newRemotes = remotes.Where(r => !_state.Seen.TryGetValue(r.Id, out var seen) || seen != r.Updated).ToList();
        if (newRemotes.Count > 0)
        {
            await Task.Run(() =>
            {
                foreach (var r in newRemotes)
                {
                    long cleared = r.Doc["historyClearedAt"]?.GetValue<long>() ?? 0;
                    if (cleared > _state.HistoryClearedAt)
                    {
                        App.History.ClearOlder(cleared);
                        _state.HistoryClearedAt = cleared;
                    }
                    if (r.Doc["historyDeleted"] is JsonObject del)
                        foreach (var (url, t) in del)
                            if (t?.GetValue<long>() is long ms)
                            {
                                App.History.DeleteIfOlder(url, ms);
                                if (!_state.HistoryDeleted.TryGetValue(url, out var mine) || mine < ms) _state.HistoryDeleted[url] = ms;
                            }
                    if (r.Doc["history"] is JsonArray hist)
                    {
                        var rows = new List<HistoryStore.SyncRow>();
                        foreach (var h in hist.OfType<JsonArray>())
                        {
                            if (h.Count < 4) continue;
                            var url = AsStr(h[0], "");
                            long last = h[3]?.GetValue<long>() ?? 0;
                            if (url.Length == 0 || last <= _state.HistoryClearedAt) continue;
                            if (_state.HistoryDeleted.TryGetValue(url, out var d) && last <= d) continue;
                            rows.Add(new(url, AsStr(h[1], ""), h[2]?.GetValue<long>() ?? 1, last));
                        }
                        App.History.MergeRemote(rows);
                    }
                    _state.Seen[r.Id] = r.Updated;
                }
            });
        }
        // Le cancellazioni vecchie di 60 giorni non servono più (gli altri PC le hanno già viste)
        long cutoff = now - TimeSpan.FromDays(60).Ticks / TimeSpan.TicksPerMillisecond;
        foreach (var k in _state.HistoryDeleted.Where(x => x.Value < cutoff).Select(x => x.Key).ToList()) _state.HistoryDeleted.Remove(k);

        // 5. Si applicano le modifiche arrivate
        if (bookmarksChanged) App.Bookmarks.Save();
        if (settingsChanged || linksChanged) App.NotifySettingsChanged();
        if (linksChanged) NewTabPage.NotifyChanged();
        SaveState();

        // 6. Si scrive il file di questo PC
        var history = await Task.Run(() => App.History.ExportRecent(HistoryLimit));
        var doc = new JsonObject
        {
            ["format"] = Format,
            ["device"] = me,
            ["name"] = S.DeviceName,
            ["platform"] = "windows",
            ["updated"] = Now,
            ["items"] = new JsonObject(_state.Items.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)new JsonObject
            {
                ["t"] = kv.Value.T,
                ["v"] = JsonNode.Parse(kv.Value.V),
            }))),
            ["history"] = new JsonArray(history.Select(h => (JsonNode)new JsonArray(h.Url, h.Title, h.Visits, h.LastMs)).ToArray()),
            ["historyDeleted"] = new JsonObject(_state.HistoryDeleted.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value))),
            ["historyClearedAt"] = _state.HistoryClearedAt,
        };
        var json = doc.ToJsonString(Compact);
        await Task.Run(() =>
        {
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, me + ".json");
            var tmp = Path.Combine(dir, "." + me + ".tmp");
            File.WriteAllText(tmp, json);
            File.Move(tmp, path, overwrite: true); // sostituzione in un colpo: gli altri non leggono mai un file a metà
        });

        LastSync = DateTime.Now;
        Devices = remotes.Select(r => new DeviceInfo(r.Id, r.Name, r.Platform, DateTimeOffset.FromUnixTimeMilliseconds(r.Updated).LocalDateTime, false))
            .Prepend(new DeviceInfo(me, S.DeviceName, "windows", DateTime.Now, true)).ToList();
    }

    sealed record Remote(string Id, string Name, string Platform, long Updated, JsonObject Doc);

    static List<Remote> ReadDevices(string dir, string me)
    {
        var list = new List<Remote>();
        if (!Directory.Exists(dir)) return list;
        foreach (var f in Directory.EnumerateFiles(dir, "*.json"))
        {
            var id = Path.GetFileNameWithoutExtension(f);
            // Copie in conflitto create dai servizi (es. "abc (1).json") o il file di questo PC: si saltano
            if (id.Equals(me, StringComparison.OrdinalIgnoreCase) || id.Contains(' ') || id.Contains("conflict", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                if (JsonNode.Parse(File.ReadAllText(f)) is not JsonObject doc) continue;
                if ((doc["format"]?.GetValue<int>() ?? 0) > Format) continue; // versione più nuova: non la si tocca
                list.Add(new Remote(AsStr(doc["device"], id), AsStr(doc["name"], id), AsStr(doc["platform"], "?"),
                                    doc["updated"]?.GetValue<long>() ?? 0, doc));
            }
            catch { /* file a metà o rovinato: si riprova al prossimo giro */ }
        }
        return list;
    }

    // ================================================================== Stato locale

    static State LoadState()
    {
        try
        {
            if (File.Exists(StatePath) && JsonSerializer.Deserialize<State>(File.ReadAllText(StatePath)) is { } s) return s;
        }
        catch { }
        return new State();
    }

    static void SaveState()
    {
        try { File.WriteAllText(StatePath, JsonSerializer.Serialize(_state)); } catch (Exception ex) { App.Log(ex); }
    }

    /// <summary>Esce dalla sincronizzazione: il file di questo PC viene tolto dalla cartella condivisa.</summary>
    public static void RemoveThisDevice(string folder)
    {
        try
        {
            var f = Path.Combine(DevicesDir(folder), App.Settings.DeviceId + ".json");
            if (File.Exists(f)) File.Delete(f);
        }
        catch (Exception ex) { App.Log(ex); }
    }
}
