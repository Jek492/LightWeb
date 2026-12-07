using Velopack;

namespace LightWeb;

public static class Program
{
    [STAThread]
    public static void Main()
    {
        // Deve essere la prima istruzione: gestisce installazione, aggiornamento e disinstallazione
        // (in quei casi esegue il suo lavoro e chiude il processo senza aprire il browser).
        VelopackApp.Build().Run();

        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
