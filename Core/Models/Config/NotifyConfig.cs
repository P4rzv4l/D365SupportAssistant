namespace D365Assistant.Core.Models.Config;

public class NotifyConfig
{
    public const string ToWebhook = "Webhook"; // canal ou chat, pelo link de um fluxo do Teams
    public const string ToPerson = "Person";   // conversa com uma pessoa, com a conta conectada
    public const string ToMe = "Me";           // conversa da própria pessoa conectada

    public bool TeamsEnabled { get; set; } = true;
    public string TeamsTarget { get; set; } = ToWebhook;
    public string TeamsWebhookUrl { get; set; } = "";
    /// <summary>E-mail de quem recebe, quando TeamsTarget é Person.</summary>
    public string TeamsRecipient { get; set; } = "";
    /// <summary>App próprio da empresa para falar com o Teams. Vazio usa o app público da Microsoft.</summary>
    public string TeamsClientId { get; set; } = "";
    public string TeamsTenantId { get; set; } = "";

    public bool DesktopEnabled { get; set; } = true;
    public AlertSchedule Schedule { get; set; } = new AlertSchedule();
}

public class AlertSchedule
{
    // Dias permitidos: "Mon,Tue,Wed,Thu,Fri"
    public string AllowedDays { get; set; } = "Mon,Tue,Wed,Thu,Fri";
    // Horário início e fim no formato "HH:mm"
    public string StartTime { get; set; } = "08:00";
    public string EndTime { get; set; } = "18:00";

    public bool IsNowAllowed() => IsAllowed(DateTime.Now);

    /// <summary>
    /// Fim antes do início é turno que vira a noite (22:00 às 06:00): a madrugada
    /// pertence ao dia em que o turno começou.
    /// </summary>
    public bool IsAllowed(DateTime when)
    {
        if (!TimeOnly.TryParse(StartTime, out var start)) start = new TimeOnly(8, 0);
        if (!TimeOnly.TryParse(EndTime, out var end)) end = new TimeOnly(18, 0);

        var time = new TimeOnly(when.Hour, when.Minute); // 18:00 vale até 18:00:59
        var day = when;
        if (start <= end)
        {
            if (time < start || time > end) return false;
        }
        else if (time <= end) day = when.AddDays(-1);
        else if (time < start) return false;

        return AllowedDays.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Contains(day.DayOfWeek.ToString()[..3]);
    }
}
