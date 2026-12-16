using System.Collections.Specialized;
using System.Windows;
using System.Windows.Media.Animation;

namespace LightWeb;

/// <summary>
/// Animazioni della barra delle schede:
///  - una scheda nuova si allarga da zero (le altre scorrono per farle posto);
///  - chiudendo una scheda quelle a destra scorrono a sinistra invece di saltare;
///  - la larghezza delle schede cambia dolcemente;
///  - chiudendo le schede col mouse la larghezza resta ferma finché il mouse non lascia la barra (come in Chrome):
///    così la ✕ della scheda successiva arriva sotto il mouse e si possono chiudere più schede di fila.
/// Le animazioni valgono solo per le schede aperte e chiuse una alla volta (non per il ripristino all'avvio
/// né per il trascinamento, che ha le sue).
/// </summary>
public partial class MainWindow
{
    /// <summary>La prossima modifica dell'elenco delle schede arriva da NewTab o CloseTab: va animata.</summary>
    bool _animateTabChange;
    /// <summary>Molte schede aperte insieme (ripristino della sessione): niente animazioni.</summary>
    bool _bulkTabs;
    /// <summary>Scheda chiusa col mouse: la larghezza resta ferma finché il mouse è sulla barra.</summary>
    bool _holdTabWidth;
    double _tabWidthTarget = double.NaN;

    void InitTabAnimations()
    {
        TabBar.MouseLeave += (_, _) =>
        {
            if (!_holdTabWidth) return;
            _holdTabWidth = false;
            RecomputeTabWidth(animate: true);
        };
    }

    /// <summary>Prende (e azzera) la richiesta di animare questa modifica.</summary>
    bool TakeTabAnimation()
    {
        bool animate = _animateTabChange && IsLoaded && !_bulkTabs && !_dragging && WindowState != WindowState.Minimized;
        _animateTabChange = false;
        return animate;
    }

    void AnimateTabChange(NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems?[0] is BrowserTab added) GrowIn(added);
        else if (e.Action == NotifyCollectionChangedAction.Remove) SlideRemaining();
    }

    /// <summary>Esegue <paramref name="action"/> dopo il prossimo calcolo della disposizione, prima che venga disegnata.</summary>
    void AfterLayout(Action action)
    {
        EventHandler? h = null;
        h = (_, _) => { LayoutUpdated -= h; action(); };
        LayoutUpdated += h;
    }

    /// <summary>La scheda nuova parte larga zero e si apre.</summary>
    void GrowIn(BrowserTab tab)
    {
        AfterLayout(() =>
        {
            if (Container(tab) is not { } c || c.ActualWidth < 1) return;
            var full = c.ActualWidth;
            var dur = TimeSpan.FromMilliseconds(AnimMs);
            var grow = new DoubleAnimation(0, full, dur) { EasingFunction = Ease };
            grow.Completed += (_, _) => { c.BeginAnimation(MaxWidthProperty, null); c.ClipToBounds = false; };
            c.ClipToBounds = true;
            c.BeginAnimation(MaxWidthProperty, grow);
            c.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, dur) { FillBehavior = FillBehavior.Stop });
        });
    }

    /// <summary>
    /// Una scheda è sparita: le altre sono ancora disegnate dove stavano prima. Si ricorda dov'erano e,
    /// calcolata la nuova disposizione, partono da lì e scorrono al loro posto.
    /// </summary>
    void SlideRemaining()
    {
        var before = new List<(FrameworkElement C, double X)>();
        foreach (var t in _tabs)
            if (Container(t) is { } c && c.ActualWidth > 0) before.Add((c, LayoutX(c) + Shift(c).X));
        before.Add((NewTabBtn, LayoutX(NewTabBtn) + Shift(NewTabBtn).X)); // anche il "+" scorre con le schede
        AfterLayout(() =>
        {
            foreach (var (c, x) in before)
            {
                double dx = x - LayoutX(c);
                if (Math.Abs(dx) > 0.5) SlideX(c, 0, dx);
            }
        });
    }

    void SetTabWidth(double width, bool animate)
    {
        if (!animate || !IsLoaded)
        {
            _tabWidthTarget = width;
            BeginAnimation(TabWidthProperty, null);
            TabWidth = width;
            return;
        }
        if (Math.Abs(width - _tabWidthTarget) < 0.5) return;
        _tabWidthTarget = width;
        BeginAnimation(TabWidthProperty, new DoubleAnimation(width, TimeSpan.FromMilliseconds(AnimMs)) { EasingFunction = Ease });
    }

    /// <summary>Chiusura col mouse (✕ o rotellina): la larghezza resta ferma finché il mouse è sulla barra.</summary>
    void CloseTabWithMouse(BrowserTab tab)
    {
        if (!tab.IsPinned && _tabs.Count > 1) _holdTabWidth = true;
        CloseTab(tab);
    }
}
