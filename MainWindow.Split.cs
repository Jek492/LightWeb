using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Web.WebView2.Wpf;

namespace LightWeb;

/// <summary>
/// Vista divisa: due schede affiancate nella stessa finestra, con una barra in mezzo per cambiare le proporzioni.
/// La coppia resta ricordata: aprendo un'altra scheda la si vede intera, tornando a una delle due ricompare la vista divisa.
/// La barra degli indirizzi mostra la scheda su cui si è cliccato per ultima.
/// </summary>
public partial class MainWindow
{
    BrowserTab? _splitLeft, _splitRight;
    GridSplitter? _splitter;

    bool InSplit(BrowserTab t) => t == _splitLeft || t == _splitRight;
    bool SplitShown => _splitLeft != null && _active != null && InSplit(_active);

    void InitSplit()
    {
        WebHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 200 });
        WebHost.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        WebHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 200 });
        _splitter = new GridSplitter
        {
            Width = 6, HorizontalAlignment = HorizontalAlignment.Stretch, ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            Background = Themes.Brush("TitleBg"), Visibility = Visibility.Collapsed, Cursor = Cursors.SizeWE,
            ToolTip = "Trascina per cambiare le proporzioni · doppio clic per dividere a metà",
        };
        _splitter.SetResourceReference(BackgroundProperty, "TitleBg");
        _splitter.MouseDoubleClick += (_, _) =>
        {
            WebHost.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
            WebHost.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
        };
        Grid.SetColumn(_splitter, 1);
        WebHost.Children.Add(_splitter);
    }

    /// <summary>Mette <paramref name="other"/> accanto alla scheda aperta (a destra).</summary>
    void OpenSplit(BrowserTab left, BrowserTab right)
    {
        if (left == right) return;
        foreach (var t in new[] { _splitLeft, _splitRight }) if (t != null) t.InSplit = false;
        _splitLeft = left;
        _splitRight = right;
        left.InSplit = right.InSplit = true;
        WebHost.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
        WebHost.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
        if (right.IsAsleep) _ = Wake(right);
        Activate(left);
    }

    /// <summary>Vista divisa dal menu ☰: la scheda aperta a sinistra e una nuova scheda a destra.</summary>
    async void SplitWithNewTab()
    {
        if (_active == null) return;
        var left = _active;
        var right = await NewTab(NewTabUrl, activate: false, index: _tabs.IndexOf(left) + 1);
        OpenSplit(left, right);
        Activate(right, focusAddress: true);
    }

    void CloseSplit()
    {
        if (_splitLeft != null) _splitLeft.InSplit = false;
        if (_splitRight != null) _splitRight.InSplit = false;
        _splitLeft = _splitRight = null;
        ApplySplitLayout();
    }

    void SwapSplit()
    {
        if (_splitLeft == null) return;
        (_splitLeft, _splitRight) = (_splitRight, _splitLeft);
        ApplySplitLayout();
    }

    /// <summary>Una scheda della coppia è stata chiusa o spostata: la vista divisa finisce.</summary>
    void SplitTabGone(BrowserTab tab)
    {
        if (InSplit(tab)) CloseSplit();
    }

    /// <summary>Colonne delle pagine: tutte a piena larghezza, o la coppia affiancata (le altre stanno sotto quella di sinistra).</summary>
    void ApplySplitLayout()
    {
        if (_splitter == null) return;
        bool split = SplitShown;
        foreach (var t in _tabs)
        {
            var v = t.View;
            if (split && t == _splitRight) { Grid.SetColumn(v, 2); Grid.SetColumnSpan(v, 1); }
            else { Grid.SetColumn(v, 0); Grid.SetColumnSpan(v, split ? 1 : 3); }
        }
        _splitter.Visibility = split ? Visibility.Visible : Visibility.Collapsed;
        if (!split) return;
        // Tutte e due visibili e in cima (quella aperta per ultima sopra)
        var other = _active == _splitLeft ? _splitRight! : _splitLeft!;
        if (other.View.CoreWebView2 != null)
        {
            other.View.Visibility = Visibility.Visible;
            PlaceView(other.View, top: true);
        }
        else if (other.IsAsleep) _ = Wake(other);
        if (_active?.View.CoreWebView2 != null) PlaceView(_active.View, top: true);
    }

    /// <summary>Clic dentro una delle due pagine affiancate: diventa lei la scheda attiva (barra indirizzi, preferiti…).</summary>
    void OnViewFocused(WebView2 view)
    {
        if (!SplitShown) return;
        var tab = _tabs.FirstOrDefault(t => t.View == view);
        if (tab != null && tab != _active && InSplit(tab)) Activate(tab, focusAddress: false, keepFocus: true);
    }
}
