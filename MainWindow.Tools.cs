using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace LightWeb;

/// <summary>Recupero dopo un crash del motore e strumenti (sviluppatori, sorgente, gestione attività).</summary>
public partial class MainWindow
{
    // ================================================================== Pagine che si interrompono

    static DateTime _lastBrowserRestart;

    /// <summary>
    /// Il motore di una pagina (o tutto il motore) si è fermato: invece di una pagina bianca la scheda
    /// riparte da sola. Se la stessa pagina si interrompe di nuovo entro un minuto non si insiste:
    /// la scheda resta a riposo e un clic sull'avviso la ricarica.
    /// </summary>
    void OnProcessFailed(BrowserTab tab, WebView2 view, CoreWebView2ProcessFailedEventArgs e)
    {
        if (tab.View != view || !_tabs.Contains(tab)) return; // già sistemata (l'evento arriva a ogni scheda)
        switch (e.ProcessFailedKind)
        {
            case CoreWebView2ProcessFailedKind.BrowserProcessExited:
                // Tutto il motore è caduto: si riparte con un motore nuovo in tutte le finestre
                if ((DateTime.UtcNow - _lastBrowserRestart).TotalSeconds > 5)
                {
                    _lastBrowserRestart = DateTime.UtcNow;
                    App.ResetEnvironment();
                    foreach (var w in Application.Current.Windows.OfType<MainWindow>().ToList()) w.RecoverAllTabs();
                }
                break;

            case CoreWebView2ProcessFailedKind.RenderProcessExited:
                RecoverTab(tab);
                break;

            case CoreWebView2ProcessFailedKind.RenderProcessUnresponsive:
                if (tab == _active)
                    ShowToast("La pagina non risponde · clic per ricaricarla", "", () => { if (_tabs.Contains(tab)) RecoverTab(tab, force: true); });
                break;
            // riquadri, GPU e processi di servizio: il motore li fa ripartire da solo
        }
    }

    void RecoverTab(BrowserTab tab, bool force = false)
    {
        var now = DateTime.UtcNow;
        bool again = !force && (now - tab.LastCrash).TotalSeconds < 60;
        tab.LastCrash = now;
        Sleep(tab, force: true); // motore nuovo per la scheda, stesso indirizzo
        if (tab != _active) return; // le schede in background ripartono quando si aprono
        if (again)
        {
            ShowToast("La pagina si è interrotta di nuovo · clic per riprovare", "", () => { if (_tabs.Contains(tab)) Activate(tab); });
            return;
        }
        Activate(tab);
        ShowToast("La pagina si era interrotta ed è stata ricaricata", "");
    }

    void RecoverAllTabs()
    {
        _env = null;
        foreach (var t in _tabs.ToList())
            if (t.View.CoreWebView2 != null || !t.IsAsleep) Sleep(t, force: true);
        if (_active != null) Activate(_active);
        ShowToast("Il motore di LightWeb si era fermato: le pagine sono state riaperte", "");
    }

    // ================================================================== Strumenti

    void OpenDevTools()
    {
        try { _active?.View.CoreWebView2?.OpenDevToolsWindow(); } catch (Exception ex) { App.Log(ex); }
    }

    void ViewSource()
    {
        if (_active == null) return;
        var url = CurrentUrl(_active);
        if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return;
        _ = NewTab("view-source:" + url, true, _tabs.IndexOf(_active) + 1, incognito: _active.IsPrivate);
    }

    void OpenTaskManager()
    {
        try { (_active?.View.CoreWebView2 ?? AnyCore)?.OpenTaskManagerWindow(); } catch (Exception ex) { App.Log(ex); }
    }

    /// <summary>Sottomenu "Altri strumenti" del menu ☰.</summary>
    MenuItem ToolsMenu(bool page)
    {
        var tools = new MenuItem { Header = "Altri strumenti", Icon = Glyph("") };
        var dev = MenuEntry("Strumenti per sviluppatori", "", "F12", OpenDevTools);
        var src = MenuEntry("Visualizza sorgente", "", "Ctrl+U", ViewSource);
        dev.IsEnabled = src.IsEnabled = page;
        tools.Items.Add(dev);
        tools.Items.Add(src);
        tools.Items.Add(MenuEntry("Gestione attività", "", "Maiusc+Esc", OpenTaskManager));
        return tools;
    }
}
