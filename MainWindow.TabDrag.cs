using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;

namespace LightWeb;

/// <summary>
/// Trascinamento delle schede, con animazioni:
///  - nella stessa barra la scheda segue il mouse e le altre scorrono per farle posto;
///  - fuori dalla barra la scheda si stacca: la segue un'anteprima (scheda + pagina) e nella barra si chiude il suo spazio;
///  - sopra la barra di un'altra finestra le schede si aprono per mostrare dove andrà;
///  - lasciata fuori da ogni barra nasce una nuova finestra proprio dove si trova l'anteprima.
/// </summary>
public partial class MainWindow
{
    BrowserTab? _dragTab;
    bool _dragging;
    Point _dragStart;
    /// <summary>Punto della scheda afferrato col mouse (rispetto al suo angolo in alto a sinistra).</summary>
    Point _grab;
    /// <summary>La scheda è stata trascinata fuori dalla barra (la segue l'anteprima).</summary>
    bool _detached;
    MainWindow? _hoverTarget;
    TabDragGhost? _ghost;
    BitmapSource? _dragPreview;
    /// <summary>Posizione dello spazio aperto per una scheda in arrivo da un'altra finestra (-1 = nessuno).</summary>
    int _gapIndex = -1;

    /// <summary>Posizione della prima scheda rispetto all'angolo della finestra (margine della barra, scheda alta 34 su 40).</summary>
    static readonly Vector FirstTabOffset = new(6, 6);

