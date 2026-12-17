using D365Assistant.Core.Models.Alerts;
using D365Assistant.Core.Models.Config;
using D365Assistant.Core.Services.Teams;
using Microsoft.Toolkit.Uwp.Notifications;
using Serilog;

namespace D365Assistant.Core.Services;

/// <summary>Leva os alertas do monitoramento ao Windows e ao Teams, dentro do horário configurado.</summary>
public class NotifierService(AppSettings cfg, TeamsService teams)
{
    /// <summary>Por que o último envio ao Teams falhou (null = deu certo). A tela de Configurações mostra.</summary>
    public string? LastTeamsError { get; private set; }

    public async Task SendAllAsync(IEnumerable<Alert> alerts, CancellationToken ct = default)
    {
        var list = alerts.ToList();
        if (list.Count == 0) return;

        var n = cfg.Notifications;
        if (!n.Schedule.IsNowAllowed())
        {
            Log.Information("Notificações suprimidas fora do horário permitido ({Schedule}).",
                $"{n.Schedule.AllowedDays} {n.Schedule.StartTime}–{n.Schedule.EndTime}");
            return;
        }

        if (n.DesktopEnabled)
        {
            try
            {
                var top = list.MaxBy(a => a.PriorityScore)!;
                ShowToast(
                    list.Count == 1 ? $"{top.TypeLabel} — {top.TicketNumber}" : $"{list.Count} novos alertas D365",
                    list.Count == 1 ? top.Message : string.Join("\n", list.Take(3).Select(a => $"• {a.Message}")));
            }
            catch (Exception ex) { Log.Warning("Aviso do Windows falhou: {Error}", ex.Message); }
        }

        if (n.TeamsEnabled && !(n.TeamsTarget == NotifyConfig.ToWebhook && string.IsNullOrWhiteSpace(n.TeamsWebhookUrl)))
        {
            try
            {
                await teams.SendAsync(n, BuildMessage(list), interactive: false, ct);
                LastTeamsError = null;
                Log.Information("Teams notificado | {Count} alertas", list.Count);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // Um Teams fora do ar não pode derrubar o ciclo do monitoramento.
                LastTeamsError = ex is TeamsException ? ex.Message : $"Erro inesperado: {ex.Message}";
                Log.Warning("Teams falhou: {Error}", ex.Message);
            }
        }
    }

    /// <summary>Aviso nativo do Windows. Lança se o sistema recusar.</summary>
    public static void ShowToast(string title, string body) => new ToastContentBuilder().AddText(title).AddText(body).Show();

    public static TeamsMessage BuildMessage(IReadOnlyList<Alert> alerts)
    {
        var lines = alerts.Take(5).Select(a => (a.TypeLabel, a.Message)).ToList();
        if (alerts.Count > 5) lines.Add(("E mais", $"{alerts.Count - 5} alerta(s) no Grimório"));
        var score = alerts.Max(a => a.PriorityScore);
        return new TeamsMessage($"Suporte D365: {alerts.Count} alerta(s)", lines,
            score >= 90 ? "Attention" : score >= 70 ? "Warning" : "Accent");
    }
}
