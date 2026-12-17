using D365Assistant.Core.Models.Config;
using D365Assistant.Core.Models.Incident;
using Serilog;
using D365Assistant.Core.Services.Ai;
using System.Text;
using System.Text.Json;

namespace D365Assistant.Core.Services;

public record IncidentAnalysis
{
    public string IncidentId { get; set; } = "";
    public string TicketNumber { get; set; } = "";
    public bool AiAvailable { get; set; } = true;
    public string? ProblemSummary { get; set; }
    public List<string> PossibleCauses { get; set; } = [];
    public string? UrgencyLevel { get; set; }
    public string? UrgencyReason { get; set; }
    public int? UrgencyScore { get; set; }
    public string? SuggestedResponse { get; set; }
    public List<string> NextSteps { get; set; } = [];
    public string? EstimatedEffort { get; set; }
    public string? Error { get; set; }
    public bool Cached { get; set; }

    public bool IsCritical =>
        UrgencyLevel is "Crítica" or "Alta" || UrgencyScore >= 75;

    public string ToMarkdown()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"## Análise — {TicketNumber}");

        if (!string.IsNullOrEmpty(UrgencyLevel))
            sb.AppendLine($"**Urgência:** {UrgencyLevel}" +
                (UrgencyScore.HasValue ? $" (score: {UrgencyScore}/100)" : ""));

        sb.AppendLine();

        AppendSection(sb, "### Resumo do problema", ProblemSummary);
        AppendList(sb, "### Possíveis causas", PossibleCauses);
        AppendSection(sb, "### Sugestão de resposta ao cliente", SuggestedResponse);
        AppendNumberedList(sb, "### Próximos passos", NextSteps);

        if (!string.IsNullOrEmpty(EstimatedEffort))
            sb.AppendLine($"**Esforço estimado:** {EstimatedEffort}");

        return sb.ToString();
    }

    private static void AppendSection(StringBuilder sb, string header, string? content)
    {
        if (string.IsNullOrEmpty(content)) return;
        sb.AppendLine(header);
        sb.AppendLine(content);
        sb.AppendLine();
    }

    private static void AppendList(StringBuilder sb, string header, IReadOnlyList<string> items)
    {
        if (items.Count == 0) return;
        sb.AppendLine(header);
        foreach (var item in items) sb.AppendLine($"- {item}");
        sb.AppendLine();
    }

    private static void AppendNumberedList(StringBuilder sb, string header, IReadOnlyList<string> items)
    {
        if (items.Count == 0) return;
        sb.AppendLine(header);
        for (int i = 0; i < items.Count; i++) sb.AppendLine($"{i + 1}. {items[i]}");
        sb.AppendLine();
    }
}

/// <summary>As duas tarefas de IA do app: analisar chamado e explicar trecho técnico, no provedor escolhido em Configurações.</summary>
public class AiService
{
    private readonly AiConfig _cfg;
    private readonly AiClient _client;

    // Cache em memória: incidentId + modifiedOn + provedor + modelo → análise
    private readonly Dictionary<string, IncidentAnalysis> _cache = [];
    private readonly SemaphoreSlim _lock = new(1, 1);

    private const string SystemPrompt = """
        Você é um especialista em suporte técnico N2/N3 especializado em Microsoft Dynamics 365.
        Analise o chamado e responda APENAS com JSON válido, sem blocos markdown, sem texto adicional.

        O JSON deve ter exatamente estas chaves:
        {
          "problem_summary":    "string — resumo técnico em 2-3 frases",
          "possible_causes":    ["causa 1", "causa 2"],
          "urgency_level":      "Crítica | Alta | Média | Baixa",
          "urgency_reason":     "justificativa em 1-2 frases",
          "urgency_score":      0 a 100,
          "suggested_response": "resposta profissional em português do Brasil",
          "next_steps":         ["ação 1", "ação 2"],
          "estimated_effort":   "< 1h | 1-4h | > 4h"
        }
        """;

    public AiService(AiConfig cfg, AiClient client)
    {
        _cfg = cfg;
        _client = client;
    }

    /// <summary>Nome do provedor e modelo em uso, para as telas.</summary>
    public string Label
    {
        get
        {
            var p = AiProviders.Get(_cfg.Provider);
            return $"{p.Name} · {(string.IsNullOrWhiteSpace(_cfg.Current.Model) ? p.DefaultModel : _cfg.Current.Model)}";
        }
    }

    public bool IsConnected => _cfg.IsConnected;

    // ── API pública ────────────────────────────────────────────────────────────

    public async Task<IncidentAnalysis> AnalyzeAsync(
        Incident incident,
        string? notes = null,
        bool forceRefresh = false,
        CancellationToken ct = default)
    {
        if (!_cfg.IsConnected)
            return Unavailable(incident, "Nenhuma IA conectada. Escolha uma em Configurações > Inteligência artificial.");

        var cacheKey = MakeCacheKey(incident) + Label;

        if (!forceRefresh)
        {
            var cached = await TryGetCacheAsync(cacheKey, ct);
            if (cached is not null) return cached;
        }

        try
        {
            var raw = await _client.AskAsync(_cfg.Provider, _cfg.Current, SystemPrompt, BuildPrompt(incident, notes), ct);
            var analysis = ParseResponse(incident, raw);
            if (analysis.Error is null) await SetCacheAsync(cacheKey, analysis, ct); // erro não vai para o cache: a próxima tentativa pode dar certo
            return analysis;
        }
        catch (AiException ex)
        {
            Log.Warning("IA falhou para {Ticket}: {Error}", incident.TicketNumber, ex.Message);
            return Error(incident, ex.Message);
        }
    }

