using System.Diagnostics;
using System.IO;

namespace LightWeb;

/// <summary>
/// Tempi di avvio, solo per le prove: con la variabile LIGHTWEB_TRACE impostata a un file, ogni tappa
/// dell'avvio vi scrive i millisecondi passati dalla nascita del processo. Senza la variabile non fa nulla.
/// </summary>
static class StartupTrace
{
    static readonly string? File_ = Environment.GetEnvironmentVariable("LIGHTWEB_TRACE");
    static readonly HashSet<string> Done = new();

    public static void Mark(string step)
    {
        if (string.IsNullOrEmpty(File_) || !Done.Add(step)) return;
        try
        {
            var ms = (DateTime.Now - Process.GetCurrentProcess().StartTime).TotalMilliseconds;
            File.AppendAllText(File_, $"{step}\t{ms:0}\n");
        }
        catch { }
    }
}
