using System.Windows;
using System.Windows.Controls;
using LightWeb.Data;

namespace LightWeb;

/// <summary>Scheda o finestra chiusa, da poter riaprire (Ctrl+Maiusc+T o Cronologia → Chiuse di recente).</summary>
public sealed class ClosedItem
{
    public string Title { get; init; } = "";
    /// <summary>Indirizzo della scheda chiusa (null per una finestra).</summary>
    public string? Url { get; init; }
    /// <summary>Schede e gruppi della finestra chiusa (null per una scheda).</summary>
    public List<string>? Urls { get; init; }
    public List<SavedTabGroup>? Groups { get; init; }
    public Rect Bounds { get; init; }
    public bool Maximized { get; init; }
    public bool IsWindow => Urls != null;
}

public partial class MainWindow
{
    /// <summary>Le ultime schede e finestre chiuse (di tutte le finestre normali), la più recente per prima.</summary>
    static readonly List<ClosedItem> RecentlyClosed = new();

    static void Remember(ClosedItem item)
    {
        RecentlyClosed.Insert(0, item);
        if (RecentlyClosed.Count > 25) RecentlyClosed.RemoveAt(RecentlyClosed.Count - 1);
    }

    void RememberClosedTab(BrowserTab tab)
    {
        var url = CurrentUrl(tab);
        if (url.Length == 0 || tab.IsPrivate || NewTabPage.Is(url)) return; // le schede in incognito non si riaprono
        Remember(new ClosedItem { Title = tab.Title, Url = url });
    }

    /// <summary>Chiudendo una finestra (non l'ultima) la si può riaprire con tutte le sue schede.</summary>
    void RememberClosedWindow()
    {
        if (IsPrivate) return;
        bool others = Application.Current.Windows.OfType<MainWindow>().Any(w => w != this && !w.IsPrivate && !w._closing);
        if (!others) return; // l'ultima finestra si riapre con "Riprendi da dove avevi lasciato"
        var (urls, groups) = SessionWithGroups();
        if (urls.Count == 0) return;
        var first = _tabs.FirstOrDefault(t => !t.IsPrivate && !t.IsPinned)?.Title ?? "";
        Remember(new ClosedItem
        {
            Title = urls.Count == 1 ? first : $"Finestra con {urls.Count} schede ({first})",
            Urls = urls, Groups = groups,
            Bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds,
            Maximized = WindowState == WindowState.Maximized,
        });
    }

    void ReopenLastClosed()
    {
        if (RecentlyClosed.Count == 0) return;
        Reopen(RecentlyClosed[0]);
    }

    void Reopen(ClosedItem item)
    {
        RecentlyClosed.Remove(item);
        if (!item.IsWindow)
        {
            _ = NewTab(item.Url);
            return;
        }
        var w = new MainWindow(isPrivate: false, item.Urls, groups: item.Groups)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = item.Bounds.Left, Top = item.Bounds.Top, Width = item.Bounds.Width, Height = item.Bounds.Height,
        };
        w.Show();
        if (item.Maximized) w.WindowState = WindowState.Maximized;
    }

    /// <summary>Sottomenu "Chiuse di recente" (nella Cronologia del menu ☰).</summary>
    MenuItem? RecentlyClosedMenu()
    {
        if (RecentlyClosed.Count == 0) return null;
        var m = new MenuItem { Header = "Chiuse di recente", Icon = Glyph("") };
        bool firstItem = true;
        foreach (var item in RecentlyClosed.Take(12).ToList())
        {
            var host = item.Url != null ? HostOf(item.Url) : "";
            var img = host.Length > 0 ? FaviconCache.Get(host) : null;
            var title = item.Title.Length > 60 ? item.Title[..57] + "…" : item.Title;
            var mi = new MenuItem
            {
                Header = (title.Length > 0 ? title : item.Url ?? "").Replace("_", "__"),
                Icon = item.IsWindow ? Glyph("") : img != null ? new Image { Source = img, Width = 16, Height = 16 } : Glyph(""),
                InputGestureText = firstItem ? "Ctrl+Maiusc+T" : "",
                ToolTip = item.Url ?? string.Join("\n", item.Urls!.Take(10)),
            };
            mi.Click += (_, _) => Reopen(item);
            m.Items.Add(mi);
            firstItem = false;
        }
        return m;
    }
}
