using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;

namespace LightWeb;

/// <summary>
/// Gruppi di schede: etichetta colorata davanti alla prima scheda (clic = chiudi o apri il gruppo,
/// tasto destro = nome, colore e azioni) e linea dello stesso colore sotto le schede del gruppo.
/// Le schede di un gruppo stanno sempre una accanto all'altra.
/// </summary>
public partial class MainWindow
{
    readonly List<SavedTabGroup> _startGroups;

    void OnTabsChanged(NotifyCollectionChangedEventArgs e)
    {
        bool animate = TakeTabAnimation();
        if (e.Action is NotifyCollectionChangedAction.Add or NotifyCollectionChangedAction.Move
            && e.NewItems?[0] is BrowserTab t && _tabs.Contains(t))
            FitIntoGroups(t);
        if (animate) AnimateTabChange(e); // prima che cambi la disposizione (vedi SlideRemaining)
        RefreshGroups();
        RecomputeTabWidth(animate);
    }

    /// <summary>
    /// Una scheda appena aperta o spostata entra nel gruppo se finisce tra due sue schede,
    /// ed esce dal suo se non ne ha più nessuna accanto: così i gruppi restano sempre uniti.
    /// </summary>
    void FitIntoGroups(BrowserTab t)
    {
        if (t.IsPinned) { t.Group = null; return; }
        int i = _tabs.IndexOf(t);
        var l = i > 0 ? _tabs[i - 1].Group : null;
        var r = i + 1 < _tabs.Count ? _tabs[i + 1].Group : null;
        if (l != null && l == r) t.Group = l;
        else if (t.Group != null && t.Group != l && t.Group != r) t.Group = null;
    }

    void RefreshGroups()
    {
        for (int i = 0; i < _tabs.Count; i++)
        {
            var t = _tabs[i];
            t.GroupStart = t.Group != null && (i == 0 || _tabs[i - 1].Group != t.Group);
            t.GroupFolded = t.Group?.Collapsed == true;
        }
    }

    int FirstIndexOf(TabGroup g) => _tabs.ToList().FindIndex(t => t.Group == g);
    int LastIndexOf(TabGroup g) => _tabs.ToList().FindLastIndex(t => t.Group == g);
    IEnumerable<TabGroup> Groups => _tabs.Select(t => t.Group).OfType<TabGroup>().Distinct();

    /// <summary>Larghezza stimata dell'etichetta (per dividere lo spazio della barra tra le schede).</summary>
    static double ChipWidth(TabGroup g) => g.HasName ? Math.Min(140, 22 + g.Name.Length * 7) + 6 : 20;

    /// <summary>Distanza tra l'inizio dell'elemento della barra e la scheda vera (c'è l'etichetta del gruppo davanti).</summary>
    static double TabLeft(FrameworkElement c) =>
        c is ContentPresenter cp && cp.ContentTemplate?.FindName("tabBorder", cp) is FrameworkElement b && b.IsVisible
            ? b.TranslatePoint(new Point(0, 0), c).X : 0;

    // ------------------------------------------------------------------ Operazioni

    TabGroup NewGroup(BrowserTab tab)
    {
        // Il primo colore non ancora usato in questa finestra
        var used = Groups.Select(g => g.Color).ToHashSet();
        var color = TabGroup.Colors.Select(c => c.Id).FirstOrDefault(c => !used.Contains(c))
                    ?? TabGroup.Colors[Groups.Count() % TabGroup.Colors.Length].Id;
        var group = new TabGroup { Color = color };
        if (tab.Group != null) RemoveFromGroup(tab);
        tab.Group = group;
        RefreshGroups();
        RecomputeTabWidth();
        return group;
    }

    void AddToGroup(BrowserTab tab, TabGroup g)
    {
        if (tab.Group == g || tab.IsPinned) return;
        int last = LastIndexOf(g), from = _tabs.IndexOf(tab);
        if (last < 0 || from < 0) return;
        tab.Group = g;
        int to = from < last ? last : last + 1; // subito dopo l'ultima scheda del gruppo
        if (to != from) _tabs.Move(from, to);
        RefreshGroups();
        RecomputeTabWidth();
    }

    void RemoveFromGroup(BrowserTab tab)
    {
        if (tab.Group is not { } g) return;
        int last = LastIndexOf(g), from = _tabs.IndexOf(tab);
        tab.Group = null;
        if (from != last) _tabs.Move(from, last); // esce a destra del gruppo, che resta unito
        RefreshGroups();
        RecomputeTabWidth();
    }

    void Ungroup(TabGroup g)
    {
        foreach (var t in _tabs.Where(t => t.Group == g)) t.Group = null;
        RefreshGroups();
        RecomputeTabWidth();
    }

    void CloseGroup(TabGroup g)
    {
        foreach (var t in _tabs.Where(t => t.Group == g).ToList()) CloseTab(t);
    }

