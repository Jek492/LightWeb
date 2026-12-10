using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LightWeb.Data;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace LightWeb;

/// <summary>Estensioni: pulsante nella barra, finestrelle delle estensioni, installazione dal Chrome Web Store.</summary>
public partial class MainWindow
{
    string? _storeOffered;

    public void RefreshExtensionsButton() => UpdateExtensionsButton();

    void UpdateExtensionsButton()
    {
        bool store = _active != null && Extensions.IsStorePage(CurrentUrl(_active));
        ExtensionsBtn.Visibility = !IsPrivate && (App.Settings.Extensions.Count > 0 || store) ? Visibility.Visible : Visibility.Collapsed;
        ExtensionsBtn.Foreground = store && !IsInstalledStorePage() ? Themes.Brush("Accent") : Themes.Brush("TextMain");
    }

    bool IsInstalledStorePage() =>
        _active != null && Extensions.StoreIdOf(CurrentUrl(_active)) is { } id && App.Settings.Extensions.Any(x => x.StoreId == id);

    /// <summary>Su una pagina del Chrome Web Store (dove il pulsante "Aggiungi" non funziona) si propone di installarla in LightWeb.</summary>
    void OfferStoreExtension(string url)
    {
        if (IsPrivate || !Extensions.IsStorePage(url) || Extensions.StoreIdOf(url) is not { } id || _storeOffered == id) return;
        _storeOffered = id;
        if (App.Settings.Extensions.Any(x => x.StoreId == id)) return;
        ShowToast("Clicca qui per aggiungere questa estensione a LightWeb", "", () => _ = InstallFromStore(id));
    }

    public async Task InstallFromStore(string storeId)
    {
        var profile = App.GetProfile();
        if (profile == null) return;
        ShowToast("Installazione dell'estensione…", "");
        try
        {
            var folder = await Task.Run(() => Extensions.DownloadFromStoreAsync(storeId));
            var ext = await Extensions.InstallAsync(profile, folder, storeId);
            var name = Extensions.ReadManifest(folder)?.Name ?? ext.Name;
            ShowToast($"«{name}» aggiunta: la trovi nel pulsante delle estensioni", "", () => Extensions_Click(ExtensionsBtn, new RoutedEventArgs()));
            App.RefreshExtensionButtons();
        }
        catch (Exception ex)
        {
            App.Log(ex);
            ShowToast("Installazione non riuscita: " + ex.Message, "");
        }
    }

    async void Extensions_Click(object sender, RoutedEventArgs e)
    {
        var profile = App.GetProfile();
        var menu = new ContextMenu { PlacementTarget = ExtensionsBtn, Placement = PlacementMode.Bottom };
        var url = _active != null ? CurrentUrl(_active) : "";
        if (Extensions.IsStorePage(url) && Extensions.StoreIdOf(url) is { } sid && !App.Settings.Extensions.Any(x => x.StoreId == sid))
        {
            menu.Items.Add(MenuEntry("Aggiungi questa estensione a LightWeb", "", "", () => _ = InstallFromStore(sid)));
            menu.Items.Add(new Separator { Background = Themes.Brush("Line"), Margin = new Thickness(4) });
        }
        IReadOnlyList<CoreWebView2BrowserExtension> list = Array.Empty<CoreWebView2BrowserExtension>();
        if (profile != null) try { list = Extensions.Mine(await profile.GetBrowserExtensionsAsync()); } catch (Exception ex) { App.Log(ex); }
        foreach (var ext in list.Where(x => x.IsEnabled))
        {
            var info = Extensions.Info(ext.Id);
            var man = info != null ? Extensions.ReadManifest(info.Folder) : null;
            var name = man?.Name is { Length: > 0 } n ? n : ext.Name;
            var item = new MenuItem { Header = name.Replace("_", "__"), Icon = ExtensionIcon(man) };
            if (man?.Popup != null) item.Click += (_, _) => OpenExtensionPopup(ext.Id, man.Popup, name);
            else if (man?.OptionsPage != null) item.Click += (_, _) => _ = NewTab($"chrome-extension://{ext.Id}/{man.OptionsPage}");
            else { item.IsEnabled = false; item.ToolTip = "Questa estensione non ha una finestra: lavora da sola sulle pagine"; }
            menu.Items.Add(item);
        }
        if (list.Count > 0) menu.Items.Add(new Separator { Background = Themes.Brush("Line"), Margin = new Thickness(4) });
        menu.Items.Add(MenuEntry("Gestisci le estensioni", "", "", () => App.ShowSettings("extensions", this)));
        menu.Items.Add(MenuEntry("Chrome Web Store", "", "", () => _ = NewTab("https://chromewebstore.google.com/")));
        menu.IsOpen = true;
    }

    static FrameworkElement ExtensionIcon(Extensions.Manifest? man)
    {
        try
        {
            if (man?.Icon is { } path && File.Exists(path))
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(path);
                bmp.DecodePixelWidth = 32;
                bmp.EndInit();
                return new Image { Source = bmp, Width = 16, Height = 16 };
            }
        }
        catch { }
        return Glyph("");
    }

    /// <summary>Finestrella dell'estensione sotto il pulsante (si chiude cliccando altrove).</summary>
    async void OpenExtensionPopup(string id, string page, string name)
    {
        var view = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.White };
        var win = new Window
        {
            Title = name, Owner = this, WindowStyle = WindowStyle.ToolWindow, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
            Width = 380, Height = 480, Content = view, WindowStartupLocation = WindowStartupLocation.Manual,
        };
        var pt = ExtensionsBtn.PointToScreen(new Point(ExtensionsBtn.ActualWidth, ExtensionsBtn.ActualHeight));
        var dpi = VisualTreeHelper.GetDpi(this);
        win.Left = pt.X / dpi.DpiScaleX - win.Width;
        win.Top = pt.Y / dpi.DpiScaleY + 4;
        win.Deactivated += (_, _) => { try { win.Close(); } catch { } };
        win.Closed += (_, _) => view.Dispose();
        win.Show();
        try
        {
            await view.EnsureCoreWebView2Async(await App.GetEnvironmentAsync());
            var core = view.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = true;
            core.DocumentTitleChanged += (_, _) => { if (core.DocumentTitle.Length > 0) win.Title = core.DocumentTitle; };
            // Link aperti dalla finestrella: in una scheda normale
            core.NewWindowRequested += (_, a) => { a.Handled = true; _ = NewTab(a.Uri); };
            core.NavigationCompleted += async (_, _) =>
            {
                // Dimensione del contenuto (come fa Chrome con i popup delle estensioni)
                try
                {
                    var json = await core.ExecuteScriptAsync("JSON.stringify([document.documentElement.scrollWidth, document.documentElement.scrollHeight])");
                    var size = System.Text.Json.JsonSerializer.Deserialize<string>(json);
                    var wh = System.Text.Json.JsonSerializer.Deserialize<double[]>(size!)!;
                    double chromeW = win.ActualWidth - view.ActualWidth, chromeH = win.ActualHeight - view.ActualHeight;
                    double w = Math.Clamp(wh[0], 220, 800) + chromeW, h = Math.Clamp(wh[1], 120, 600) + chromeH;
                    win.Left += win.Width - w;
                    win.Width = w;
                    win.Height = h;
                }
                catch { }
            };
            core.Navigate($"chrome-extension://{id}/{page}");
        }
        catch (Exception ex)
        {
            App.Log(ex);
            win.Close();
        }
    }
}