    const int AnimMs = 170;
    static readonly IEasingFunction Ease = Freeze(new CubicEase { EasingMode = EasingMode.EaseOut });
    static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }

    double SlotWidth => TabWidth + 2; // scheda + margine

    void InitTabDrag()
    {
        // Gestiti a livello di finestra: il mouse può uscire dalla barra prima che il trascinamento parta.
        MouseMove += Strip_MouseMove;
        MouseLeftButtonUp += Strip_MouseUp;
        TabStrip.LostMouseCapture += Strip_LostCapture;
        Closed += (_, _) => { _ghost?.Close(); _ghost = null; };
    }

    // ------------------------------------------------------------------ Elementi della barra

    FrameworkElement? Container(BrowserTab t) => TabStrip.ItemContainerGenerator.ContainerFromItem(t) as FrameworkElement;

    static TranslateTransform Shift(FrameworkElement c)
    {
        if (c.RenderTransform is TranslateTransform tt && !tt.IsFrozen) return tt;
        tt = new TranslateTransform();
        c.RenderTransform = tt;
        return tt;
    }

    static double LayoutX(FrameworkElement c) => VisualTreeHelper.GetOffset(c).X;

    /// <summary>Sposta l'elemento (in orizzontale o verticale) con un'animazione, dalla posizione attuale o da <paramref name="from"/>.</summary>
    static void Slide(FrameworkElement c, DependencyProperty prop, double to, double? from = null)
    {
        var tt = Shift(c);
        double cur = (double)tt.GetValue(prop);
        var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(AnimMs)) { From = from ?? cur, EasingFunction = Ease };
        tt.SetValue(prop, to);
        tt.BeginAnimation(prop, a);
    }

    static void SlideX(FrameworkElement c, double to, double? from = null) => Slide(c, TranslateTransform.XProperty, to, from);

    static void SetX(FrameworkElement c, double x)
    {
        var tt = Shift(c);
        tt.BeginAnimation(TranslateTransform.XProperty, null);
        tt.X = x;
    }

    /// <summary>Chiude (o riapre) lo spazio della scheda nella barra: le altre scorrono dolcemente.</summary>
    void Collapse(FrameworkElement c, bool collapse)
    {
        double full = SlotWidth;
        var w = new DoubleAnimation(collapse ? 0 : full, TimeSpan.FromMilliseconds(AnimMs))
        {
            From = double.IsNaN(c.Width) ? (collapse ? full : 0) : c.ActualWidth,
            EasingFunction = Ease,
        };
        if (!collapse)
            w.Completed += (_, _) => { if (!_detached || _dragTab == null) c.BeginAnimation(WidthProperty, null); };
        c.BeginAnimation(WidthProperty, w);
        c.BeginAnimation(OpacityProperty, new DoubleAnimation(collapse ? 0 : 1, TimeSpan.FromMilliseconds(AnimMs)));
        c.ClipToBounds = true;
    }

    /// <summary>Riporta l'elemento allo stato normale (dopo un trascinamento).</summary>
    static void ResetContainer(FrameworkElement c)
    {
        c.BeginAnimation(WidthProperty, null);
        c.BeginAnimation(OpacityProperty, null);
        c.ClipToBounds = false;
        Panel.SetZIndex(c, 0);
    }

    // ------------------------------------------------------------------ Trascinamento

    void Strip_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragTab == null) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            if (!_dragging) _dragTab = null;
            return;
        }
        if (!_dragging)
        {
            var p = e.GetPosition(this);
            if (Math.Abs(p.X - _dragStart.X) < 8 && Math.Abs(p.Y - _dragStart.Y) < 8) return;
            if (!_tabs.Contains(_dragTab)) { _dragTab = null; return; }
            _dragging = true;
            _detached = false;
            _dragPreview = null;
            TabStrip.CaptureMouse();
            if (Container(_dragTab) is { } c) Panel.SetZIndex(c, 1); // sopra le altre mentre scorre
            CapturePreview(_dragTab);
        }
        DragTo(CursorPixels());
    }

    void DragTo(Point cursor)
    {
        var tab = _dragTab!;
        var target = WindowWithTabStripAt(cursor);
        if (target == this)
        {
            if (_detached) Reattach(tab);
            DragInStrip(tab, cursor);
            return;
        }

        if (!_detached) Detach(tab);
        if (target != _hoverTarget)
        {
            _hoverTarget?.HideDropGap(animate: true);
            _hoverTarget = target;
        }
        target?.ShowDropGap(target.TabIndexAt(cursor));
        _ghost?.MoveTo(PixelsToDip(cursor) - (Vector)_grab, compact: target != null);
    }

    /// <summary>La scheda segue il mouse nella sua barra; quando supera la metà di una vicina si scambiano di posto.</summary>
    void DragInStrip(BrowserTab tab, Point cursor)
    {
        if (Container(tab) is not { } c) return;
        // Le schede fissate (più strette) stanno all'inizio e non si scavalcano.
        int pinned = PinnedCount;
        double min = pinned * PinnedSlot;
        double x = TabStrip.PointFromScreen(cursor).X - _grab.X - TabLeft(c); // sinistra dell'elemento (con l'eventuale etichetta)
        double max = Container(_tabs[^1]) is { } lastC ? LayoutX(lastC) + lastC.ActualWidth - c.ActualWidth : x;
        x = Math.Clamp(x, min, Math.Max(min, max));

        // Le schede hanno larghezze diverse (etichette e gruppi chiusi): si scambia di posto con una vicina
        // quando se ne supera la metà; un gruppo chiuso si scavalca tutto insieme.
        for (int guard = 0; guard < _tabs.Count; guard++)
        {
            int from = _tabs.IndexOf(tab), to = -1;
            double center = x + c.ActualWidth / 2;
            if (from + 1 < _tabs.Count && Container(_tabs[from + 1]) is { } rc && center > LayoutX(rc) + rc.ActualWidth / 2)
                to = _tabs[from + 1].Group is { Collapsed: true } rg ? LastIndexOf(rg) : from + 1;
            else if (from - 1 >= pinned)
            {
                var left = _tabs[from - 1];
                int li = left.Group is { Collapsed: true } lg ? FirstIndexOf(lg) : from - 1;
                if (Container(_tabs[li]) is { } lc && center < LayoutX(lc) + lc.ActualWidth / 2) to = li;
            }
            if (to < 0) break;
            MoveAnimated(from, to);
            if (Container(tab) is not { } moved) return;
            c = moved;
            Panel.SetZIndex(c, 1);
        }
        SetX(c, x - LayoutX(c));
    }

    /// <summary>Sposta una scheda nella barra: le altre scivolano dalla vecchia alla nuova posizione.</summary>
    void MoveAnimated(int from, int to)
    {
        var before = new Dictionary<BrowserTab, double>();
        foreach (var t in _tabs)
            if (t != _dragTab && Container(t) is { } c) before[t] = LayoutX(c) + Shift(c).X;
        _tabs.Move(from, to);
        TabStrip.UpdateLayout();
        foreach (var (t, oldX) in before)
        {
            if (Container(t) is not { } c) continue;
            double d = oldX - LayoutX(c);
            if (Math.Abs(d) > 0.5) SlideX(c, 0, d);
        }
    }

    void Detach(BrowserTab tab)
    {
        _detached = true;
        if (Container(tab) is { } c)
        {
            SetX(c, 0);
            if (_tabs.Count > 1) Collapse(c, true); // con una sola scheda la barra non resta vuota
        }
        _ghost ??= new TabDragGhost(tab, Math.Min(TabWidth, 230), IsPrivate);
        if (_dragPreview != null) _ghost.SetPreview(_dragPreview);
        _ghost.MoveTo(PixelsToDip(CursorPixels()) - (Vector)_grab, compact: false);
        _ghost.Appear();
    }

    void Reattach(BrowserTab tab)
    {
        _detached = false;
        _hoverTarget?.HideDropGap(animate: true);
        _hoverTarget = null;
        _ghost?.Disappear();
        if (Container(tab) is { } c)
        {
            if (_tabs.Count > 1) Collapse(c, false);
            Panel.SetZIndex(c, 1);
        }
    }

    void Strip_MouseUp(object sender, MouseButtonEventArgs e)
    {
        var tab = _dragTab;
        if (tab == null) return;
        if (!_dragging) { _dragTab = null; return; }
        e.Handled = true;
        var cursor = CursorPixels();
        FinishDrag(tab, _detached ? WindowWithTabStripAt(cursor) : this, cursor);
    }

    void Strip_LostCapture(object sender, MouseEventArgs e)
    {
        // Per esempio Alt+Tab durante il trascinamento: la scheda torna al suo posto.
        if (_dragging && _dragTab != null) FinishDrag(_dragTab, this, CursorPixels());
    }

    void FinishDrag(BrowserTab tab, MainWindow? target, Point cursor)
    {
        _dragTab = null;
        _dragging = false;
        bool detached = _detached;
        _detached = false;
        var hover = _hoverTarget;
        _hoverTarget = null;
        var ghost = _ghost;
        _ghost = null;
        if (TabStrip.IsMouseCaptured) TabStrip.ReleaseMouseCapture();

        var tabPos = PixelsToDip(cursor) - (Vector)_grab; // dove si trova la scheda trascinata (angolo in alto a sinistra)

        if (!_tabs.Contains(tab)) { ghost?.Close(); hover?.HideDropGap(animate: false); return; }

        if (target != null && target != this)
        {
            // In un'altra finestra: entra nello spazio aperto per lei, scivolando dal punto in cui è stata lasciata.
            hover?.HideDropGap(animate: false);
            if (target != hover) target.HideDropGap(animate: false);
            int index = target.TabIndexAt(cursor);
            ghost?.Close();
            MoveTabTo(tab, target, index);
            target.AnimateArrival(tab, tabPos);
            return;
        }

        hover?.HideDropGap(animate: true);
        var c = Container(tab);

        if (target == null && detached)
        {
            if (_tabs.Count > 1)
            {
                // Nuova finestra proprio dove si trova l'anteprima; l'anteprima svanisce mentre la finestra compare.
                if (c != null) ResetContainer(c);
                DetachToNewWindow(tab, tabPos);
                ghost?.FadeOutAndClose();
                return;
            }
            // Unica scheda: si sposta la finestra.
            if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal;
            Left = tabPos.X - FirstTabOffset.X;
            Top = tabPos.Y - FirstTabOffset.Y;
            ghost?.FadeOutAndClose();
            if (c != null) { ResetContainer(c); SetX(c, 0); }
            return;
        }

        // Nella sua barra (o annullato): la scheda si posa nel suo posto.
        ghost?.FadeOutAndClose();
        if (c == null) return;
        double fromX = Shift(c).X;
        ResetContainer(c);
        if (detached && _tabs.Count > 1)
        {
            // Era staccata: riappare scivolando dal punto in cui è stata lasciata.
            TabStrip.UpdateLayout();
            var now = PixelsToDip(c.PointToScreen(new Point(0, 0)));
            SlideX(c, 0, tabPos.X - now.X);
            Slide(c, TranslateTransform.YProperty, 0, tabPos.Y - now.Y);
        }
        else SlideX(c, 0, fromX);
    }

    // ------------------------------------------------------------------ Finestra di destinazione

    /// <summary>Apre uno spazio nella barra dove andrà la scheda in arrivo da un'altra finestra.</summary>
    void ShowDropGap(int index)
    {
        if (index == _gapIndex) return;
        _gapIndex = index;
        double gap = SlotWidth;
        for (int i = 0; i < _tabs.Count; i++)
            if (Container(_tabs[i]) is { } c) SlideX(c, i >= index ? gap : 0);
    }

    void HideDropGap(bool animate)
    {
        if (_gapIndex < 0) return;
        _gapIndex = -1;
        foreach (var t in _tabs)
            if (Container(t) is { } c) { if (animate) SlideX(c, 0); else SetX(c, 0); }
    }

    /// <summary>La scheda appena arrivata scivola dal punto in cui è stata lasciata (in DIP, coordinate dello schermo) al suo posto.</summary>
    void AnimateArrival(BrowserTab tab, Point fromDip)
    {
        TabStrip.UpdateLayout();
        if (Container(tab) is not { } c) return;
        ResetContainer(c);
        var now = PixelsToDip(c.PointToScreen(new Point(0, 0)));
        SlideX(c, 0, fromDip.X - now.X);
        Slide(c, TranslateTransform.YProperty, 0, fromDip.Y - now.Y);
    }

    // ------------------------------------------------------------------ Anteprima della pagina

    async void CapturePreview(BrowserTab tab)
    {
        if (tab.View.CoreWebView2 is not { } core) return;
        try
        {
            using var ms = new MemoryStream();
            await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Jpeg, ms);
            if (_dragTab != tab) return; // trascinamento già finito
            ms.Position = 0;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 640;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            _dragPreview = bmp;
            _ghost?.SetPreview(bmp);
        }
        catch { /* senza anteprima si vede solo la scheda */ }
    }
}