    async void NewTabInGroup(TabGroup g)
    {
        int last = LastIndexOf(g);
        if (last < 0) return;
        if (g.Collapsed) SetCollapsed(g, false);
        var tab = await NewTab(NewTabUrl, activate: true, index: last + 1, focusAddress: true);
        if (tab.Group != g) { tab.Group = g; RefreshGroups(); RecomputeTabWidth(); }
    }

    void SetCollapsed(TabGroup g, bool collapsed)
    {
        if (g.Collapsed == collapsed) return;
        g.Collapsed = collapsed;
        RefreshGroups();
        RecomputeTabWidth();
    }

    /// <summary>Chiude o riapre il gruppo. Se dentro c'è la scheda aperta, si passa alla più vicina fuori dal gruppo.</summary>
    async void ToggleCollapsed(TabGroup g)
    {
        if (g.Collapsed) { SetCollapsed(g, false); return; }
        if (_active?.Group == g)
        {
            int first = FirstIndexOf(g), last = LastIndexOf(g);
            var other = _tabs.Skip(last + 1).FirstOrDefault(t => !t.GroupFolded)
                        ?? _tabs.Take(first).LastOrDefault(t => !t.GroupFolded);
            SetCollapsed(g, true);
            if (other != null) Activate(other);
            else await NewTab(NewTabUrl, activate: true, index: last + 1, focusAddress: true); // come Chrome
            return;
        }
        SetCollapsed(g, true);
    }

    // ------------------------------------------------------------------ Etichetta e menu del gruppo

