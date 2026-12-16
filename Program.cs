using Velopack;

namespace LightWeb;

public static class Program
{
    [STAThread]
    public static void Main()
    {
        StartupTrace.Mark("main");
        // Deve essere la prima istruzione: gestisce installazione, aggiornamento e disinstallazione
        // (in quei casi esegue il suo lavoro e chiude il processo senza aprire il browser).
        VelopackApp.Build()
            .OnBeforeUninstallFastCallback(_ => DefaultBrowser.Unregister())
            .Run();

        // Un LightWeb è già aperto: gli si passano i link (o la richiesta di una nuova finestra) e si esce.
        var args = Environment.GetCommandLineArgs().Skip(1).ToArray();
        if (!SingleInstance.TryBecomePrimary(args)) return;

        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
