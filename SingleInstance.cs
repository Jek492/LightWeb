using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LightWeb;

/// <summary>
/// Un solo LightWeb per cartella dati: se ne parte un secondo (un link aperto da un'altra app, l'icona cliccata
/// di nuovo), passa i suoi argomenti al primo e si chiude. Il primo apre i link in una nuova scheda
/// oppure, senza link, una nuova finestra (come Chrome).
/// </summary>
public static class SingleInstance
{
    static Mutex? _mutex;

    // Dipende dalla cartella dei dati: un profilo di prova (LIGHTWEB_DATA) è un'istanza a sé
    static string Name
    {
        get
        {
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(AppSettings.Dir.ToLowerInvariant()));
            return "LightWeb-" + Convert.ToHexString(hash, 0, 8);
        }
    }

    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int processId);

    /// <summary>True se questo è il primo LightWeb; altrimenti gli passa gli argomenti e restituisce false.</summary>
    public static bool TryBecomePrimary(string[] args)
    {
        _mutex = new Mutex(true, Name, out bool created);
        if (created) return true;
        try
        {
            AllowSetForegroundWindow(-1); // il primo LightWeb può portare la sua finestra in primo piano
            using var pipe = new NamedPipeClientStream(".", Name, PipeDirection.Out);
            pipe.Connect(4000);
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(args));
            pipe.Write(bytes, 0, bytes.Length);
            pipe.Flush();
            return false;
        }
        catch
        {
            return true; // il primo non risponde (bloccato o in chiusura): si parte comunque
        }
    }

    /// <summary>Riceve gli argomenti dei LightWeb avviati dopo (su un thread a parte).</summary>
    public static void Listen(Action<string[]> onArgs)
    {
        var t = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    using var server = new NamedPipeServerStream(Name, PipeDirection.In, 1, PipeTransmissionMode.Byte);
                    server.WaitForConnection();
                    using var ms = new MemoryStream();
                    server.CopyTo(ms);
                    var args = JsonSerializer.Deserialize<string[]>(Encoding.UTF8.GetString(ms.ToArray())) ?? Array.Empty<string>();
                    onArgs(args);
                }
                catch (Exception ex)
                {
                    App.Log(ex);
                    Thread.Sleep(500);
                }
            }
        }) { IsBackground = true, Name = "LightWeb single instance" };
        t.Start();
    }
}
