using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace LightWeb;

/// <summary>
/// Ctrl+Tab nell'ordine di uso (come Alt+Tab: tenendo Ctrl si scorre, lasciandolo si apre la scheda scelta)
/// e anteprima della pagina passando col mouse su una scheda.
/// </summary>
public partial class MainWindow
{
    // ================================================================== Ctrl+Tab

    /// <summary>Schede dalla più recente alla meno recente.</summary>
    readonly List<BrowserTab> _mru = new();
    Popup? _switcher;
    ListBox? _switchList;
    DispatcherTimer? _ctrlWatch;

    void TouchMru(BrowserTab tab)
    {
        _mru.Remove(tab);
        _mru.Insert(0, tab);
    }

    List<BrowserTab> MruTabs()
    {
        _mru.RemoveAll(t => !_tabs.Contains(t));
        return _mru.Concat(_tabs.Where(t => !_mru.Contains(t))).ToList();
    }

    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    static bool CtrlDown => (GetAsyncKeyState(0x11) & 0x8000) != 0;

    void CtrlTab(bool back)
    {
        var tabs = MruTabs();
        if (tabs.Count < 2) return;
        if (_switcher is { IsOpen: true } && _switchList != null)
        {
            int n = _switchList.Items.Count;
            _switchList.SelectedIndex = (_switchList.SelectedIndex + (back ? n - 1 : 1)) % n;
            _switchList.ScrollIntoView(_switchList.SelectedItem);
            return;
        }
        // Ctrl già rilasciato (tasto premuto e lasciato in fretta): si passa subito alla scheda usata prima
        if (!CtrlDown) { Activate(back ? tabs[^1] : tabs[1]); return; }
        ShowSwitcher(tabs, back ? tabs.Count - 1 : 1);
    }

    void ShowSwitcher(List<BrowserTab> tabs, int selected)
    {
        _switchList = new ListBox
        {
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), MaxHeight = 460, Focusable = false,
            ItemsSource = tabs.Select(t => new TabHit(t, this, t.Title, TabSub(t), t.Favicon)).ToList(),
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_switchList, ScrollBarVisibility.Disabled);
        _switchList.ItemContainerStyle = (Style)TabSearchList.ItemContainerStyle;
        _switchList.ItemTemplate = TabSearchList.ItemTemplate;
        _switchList.SelectedIndex = selected;
        _switchList.AddHandler(UIElement.PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler((_, e) =>
        {
            if ((e.OriginalSource as FrameworkElement)?.DataContext is TabHit h) { CloseSwitcher(); Activate(h.Tab); }
        }), true);

