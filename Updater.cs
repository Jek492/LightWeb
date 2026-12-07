using System.Windows;
using System.Windows.Threading;
using Velopack;
using Velopack.Sources;

namespace LightWeb;

/// <summary>
/// Aggiornamenti automatici da GitHub Releases: controlla all'avvio e ogni 6 ore,
/// scarica in background e applica l'aggiornamento alla chiusura (o subito con "Riavvia").
/// </summary>
public static class Updater
{
    /// <summary>Repository GitHub dove pubblichi le versioni (lo legge anche release.ps1).</summary>
    public const string RepoUrl = "https://github.com/Jek492/LightWeb";

    static UpdateManager? _mgr;
    static VelopackAsset? _pending;
    static bool _checking, _restart;
    static DispatcherTimer? _timer;

    /// <summary>Un aggiornamento è stato scaricato ed è pronto da applicare.</summary>
    public static event Action? Ready;

    public static bool IsReady => _pending != null;
    public static string? PendingVersion => _pending?.Version.ToString();

    public static void Start()
    {
        _ = CheckAsync();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromHours(6) };
        _timer.Tick += (_, _) => _ = CheckAsync();
        _timer.Start();
    }

    public enum Result { UpToDate, Ready, NotInstalled, Failed }

    static Task<Result>? _running;

    /// <summary>Controllo manuale (pulsante nelle impostazioni). Se c'è una versione nuova la scarica.</summary>
    public static Task<Result> CheckNowAsync(IProgress<int>? progress = null) => CheckAsync(progress);

    static Task<Result> CheckAsync(IProgress<int>? progress = null)
    {
        if (_pending != null) return Task.FromResult(Result.Ready);
        if (_checking && _running != null) return _running; // controllo già in corso: si aspetta quello
        return _running = CheckCoreAsync(progress);
    }

    static async Task<Result> CheckCoreAsync(IProgress<int>? progress)
    {
        _checking = true;
        try
        {
            _mgr ??= new UpdateManager(new GithubSource(RepoUrl, null, false));
            if (!_mgr.IsInstalled) return Result.NotInstalled; // avviato da dotnet run / cartella publish

            var info = await _mgr.CheckForUpdatesAsync();
            if (info == null) return Result.UpToDate;

            await _mgr.DownloadUpdatesAsync(info, p => progress?.Report(p));
            _pending = info.TargetFullRelease;
            _timer?.Stop();
            Application.Current.Dispatcher.Invoke(() => Ready?.Invoke());
            return Result.Ready;
        }
        catch (Exception ex)
        {
            App.Log(ex); // niente rete, GitHub irraggiungibile...: si riprova al prossimo controllo
            return Result.Failed;
        }
        finally
        {
            _checking = false;
        }
    }

    public static string CurrentVersion =>
        System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "?";

    /// <summary>Chiude le finestre normalmente (così la sessione viene salvata) e riavvia aggiornato.</summary>
    public static void RestartNow()
    {
        if (_pending == null) return;
        _restart = true;
        var windows = Application.Current.Windows.OfType<Window>()
            .OrderBy(w => w.IsActive) // la finestra attiva per ultima: è la sua sessione che viene ricordata
            .ToList();
        foreach (var w in windows) w.Close();
    }

    /// <summary>Chiamato all'uscita dall'app: se c'è un aggiornamento scaricato lo installa.</summary>
    public static void ApplyOnExit()
    {
        if (_mgr == null || _pending == null) return;
        try
        {
            // Al riavvio riapre le schede, anche se all'avvio è impostata la pagina iniziale.
            var args = _restart ? App.Settings.LastSession.ToArray() : null;
            _mgr.WaitExitThenApplyUpdates(_pending, silent: true, restart: _restart, restartArgs: args);
        }
        catch (Exception ex)
        {
            App.Log(ex);
        }
    }
}