    /// <summary>Explica em pt-BR um trecho técnico (FetchXML, erro de plugin, fluxo...). Texto livre, sem cache.</summary>
    public Task<string> ExplainAsync(string kind, string input, CancellationToken ct = default)
    {
        if (!_cfg.IsConnected)
            throw new AiException("Nenhuma IA conectada. Escolha uma em Configurações > Inteligência artificial.");
        if (string.IsNullOrWhiteSpace(input))
            throw new AiException("Cole o conteúdo que você quer que a IA explique.");

        const string system = """
            Você é um especialista em Microsoft Dynamics 365, Dataverse e Power Platform.
            Explique em português do Brasil, de forma objetiva, o conteúdo enviado.
            Diga o que ele faz, aponte problemas ou causas prováveis e sugira correções concretas.
            Use texto simples com listas curtas, sem tabelas.
            """;
        return _client.AskAsync(_cfg.Provider, _cfg.Current, system, $"Tipo: {kind}\n\n{input[..Math.Min(input.Length, 30000)]}", ct);
    }

    // ── Cache ──────────────────────────────────────────────────────────────────

    private async Task<IncidentAnalysis?> TryGetCacheAsync(string key, CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            return _cache.TryGetValue(key, out var hit) ? hit with { Cached = true } : null;
        }
        finally { _lock.Release(); }
    }

    private async Task SetCacheAsync(string key, IncidentAnalysis value, CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try { _cache[key] = value; }
        finally { _lock.Release(); }
    }

    private static IncidentAnalysis ParseResponse(Incident inc, string raw)
    {
        // Alguns modelos cercam o JSON com ``` ou com uma frase: fica só o objeto.
        var (from, to) = (raw.IndexOf('{'), raw.LastIndexOf('}'));
        if (from < 0 || to < from) return Error(inc, "A IA não respondeu no formato esperado. Tente de novo ou escolha outro modelo.");
        var clean = raw[from..(to + 1)];

        try
        {
            using var doc = JsonDocument.Parse(clean);
            var root = doc.RootElement;

            return new IncidentAnalysis
            {
                IncidentId = inc.IncidentId,
                TicketNumber = inc.TicketNumber,
                ProblemSummary = Str(root, "problem_summary"),
                PossibleCauses = StrList(root, "possible_causes"),
                UrgencyLevel = Str(root, "urgency_level"),
                UrgencyReason = Str(root, "urgency_reason"),
                UrgencyScore = Int(root, "urgency_score"),
                SuggestedResponse = Str(root, "suggested_response"),
                NextSteps = StrList(root, "next_steps"),
                EstimatedEffort = Str(root, "estimated_effort"),
            };
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return Error(inc, "A IA não respondeu no formato esperado. Tente de novo ou escolha outro modelo.");
        }
    }

    // ── Prompt ─────────────────────────────────────────────────────────────────

    private static string BuildPrompt(Incident inc, string? notes)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"**Ticket:** {inc.TicketNumber}");
        sb.AppendLine($"**Título:** {inc.Title}");
        sb.AppendLine($"**Prioridade:** {inc.DisplayPriority}");
        sb.AppendLine($"**Status:** {inc.DisplayStatus}");
        sb.AppendLine($"**Cliente:** {inc.CustomerDisplayName}");
        sb.AppendLine($"**Criado há:** {inc.HoursSinceCreated:F1}h");
        sb.AppendLine($"**Sem atualização há:** {inc.HoursSinceModified:F1}h");
        sb.AppendLine();
        sb.AppendLine("## Descrição");
        sb.AppendLine(inc.Description ?? "_Sem descrição._");

        if (!string.IsNullOrEmpty(notes))
        {
            sb.AppendLine();
            sb.AppendLine("## Histórico / Notas");
            sb.AppendLine(notes[..Math.Min(notes.Length, 2000)]);
        }

        return sb.ToString();
    }

    // ── Helpers ────────────────────────────────────────────────────────────────

    private static IncidentAnalysis Unavailable(Incident inc, string reason) => new()
    {
        IncidentId = inc.IncidentId,
        TicketNumber = inc.TicketNumber,
        AiAvailable = false,
        ProblemSummary = reason,
    };

    private static IncidentAnalysis Error(Incident inc, string message) => new()
    {
        IncidentId = inc.IncidentId,
        TicketNumber = inc.TicketNumber,
        Error = message,
    };

    private static string MakeCacheKey(Incident inc)
    {
        var raw = $"{inc.IncidentId}:{inc.ModifiedOn:o}";
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(raw));
    }

    // ── Parsing helpers ────────────────────────────────────────────────────────

    private static string? Str(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind != JsonValueKind.Null ? v.ToString() : null;

    private static List<string> StrList(JsonElement e, string key)
    {
        if (!e.TryGetProperty(key, out var v)) return [];
        return v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Select(x => x.ToString()).ToList()
            : [v.ToString()];
    }

    private static int? Int(JsonElement e, string key)
    {
        if (!e.TryGetProperty(key, out var v)) return null;
        return int.TryParse(v.ToString(), out var i) ? i : null;
    }
}