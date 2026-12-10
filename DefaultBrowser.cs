using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace LightWeb;

/// <summary>
/// Registra LightWeb in Windows come browser (per l'utente, senza permessi di amministratore), così compare
/// in Impostazioni → App predefinite e può aprire i link e i file .html delle altre app.
/// Windows non permette a un programma di diventare predefinito da solo: l'ultimo clic lo fa l'utente.
/// </summary>
public static class DefaultBrowser
{
    const string AppKey = @"Software\Clients\StartMenuInternet\LightWeb";
    const string UrlProgId = "LightWebURL";
    const string HtmlProgId = "LightWebHTML";
    static readonly string[] Protocols = { "http", "https" };
    static readonly string[] Extensions = { ".htm", ".html", ".shtml", ".xht", ".xhtml", ".svg", ".webp", ".pdf" };

    static string Exe => Environment.ProcessPath ?? "";

    /// <summary>LightWeb installato (con l'installer): la cartella "current" di Velopack non cambia con gli aggiornamenti.</summary>
    public static bool IsInstalledCopy => Exe.Contains(@"\LightWeb.App\current\", StringComparison.OrdinalIgnoreCase);

    public static bool IsRegistered
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(AppKey + @"\shell\open\command");
            return k?.GetValue("") is string cmd && cmd.Contains(Exe, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>LightWeb è il browser predefinito per i link https.</summary>
    public static bool IsDefault
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice");
            return k?.GetValue("ProgId") as string == UrlProgId;
        }
    }

    public static void Register()
    {
        try
        {
            string exe = Exe, icon = $"\"{exe}\",0", open = $"\"{exe}\" \"%1\"";
            using (var app = Registry.CurrentUser.CreateSubKey(AppKey))
            {
                app.SetValue("", "LightWeb");
                using (var k = app.CreateSubKey("DefaultIcon")) k.SetValue("", icon);
                using (var k = app.CreateSubKey(@"shell\open\command")) k.SetValue("", $"\"{exe}\"");
                using var caps = app.CreateSubKey("Capabilities");
                caps.SetValue("ApplicationName", "LightWeb");
                caps.SetValue("ApplicationIcon", icon);
                caps.SetValue("ApplicationDescription", "Browser leggero, veloce e senza pubblicità");
                using (var k = caps.CreateSubKey("StartMenu")) k.SetValue("StartMenuInternet", "LightWeb");
                using (var k = caps.CreateSubKey("URLAssociations")) foreach (var p in Protocols) k.SetValue(p, UrlProgId);
                using (var k = caps.CreateSubKey("FileAssociations")) foreach (var e in Extensions) k.SetValue(e, HtmlProgId);
            }
            using (var k = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications"))
                k.SetValue("LightWeb", AppKey + @"\Capabilities");

            WriteProgId(UrlProgId, "Link di LightWeb", icon, open, isProtocol: true);
            WriteProgId(HtmlProgId, "Documento di LightWeb", icon, open, isProtocol: false);
            // "Apri con" dei file .html: LightWeb tra le scelte
            foreach (var e in Extensions)
                using (var k = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{e}\OpenWithProgids")) k.SetValue(HtmlProgId, Array.Empty<byte>(), RegistryValueKind.None);
            NotifyShell();
        }
        catch (Exception ex) { App.Log(ex); }
    }

    static void WriteProgId(string id, string name, string icon, string open, bool isProtocol)
    {
        using var k = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{id}");
        k.SetValue("", name);
        if (isProtocol) k.SetValue("URL Protocol", "");
        using (var i = k.CreateSubKey("DefaultIcon")) i.SetValue("", icon);
        using (var c = k.CreateSubKey(@"shell\open\command")) c.SetValue("", open);
    }

    /// <summary>Alla disinstallazione: LightWeb sparisce dalle scelte di Windows.</summary>
    public static void Unregister()
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(AppKey, false);
            Registry.CurrentUser.DeleteSubKeyTree($@"Software\Classes\{UrlProgId}", false);
            Registry.CurrentUser.DeleteSubKeyTree($@"Software\Classes\{HtmlProgId}", false);
            using (var k = Registry.CurrentUser.OpenSubKey(@"Software\RegisteredApplications", true)) k?.DeleteValue("LightWeb", false);
            foreach (var e in Extensions)
                using (var k = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{e}\OpenWithProgids", true)) k?.DeleteValue(HtmlProgId, false);
            NotifyShell();
        }
        catch { }
    }

    /// <summary>Registra LightWeb e apre la pagina di Windows dove sceglierlo come predefinito.</summary>
    public static void MakeDefault()
    {
        Register();
        try
        {
            // Windows 11: apre direttamente la pagina di LightWeb in App predefinite
            Process.Start(new ProcessStartInfo("ms-settings:defaultapps?registeredAppUser=LightWeb") { UseShellExecute = true });
        }
        catch
        {
            try { Process.Start(new ProcessStartInfo("ms-settings:defaultapps") { UseShellExecute = true }); } catch { }
        }
    }

    [DllImport("shell32.dll")] static extern void SHChangeNotify(int eventId, int flags, IntPtr item1, IntPtr item2);
    static void NotifyShell() => SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); // SHCNE_ASSOCCHANGED
}