    void GroupChip_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not BrowserTab { Group: { } g }) return;
        e.Handled = true;
        if (e.ChangedButton == MouseButton.Left) ToggleCollapsed(g);
        else if (e.ChangedButton == MouseButton.Right) ShowGroupEditor(g, (UIElement)sender);
    }

    /// <summary>Voci per il menu della scheda: nuovo gruppo, aggiungi a un gruppo esistente, togli dal gruppo.</summary>
    void AddGroupMenuItems(ItemsControl menu, BrowserTab tab)
    {
        if (tab.IsPinned) return;
        menu.Items.Add(MenuEntry("Aggiungi a un nuovo gruppo", "", "", () =>
        {
            var g = NewGroup(tab);
            Dispatcher.BeginInvoke(() => { if (ChipOf(g) is { } chip) ShowGroupEditor(g, chip); },
                                   System.Windows.Threading.DispatcherPriority.Loaded);
        }));
        var others = Groups.Where(g => g != tab.Group).ToList();
        if (others.Count > 0)
        {
            // Sottomenu: niente MenuEntry sul padre, il suo Click riceverebbe anche quelli delle voci figlie
            var add = new MenuItem { Header = "Aggiungi al gruppo", Icon = Glyph("") };
            foreach (var g in others)
            {
                var mi = new MenuItem { Header = g.HasName ? g.Name : "Gruppo senza nome", Icon = Dot(g.Brush) };
                mi.Click += (_, _) => AddToGroup(tab, g);
                add.Items.Add(mi);
            }
            menu.Items.Add(add);
        }
        if (tab.Group != null)
            menu.Items.Add(MenuEntry("Togli dal gruppo", "", "", () => RemoveFromGroup(tab)));
    }

    static FrameworkElement Dot(Brush b) =>
        new Ellipse { Width = 10, Height = 10, Fill = b, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

    FrameworkElement? ChipOf(TabGroup g)
    {
        var start = _tabs.FirstOrDefault(t => t.Group == g && t.GroupStart);
        return start != null && Container(start) is ContentPresenter cp
            ? cp.ContentTemplate?.FindName("groupChip", cp) as FrameworkElement : null;
    }

    /// <summary>Finestrella del gruppo (come in Chrome): nome, colore, nuova scheda nel gruppo, separa, chiudi.</summary>
    void ShowGroupEditor(TabGroup g, UIElement target)
    {
        var popup = new Popup
        {
            PlacementTarget = target, Placement = PlacementMode.Bottom, VerticalOffset = 6,
            AllowsTransparency = true, StaysOpen = false,
        };
        var panel = new StackPanel { Width = 250 };

        var name = new TextBox
        {
            Text = g.Name, FontSize = 13, Padding = new Thickness(8, 6, 8, 6), BorderThickness = new Thickness(1),
            Background = Themes.Brush("FieldBg"), Foreground = Themes.Brush("TextMain"), BorderBrush = Themes.Brush("Line"),
            CaretBrush = Themes.Brush("TextStrong"), MaxLength = 40,
        };
        var hint = new TextBlock
        {
            Text = "Nome del gruppo", FontSize = 13, Foreground = Themes.Brush("TextFaint"), IsHitTestVisible = false,
            Margin = new Thickness(11, 7, 0, 0), Visibility = g.HasName ? Visibility.Collapsed : Visibility.Visible,
        };
        name.TextChanged += (_, _) =>
        {
            g.Name = name.Text;
            hint.Visibility = name.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            RecomputeTabWidth();
        };
        name.KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Escape) { popup.IsOpen = false; e.Handled = true; } };
        panel.Children.Add(new Grid { Children = { name, hint }, Margin = new Thickness(0, 0, 0, 10) });

        // Colori
        var colors = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        var rings = new List<(Ellipse Ring, string Id)>();
        foreach (var (id, label, _) in TabGroup.Colors)
        {
            var ring = new Ellipse { Width = 24, Height = 24, StrokeThickness = 2, Stroke = id == g.Color ? Themes.Brush("TextStrong") : Brushes.Transparent };
            var dot = new Ellipse { Width = 16, Height = 16, Fill = TabGroup.BrushOf(id) };
            var cell = new Grid { Width = 26, Height = 26, Margin = new Thickness(0, 0, 0, 0), Cursor = Cursors.Hand, ToolTip = label, Background = Brushes.Transparent };
            cell.Children.Add(ring);
            cell.Children.Add(dot);
            rings.Add((ring, id));
            cell.MouseLeftButtonUp += (_, _) =>
            {
                g.Color = id;
                foreach (var (r, rid) in rings) r.Stroke = rid == id ? Themes.Brush("TextStrong") : Brushes.Transparent;
            };
            colors.Children.Add(cell);
        }
        panel.Children.Add(colors);
        panel.Children.Add(new Border { Height = 1, Background = Themes.Brush("Line"), Margin = new Thickness(0, 4, 0, 4) });

        FrameworkElement Action(string text, string glyph, Action act)
        {
            var row = new Border { Padding = new Thickness(8, 7, 8, 7), CornerRadius = new CornerRadius(6), Background = Brushes.Transparent, Cursor = Cursors.Hand };
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("Icons"), FontSize = 13, Foreground = Themes.Brush("TextDim"), Width = 26, VerticalAlignment = VerticalAlignment.Center });
            sp.Children.Add(new TextBlock { Text = text, FontSize = 13, Foreground = Themes.Brush("TextMain"), VerticalAlignment = VerticalAlignment.Center });
            row.Child = sp;
            row.MouseEnter += (_, _) => row.Background = Themes.Brush("Subtle");
            row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
            row.MouseLeftButtonUp += (_, _) => { popup.IsOpen = false; act(); };
            return row;
        }
        panel.Children.Add(Action("Nuova scheda nel gruppo", "", () => NewTabInGroup(g)));
        panel.Children.Add(Action(g.Collapsed ? "Apri il gruppo" : "Comprimi il gruppo", g.Collapsed ? "" : "", () => ToggleCollapsed(g)));
        panel.Children.Add(Action("Separa il gruppo", "", () => Ungroup(g)));
        panel.Children.Add(Action("Chiudi il gruppo", "", () => CloseGroup(g)));

        popup.Child = new Border
        {
            Child = panel, Padding = new Thickness(12), Margin = new Thickness(10, 0, 10, 14), CornerRadius = new CornerRadius(12),
            Background = Themes.Brush("PanelBg"), BorderBrush = Themes.Brush("Line"), BorderThickness = new Thickness(1),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 16, ShadowDepth = 4, Opacity = 0.45, Color = Colors.Black },
        };
        popup.Opened += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            // La pagina web tiene la tastiera: il focus va dato alla finestra del popup (vedi ShowTabSearch)
            if (PresentationSource.FromVisual(name) is HwndSource src) SetFocus(src.Handle);
            Keyboard.Focus(name);
            name.SelectAll();
        }, System.Windows.Threading.DispatcherPriority.Input);
        popup.IsOpen = true;
    }

    // ------------------------------------------------------------------ Sessione

    /// <summary>Indirizzi delle schede da ricordare e i loro gruppi (per indice in quell'elenco).</summary>
    (List<string> Urls, List<SavedTabGroup> Groups) SessionWithGroups()
    {
        var urls = new List<string>();
        var groups = new List<SavedTabGroup>();
        TabGroup? cur = null;
        foreach (var t in _tabs.Where(t => !t.IsPrivate && !t.IsPinned))
        {
            var url = CurrentUrl(t);
            if (url.Length == 0) continue;
            if (t.Group is { } g)
            {
                if (g != cur)
                    groups.Add(new SavedTabGroup { Name = g.Name, Color = g.Color, Collapsed = g.Collapsed, Start = urls.Count });
                groups[^1].Count++;
            }
            cur = t.Group;
            urls.Add(url);
        }
        return (urls, groups);
    }

    void RestoreGroups(List<SavedTabGroup> saved)
    {
        foreach (var s in saved)
        {
            if (s.Start < 0 || s.Count <= 0 || s.Start + s.Count > _tabs.Count) continue;
            var g = new TabGroup { Name = s.Name, Color = s.Color, Collapsed = s.Collapsed };
            for (int i = s.Start; i < s.Start + s.Count; i++) _tabs[i].Group = g;
            if (_active?.Group == g) g.Collapsed = false; // la scheda aperta deve vedersi
        }
        RefreshGroups();
        RecomputeTabWidth();
    }
}
