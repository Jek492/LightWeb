using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LightWeb.Data;
using Microsoft.Web.WebView2.Core;

namespace LightWeb;

/// <summary>Impostazioni → Estensioni: aggiunta dal Web Store o da cartella, attiva/disattiva, opzioni, rimozione.</summary>
public partial class SettingsWindow
{
    async void RefreshExtensions()
    {
        ExtPanel.Children.Clear();
        var profile = App.GetProfile();
        IReadOnlyList<CoreWebView2BrowserExtension> list = Array.Empty<CoreWebView2BrowserExtension>();
        if (profile != null) try { list = Extensions.Mine(await profile.GetBrowserExtensionsAsync()); } catch (Exception ex) { App.Log(ex); }
        ExtPanel.Children.Clear();
        ExtEmpty.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var ext in list.OrderBy(x => x.Name)) ExtPanel.Children.Add(ExtensionRow(ext));
    }

    FrameworkElement ExtensionRow(CoreWebView2BrowserExtension ext)
    {
        var info = Extensions.Info(ext.Id);
        var man = info != null ? Extensions.ReadManifest(info.Folder) : null;
        var row = new Border { Style = (Style)FindResource("ListRow") };
        var dock = new DockPanel();

        var toggle = new CheckBox { IsChecked = ext.IsEnabled, VerticalAlignment = VerticalAlignment.Center, ToolTip = ext.IsEnabled ? "Attiva" : "Spenta", Margin = new Thickness(8, 0, 0, 0) };
        toggle.Click += async (_, _) =>
        {
            try { await ext.EnableAsync(toggle.IsChecked == true); }
            catch (Exception ex) { App.Log(ex); }
            RefreshExtensions();
            App.RefreshExtensionButtons();
        };
        DockPanel.SetDock(toggle, Dock.Right);
        dock.Children.Add(toggle);

        var remove = SmallButton("", "Rimuovi");
        remove.Click += async (_, _) =>
        {
            if (MessageBox.Show(this, $"Rimuovere «{man?.Name ?? ext.Name}»?", "Estensioni", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
            try { await Extensions.RemoveAsync(ext); }
            catch (Exception ex) { App.Log(ex); }
            RefreshExtensions();
            App.RefreshExtensionButtons();
        };
        DockPanel.SetDock(remove, Dock.Right);
        dock.Children.Add(remove);

        if (man?.OptionsPage != null)
        {
            var opt = SmallButton("", "Opzioni dell'estensione");
            opt.Click += (_, _) => App.OpenUrl($"chrome-extension://{ext.Id}/{man.OptionsPage}");
            DockPanel.SetDock(opt, Dock.Right);
            dock.Children.Add(opt);
        }
        if (info?.StoreId is { Length: > 0 } sid)
        {
            var page = SmallButton("", "Pagina nel Chrome Web Store");
            page.Click += (_, _) => App.OpenUrl("https://chromewebstore.google.com/detail/" + sid);
            DockPanel.SetDock(page, Dock.Right);
            dock.Children.Add(page);
        }

        var icon = MainWindowIcon(man);
        DockPanel.SetDock(icon, Dock.Left);
        dock.Children.Add(icon);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0) };
        text.Children.Add(new TextBlock
        {
            Text = man?.Name is { Length: > 0 } n ? n : ext.Name, FontSize = 13, Foreground = (Brush)FindResource("TextMain"), TextTrimming = TextTrimming.CharacterEllipsis,
            Opacity = ext.IsEnabled ? 1 : 0.55,
        });
        text.Children.Add(new TextBlock
        {
            Text = (man != null ? "Versione " + man.Version : "") + (info?.StoreId is { Length: > 0 } ? "  ·  Chrome Web Store" : info != null ? "  ·  da cartella" : ""),
            FontSize = 11, Foreground = (Brush)FindResource("TextDim"),
        });
        dock.Children.Add(text);
        row.Child = dock;
        return row;
    }

    static FrameworkElement MainWindowIcon(Extensions.Manifest? man)
    {
        try
        {
            if (man?.Icon is { } path && System.IO.File.Exists(path))
            {
                var bmp = new System.Windows.Media.Imaging.BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(path);
                bmp.DecodePixelWidth = 48;
                bmp.EndInit();
                return new Image { Source = bmp, Width = 24, Height = 24, VerticalAlignment = VerticalAlignment.Center };
            }
        }
        catch { }
        return new TextBlock { Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 20, Width = 24, VerticalAlignment = VerticalAlignment.Center };
    }

    void ExtStoreBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) ExtAdd_Click(sender, e);
    }

    async void ExtAdd_Click(object sender, RoutedEventArgs e)
    {
        var id = Extensions.StoreIdOf(ExtStoreBox.Text);
        void Status(string s) { ExtStatus.Text = s; ExtStatus.Visibility = Visibility.Visible; }
        if (id == null) { Status("Non riconosco l'indirizzo: copia quello della pagina dell'estensione nel Chrome Web Store (contiene un id di 32 lettere)."); return; }
        var profile = App.GetProfile();
        if (profile == null) { Status("Apri prima una finestra di LightWeb."); return; }
        ExtAddBtn.IsEnabled = false;
        Status("Download e installazione…");
        try
        {
            var folder = await Task.Run(() => Extensions.DownloadFromStoreAsync(id));
            var ext = await Extensions.InstallAsync(profile, folder, id);
            Status($"«{Extensions.ReadManifest(folder)?.Name ?? ext.Name}» aggiunta.");
            ExtStoreBox.Text = "";
        }
        catch (Exception ex)
        {
            App.Log(ex);
            Status("Installazione non riuscita: " + ex.Message);
        }
        ExtAddBtn.IsEnabled = true;
        RefreshExtensions();
        App.RefreshExtensionButtons();
    }

    async void ExtFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Cartella dell'estensione (con manifest.json)" };
        if (dlg.ShowDialog(this) != true) return;
        var profile = App.GetProfile();
        if (profile == null) return;
        try
        {
            var folder = Extensions.CopyUnpacked(dlg.FolderName);
            await Extensions.InstallAsync(profile, folder, "");
            ExtStatus.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            ExtStatus.Text = "Caricamento non riuscito: " + ex.Message;
            ExtStatus.Visibility = Visibility.Visible;
        }
        RefreshExtensions();
        App.RefreshExtensionButtons();
    }

    void ExtStore_Click(object sender, RoutedEventArgs e) => App.OpenUrl("https://chromewebstore.google.com/");
}
