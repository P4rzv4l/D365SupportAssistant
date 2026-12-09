// =============================================================================
//  Program.cs — ponto de entrada. O Velopack roda primeiro: na instalação,
//  atualização e desinstalação ele trata o evento e encerra o processo sozinho.
// =============================================================================

using Velopack;

namespace D365Assistant;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        VelopackApp.Build().Run();
        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