        var title = new TextBlock { Text = "Schede usate di recente", FontSize = 12, Foreground = Themes.Brush("TextDim"), Margin = new Thickness(10, 2, 0, 6) };
        _switcher = new Popup
        {
            Child = new Border
            {
                Child = new StackPanel { Children = { title, _switchList } }, Width = 420, Padding = new Thickness(8), Margin = new Thickness(14),
                CornerRadius = new CornerRadius(12), Background = Themes.Brush("PanelBg"), BorderBrush = Themes.Brush("Line"), BorderThickness = new Thickness(1),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 4, Opacity = 0.5, Color = Colors.Black },
            },
            AllowsTransparency = true, StaysOpen = true, PlacementTarget = WebHost, Placement = PlacementMode.Center,
        };
        _switcher.IsOpen = true;

        // Quando si lascia Ctrl si apre la scheda scelta (controllato ogni 40 ms: la pagina web non passa
        // sempre a LightWeb il rilascio dei tasti)
        _ctrlWatch?.Stop();
        _ctrlWatch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        _ctrlWatch.Tick += (_, _) =>
        {
            if (CtrlDown) return;
            var pick = _switchList?.SelectedItem as TabHit;
            CloseSwitcher();
            if (pick != null && _tabs.Contains(pick.Tab)) Activate(pick.Tab);
        };
        _ctrlWatch.Start();
    }

    void CloseSwitcher()
    {
        _ctrlWatch?.Stop();
        _ctrlWatch = null;
        if (_switcher != null) _switcher.IsOpen = false;
        _switcher = null;
        _switchList = null;
    }

    static string TabSub(BrowserTab t)
    {
        var url = CurrentUrl(t);
        if (NewTabPage.Is(url)) return "Nuova scheda";
        var host = HostOf(url);
        var s = host.Length > 0 ? AppSettings.SiteKey(host) : url;
        if (t.Group is { HasName: true } g) s += "  ·  " + g.Name;
        return s;
    }

    // ================================================================== Anteprima passando sulle schede

    Popup? _preview;
    DispatcherTimer? _previewTimer;
    BrowserTab? _previewTab;

    void Tab_MouseEnter(object sender, MouseEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not BrowserTab tab || _dragging) return;
        _previewTab = tab;
        _previewTimer?.Stop();
        // Se un'anteprima è già aperta si passa subito alla nuova scheda, altrimenti si aspetta un attimo
        _previewTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(_preview is { IsOpen: true } ? 60 : 550) };
        _previewTimer.Tick += (_, _) => { _previewTimer?.Stop(); ShowTabPreview(tab, (FrameworkElement)sender); };
        _previewTimer.Start();
    }

    void Tab_MouseLeave(object sender, MouseEventArgs e)
    {
        _previewTimer?.Stop();
        _previewTab = null;
        // Un attimo di tolleranza: passando alla scheda vicina l'anteprima non lampeggia
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        t.Tick += (_, _) => { t.Stop(); if (_previewTab == null) HideTabPreview(); };
        t.Start();
    }

    void HideTabPreview()
    {
        _previewTimer?.Stop();
        if (_preview != null) _preview.IsOpen = false;
    }

    async void ShowTabPreview(BrowserTab tab, FrameworkElement anchor)
    {
        if (_previewTab != tab || _dragging || !_tabs.Contains(tab)) return;
        var stack = new StackPanel { Width = 260 };
        stack.Children.Add(new TextBlock
        {
            Text = tab.Title, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Themes.Brush("TextStrong"),
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(10, 8, 10, 0),
        });
        var sub = TabSub(tab);
        if (tab.IsAsleep) sub += "  ·  a riposo";
        if (tab.IsPlayingAudio) sub += tab.IsMuted ? "  ·  audio disattivato" : "  ·  riproduce audio";
        stack.Children.Add(new TextBlock
        {
            Text = sub, FontSize = 11, Foreground = Themes.Brush("TextDim"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(10, 2, 10, 8),
        });
        var card = new Border
        {
            Child = stack, CornerRadius = new CornerRadius(10), Background = Themes.Brush("PanelBg"), BorderBrush = Themes.Brush("Line"),
            BorderThickness = new Thickness(1), Margin = new Thickness(10, 0, 10, 14), ClipToBounds = true,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Opacity = 0.4, Color = Colors.Black },
        };
        if (_preview != null) _preview.IsOpen = false;
        _preview = new Popup
        {
            Child = card, PlacementTarget = anchor, Placement = PlacementMode.Bottom, VerticalOffset = 4,
            AllowsTransparency = true, StaysOpen = true, IsHitTestVisible = false,
        };
        _preview.IsOpen = true;

        // Miniatura della pagina (non per la scheda aperta, che si vede già, e per quelle senza motore)
        if (tab == _active || tab.View.CoreWebView2 is not { } core) return;
        try
        {
            using var ms = new MemoryStream();
            await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Jpeg, ms);
            if (_previewTab != tab || _preview?.Child != card) return;
            ms.Position = 0;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 520;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            stack.Children.Add(new Image
            {
                Source = bmp, Width = 260, Height = 150, Stretch = Stretch.UniformToFill,
                VerticalAlignment = VerticalAlignment.Top,
            });
        }
        catch { /* senza miniatura resta titolo e sito */ }
    }
}
