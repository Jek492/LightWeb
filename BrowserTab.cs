using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using Microsoft.Web.WebView2.Wpf;

namespace LightWeb;

public sealed class BrowserTab : INotifyPropertyChanged
{
    public BrowserTab(WebView2 view) => View = view;

    /// <summary>Il controllo della pagina. Quando la scheda va a riposo viene sostituito da uno vuoto (senza motore).</summary>
    public WebView2 View { get; set; }

    /// <summary>Finestra che contiene la scheda (cambia quando la scheda viene spostata in un'altra finestra).</summary>
    public MainWindow Owner { get; set; } = null!;

    string? _sleepingUrl;
    /// <summary>
    /// Indirizzo di una scheda a riposo o non ancora caricata: il motore non è attivo e non usa RAM.
    /// Si carica quando la scheda viene aperta.
    /// </summary>
    public string? SleepingUrl
    {
        get => _sleepingUrl;
        set { if (Set(ref _sleepingUrl, value)) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsAsleep))); }
    }
    public bool IsAsleep => _sleepingUrl != null;

    /// <summary>Da quando la scheda non è visibile (per decidere quando sospenderla o metterla a riposo).</summary>
    public DateTime HiddenSince { get; set; } = DateTime.UtcNow;

    /// <summary>Sospesa con TrySuspendAsync: niente CPU, si riprende da sola quando torna visibile.</summary>
    public bool Suspended { get; set; }

    bool _isPlayingAudio;
    /// <summary>La pagina sta riproducendo audio (compare l'altoparlante sulla scheda).</summary>
    public bool IsPlayingAudio
    {
        get => _isPlayingAudio;
        set { if (Set(ref _isPlayingAudio, value)) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowAudio))); }
    }

    bool _isMuted;
    public bool IsMuted
    {
        get => _isMuted;
        set { if (Set(ref _isMuted, value)) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowAudio))); }
    }

    public bool ShowAudio => _isPlayingAudio || _isMuted;

    /// <summary>Scheda in incognito: niente cronologia, cookie separati che spariscono alla chiusura.</summary>
    public bool IsPrivate { get; init; }

    // Script delle pagine registrato su questa scheda (vedi App.ContentScript)
    public string? ScriptId { get; set; }
    public int ScriptVersion { get; set; } = -1;
    public Task? ScriptTask { get; set; }

    /// <summary>Host della pagina principale (serve per capire se una richiesta è di terze parti).</summary>
    public string Host { get; set; } = "";

    /// <summary>URL della navigazione in corso: il documento principale non va mai bloccato.</summary>
    public string? PendingUri { get; set; }

    public int Blocked { get; set; }

    /// <summary>Il motore passa le richieste al blocco annunci (vedi MainWindow.UpdateRequestFilter).</summary>
    public bool RequestFilterOn { get; set; }

    string _title = "Nuova scheda";
    public string Title { get => _title; set => Set(ref _title, string.IsNullOrWhiteSpace(value) ? "Nuova scheda" : value); }

    ImageSource? _favicon;
    public ImageSource? Favicon { get => _favicon; set => Set(ref _favicon, value); }

    bool _isLoading;
    public bool IsLoading { get => _isLoading; set => Set(ref _isLoading, value); }

    bool _isActive;
    public bool IsActive { get => _isActive; set => Set(ref _isActive, value); }

    public event PropertyChangedEventHandler? PropertyChanged;

    bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }
}
