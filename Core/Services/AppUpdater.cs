// =============================================================================
//  AppUpdater.cs — atualização automática pelas Releases do GitHub (Velopack).
//  Só age quando o app foi instalado pelo Setup.exe; rodando do Visual Studio
//  ou de um .exe solto, não faz nada.
// =============================================================================

using Serilog;
using Velopack;
using Velopack.Sources;

namespace D365Assistant.Core.Services;

public static class AppUpdater
{
    private const string Repo = "https://github.com/P4rzv4l/D365SupportAssistant";

    /// <summary>Procura versão nova, baixa e pergunta (via <paramref name="confirm"/>) se reinicia agora.
    /// Se a pessoa disser não, a atualização entra sozinha na próxima vez que o app fechar.</summary>
    public static async Task CheckAsync(Func<string, bool> confirm)
    {
        try
        {
            var mgr = new UpdateManager(new GithubSource(Repo, null, false));
            if (!mgr.IsInstalled) return;
            var update = await mgr.CheckForUpdatesAsync();
            if (update == null) return;
            await mgr.DownloadUpdatesAsync(update);
            var version = update.TargetFullRelease.Version.ToString();
            Log.Information("[Update] versão {V} baixada", version);
            if (confirm(version)) mgr.ApplyUpdatesAndRestart(update);
            else mgr.WaitExitThenApplyUpdates(update, silent: true, restart: false);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[Update] falha ao verificar atualização"); // sem internet, GitHub fora etc.: segue sem atualizar
        }
    }
}
