using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace LightWeb;

/// <summary>Fasi del caricamento di una pagina, per la barra di caricamento.</summary>
public enum LoadStage { Idle, Started, Content, Dom }

/// <summary>
/// Barra di caricamento: una linea del colore d'accento sotto le barre che avanza mentre la pagina carica.
/// Il motore non dice a che percentuale è il caricamento, quindi la barra segue le fasi (inizio, contenuto in arrivo,
/// documento pronto) e tra una fase e l'altra avanza lentamente da sola; a pagina completa arriva in fondo e sparisce.
/// Mostra sempre la scheda attiva.
/// </summary>
public partial class MainWindow
{
    bool _loadBarShown;

    void SetLoadStage(BrowserTab tab, LoadStage stage)
    {
        if (tab.LoadStage == stage) return;
        tab.LoadStage = stage;
        if (tab == _active) UpdateLoadBar(animate: true);
    }

    /// <param name="animate">false quando si cambia scheda: la barra va subito allo stato della scheda aperta.</param>
    void UpdateLoadBar(bool animate)
    {
        var stage = _active?.LoadStage ?? LoadStage.Idle;
        if (stage == LoadStage.Idle)
        {
            if (animate && _loadBarShown) FinishLoadBar();
            else HideLoadBar();
            return;
        }

        // Dove arriva subito ogni fase, e fin dove avanza piano piano aspettando la successiva
        var (to, creep) = stage switch
        {
            LoadStage.Started => (0.22, 0.5),
            LoadStage.Content => (0.55, 0.78),
            _ => (0.82, 0.94),
        };

        if (!_loadBarShown || !animate)
        {
            LoadBar.BeginAnimation(OpacityProperty, null);
            LoadBar.Opacity = 1;
            LoadBarScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            LoadBarScale.ScaleX = animate ? 0 : to;
            _loadBarShown = true;
        }
        double now = LoadBarScale.ScaleX;
        to = Math.Max(to, now); // la barra non torna mai indietro
        creep = Math.Max(creep, to);
        var a = new DoubleAnimationUsingKeyFrames();
        a.KeyFrames.Add(new EasingDoubleKeyFrame(to, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(animate ? 280 : 0)),
                                                 new CubicEase { EasingMode = EasingMode.EaseOut }));
        a.KeyFrames.Add(new EasingDoubleKeyFrame(creep, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(12)),
                                                 new QuadraticEase { EasingMode = EasingMode.EaseOut }));
        LoadBarScale.BeginAnimation(ScaleTransform.ScaleXProperty, a);
    }

    /// <summary>Pagina caricata: la barra arriva in fondo e poi sparisce in dissolvenza.</summary>
    void FinishLoadBar()
    {
        _loadBarShown = false;
        var fill = new DoubleAnimation(1, TimeSpan.FromMilliseconds(200)) { EasingFunction = Ease };
        LoadBarScale.BeginAnimation(ScaleTransform.ScaleXProperty, fill);
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(300)) { BeginTime = TimeSpan.FromMilliseconds(200) };
        fade.Completed += (_, _) =>
        {
            if (_loadBarShown) return; // nel frattempo è partito un altro caricamento
            LoadBarScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            LoadBarScale.ScaleX = 0;
        };
        LoadBar.BeginAnimation(OpacityProperty, fade);
    }

    void HideLoadBar()
    {
        _loadBarShown = false;
        LoadBar.BeginAnimation(OpacityProperty, null);
        LoadBar.Opacity = 0;
        LoadBarScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        LoadBarScale.ScaleX = 0;
    }
}
