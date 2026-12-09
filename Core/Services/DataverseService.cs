using D365Assistant.Core.Models.Auth;
using D365Assistant.Core.Models.Config;
using D365Assistant.Core.Models.Incident;
using D365Assistant.Core.Models.OData;
using Serilog;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace D365Assistant.Core.Services;

public interface IDataverseService
{
    Task<List<Incident>> GetMyIncidentsAsync(bool includeResolved = false, CancellationToken ct = default);
    Task<WhoAmIResult> WhoAmIAsync(CancellationToken ct = default);
    Task<string?> GetUserFullNameAsync(string userId, CancellationToken ct = default);
}

public class DataverseService : IDataverseService
{
    private readonly HttpClient _http;
    private readonly IAuthService _auth;
    private readonly AppSettings _cfg;

    private const int MaxRetries = 2;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    private static readonly string[] SelectFields =
    [
        "incidentid", "ticketnumber", "title", "description",
        "statecode", "statuscode", "prioritycode", "casetypecode",
        "caseorigincode", "createdon", "modifiedon",
        "_customerid_value", "_ownerid_value", "_slaid_value",
        "_slainvokedid_value", "isescalated", "firstresponsesent",
        "firstresponseslastatus", "resolvebyslastatus",
        "bzp_nome_cliente", "bzp_url",
        "bz_horas_esgotadas", "bz_sai", "bz_motivo_status",
        "bz_total_horas", "bz_horas_faturaveis",
        "bz_historico_ocorrencia", "bz_status_kpi_first",
        "bz_status_kpi_resolveby", "_entitlementid_value",
        "customersatisfactioncode","bz_data_primeiro_contato",
    ];

    private static readonly string[] ExpandFields =
    [
        "customerid_account($select=name)",
    ];

    public DataverseService(HttpClient http, IAuthService auth, AppSettings cfg)
    {
        _http = http;
        _auth = auth;
        _cfg = cfg;

        // Sem BaseAddress: a URL do CRM é opcional (modo toolbox) e só é exigida ao buscar chamados.
        _http.Timeout = TimeSpan.FromSeconds(60);
    }

    /// <summary>Tamanho de página pedido ao Dataverse; a paginação segue @odata.nextLink.</summary>
    internal const int PageSize = 250;

    // ── API pública ────────────────────────────────────────────────────────────

    public async Task<List<Incident>> GetMyIncidentsAsync(
        bool includeResolved = false, CancellationToken ct = default)
    {
        EnsureConfigured();
        if (!Guid.TryParse(_cfg.Dataverse.UserId, out var userId))
            throw new InvalidOperationException("UserId do Dataverse inválido. Preencha em Configurações.");

        var select = string.Join(",", SelectFields);
        var expand = string.Join(",", ExpandFields);
        var filter = $"_ownerid_value eq {userId}";
        if (!includeResolved) filter += " and statecode eq 0";

        // Sem $top: com $top o Dataverse não devolve @odata.nextLink e o excedente seria
        // tratado como "encerrado" pela reconciliação. O tamanho da página vai no Prefer.
        var query = $"incidents?$select={select}&$expand={expand}" +
                    $"&$filter={filter}&$orderby=createdon desc";

        Log.Information("Buscando chamados | userId={UserId}", _cfg.Dataverse.UserId);

        var raw = await FetchAllPagesAsync<RawIncident>(query, ct);
        var incidents = raw.Select(MapIncident).ToList();

        Log.Information("Chamados retornados: {Count}", incidents.Count);
        return incidents;
    }

    public async Task<WhoAmIResult> WhoAmIAsync(CancellationToken ct = default)
    {
        EnsureConfigured();
        using var response = await ExecuteWithRetryAsync("WhoAmI", ct);
        var result = await response.Content.ReadFromJsonAsync<WhoAmIResult>(JsonOpts, ct)
            ?? throw new InvalidOperationException("WhoAmI retornou null");
        Log.Information("WhoAmI | UserId={UserId}", result.UserId);
        return result;
    }

    // ── Paginação com retry automático ────────────────────────────────────────

    private async Task<List<T>> FetchAllPagesAsync<T>(string initialQuery, CancellationToken ct)
    {
        var all = new List<T>();
        var nextUrl = (string?)initialQuery;

        while (nextUrl is not null)
        {
            using var response = await ExecuteWithRetryAsync(nextUrl, ct);
            var content = await response.Content.ReadAsStringAsync(ct);
            var envelope = JsonSerializer.Deserialize<ODataResponse<T>>(content, JsonOpts);

            if (envelope?.Value is not null)
                all.AddRange(envelope.Value);

            nextUrl = envelope?.NextLink;
        }

        return all;
    }

    /// <summary>
    /// Faz GET com headers por requisição (sem mexer no HttpClient compartilhado).
    /// Em 401 renova o token; em 429/5xx aguarda e tenta de novo; outros erros falham na hora.
    /// </summary>
    private async Task<HttpResponseMessage> ExecuteWithRetryAsync(string url, CancellationToken ct)
    {
        for (int attempt = 1; attempt <= MaxRetries + 1; attempt++)
        {
            var headers = await _auth.GetHeadersAsync(ct);
            using var request = new HttpRequestMessage(HttpMethod.Get, ToAbsolute(url));
            foreach (var (k, v) in headers)
            {
                var value = k == "Prefer" ? $"{v},odata.maxpagesize={PageSize}" : v;
                request.Headers.TryAddWithoutValidation(k, value);
            }

            var response = await _http.SendAsync(request, ct);

            if (response.IsSuccessStatusCode) return response;

            // Token expirado — renova e tenta de novo
            if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
            {
                response.Dispose();
                if (attempt > MaxRetries)
                    throw new HttpRequestException("Unauthorized após renovação de token.");

                Log.Warning("401 recebido — renovando token (tentativa {Attempt})...", attempt);
                _auth.InvalidateCache();
                continue;
            }

            var transient = response.StatusCode == System.Net.HttpStatusCode.TooManyRequests
                            || (int)response.StatusCode >= 500;
            if (!transient || attempt > MaxRetries)
            {
                var body = await response.Content.ReadAsStringAsync(ct);
                var status = (int)response.StatusCode;
                response.Dispose();
                throw new HttpRequestException(
                    $"Dataverse {status}: {body[..Math.Min(300, body.Length)]}");
            }

            var delay = TimeSpan.FromSeconds(Math.Min(60, (response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(Math.Pow(2, attempt))).TotalSeconds));
            Log.Warning("Dataverse {Status} — aguardando {Delay}s antes de tentar novamente...",
                response.StatusCode, delay.TotalSeconds);
            response.Dispose();
            await Task.Delay(delay, ct);
        }

        // Nunca alcançado, mas necessário para o compilador
        throw new InvalidOperationException("Falha inesperada no retry.");
    }

    public async Task<string?> GetUserFullNameAsync(string userId, CancellationToken ct = default)
    {
        EnsureConfigured();
        if (!Guid.TryParse(userId, out var id)) return null;

        using var response = await ExecuteWithRetryAsync($"systemusers({id})?$select=firstname", ct);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);

        if (json.TryGetProperty("firstname", out var name))
            return name.GetString();

        return null;
    }

    private void EnsureConfigured()
    {
        if (!_cfg.Dataverse.IsConfigured)
            throw new InvalidOperationException(
                "CRM de chamados não configurado. Preencha a URL do Dataverse em Configurações.");
    }

    private string ToAbsolute(string url) =>
        url.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            ? url
            : $"{_cfg.Dataverse.ApiBase.TrimEnd('/')}/{url}";

    // ── Mapeamento JSON → Incident ─────────────────────────────────────────────

    private static Incident MapIncident(RawIncident r)
    {
        r.Extra.TryGetValue(
            "_ownerid_value@OData.Community.Display.V1.FormattedValue", out var ownerEl);
        r.Extra.TryGetValue(
            "_customerid_value@OData.Community.Display.V1.FormattedValue", out var customerFallbackEl);


        return new Incident
        {
            IncidentId = r.IncidentId ?? "",
            TicketNumber = r.TicketNumber ?? "",
            Title = r.Title ?? "",
            Description = r.Description,
            StateCode = r.StateCode,
            StatusCode = r.StatusCode,
            PriorityCode = r.PriorityCode,
            CaseTypeCode = r.CaseTypeCode,
            OriginCode = r.OriginCode,
            CreatedOn = ParseDate(r.CreatedOn),
            ModifiedOn = ParseDate(r.ModifiedOn),
            IsEscalated = r.IsEscalated,
            FirstResponseSent = r.FirstResponseSent,
            BzFirstResponseDate = !string.IsNullOrWhiteSpace(r.BzFirstResponseDate),
            BzpNomeCliente = r.BzpNomeCliente,
            BzpUrl = r.BzpUrl,
            BzHorasEsgotadas = r.BzHorasEsgotadas,
            BzSai = r.BzSai,
            BzMotivoStatus = r.BzMotivoStatus,
            BzTotalHoras = r.BzTotalHoras,
            BzHorasFaturaveis = r.BzHorasFaturaveis,
            BzHistoricoOcorrencia = r.BzHistoricoOcorrencia,
            BzStatusKpiFirst = r.BzStatusKpiFirst,
            BzStatusKpiResolveby = r.BzStatusKpiResolveby,
            CustomerSatisfactionCode = r.CustomerSatisfactionCode,
            CustomerName = r.CustomerAccount?.Name
                                    ?? GetString(customerFallbackEl),
            OwnerName = GetString(ownerEl),
        };
    }

    private static string? GetString(JsonElement el) =>
        el.ValueKind != JsonValueKind.Undefined ? el.GetString() : null;

    private static DateTime ParseDate(string? s) =>
        s is null ? DateTime.UtcNow
                  : DateTime.Parse(s, null, System.Globalization.DateTimeStyles.RoundtripKind);
}

// ── DTOs OData ─────────────────────────────────────────────────────────────────

internal class RawIncident
{
    [JsonPropertyName("incidentid")] public string? IncidentId { get; set; }
    [JsonPropertyName("ticketnumber")] public string? TicketNumber { get; set; }
    [JsonPropertyName("title")] public string? Title { get; set; }
    [JsonPropertyName("description")] public string? Description { get; set; }
    [JsonPropertyName("statecode")] public int StateCode { get; set; }
    [JsonPropertyName("statuscode")] public int StatusCode { get; set; }
    [JsonPropertyName("prioritycode")] public int? PriorityCode { get; set; }
    [JsonPropertyName("casetypecode")] public int? CaseTypeCode { get; set; }
    [JsonPropertyName("caseorigincode")] public int? OriginCode { get; set; }
    [JsonPropertyName("createdon")] public string? CreatedOn { get; set; }
    [JsonPropertyName("modifiedon")] public string? ModifiedOn { get; set; }
    [JsonPropertyName("isescalated")] public bool IsEscalated { get; set; }
    [JsonPropertyName("firstresponsesent")] public bool FirstResponseSent { get; set; }
    [JsonPropertyName("bzp_nome_cliente")] public string? BzpNomeCliente { get; set; }
    [JsonPropertyName("bzp_url")] public string? BzpUrl { get; set; }
    [JsonPropertyName("bz_horas_esgotadas")] public bool BzHorasEsgotadas { get; set; }
    [JsonPropertyName("bz_sai")] public int? BzSai { get; set; }
    [JsonPropertyName("bz_motivo_status")] public string? BzMotivoStatus { get; set; }
    [JsonPropertyName("bz_total_horas")] public double? BzTotalHoras { get; set; }
    [JsonPropertyName("bz_horas_faturaveis")] public double? BzHorasFaturaveis { get; set; }
    [JsonPropertyName("bz_historico_ocorrencia")] public string? BzHistoricoOcorrencia { get; set; }
    [JsonPropertyName("bz_status_kpi_first")] public int? BzStatusKpiFirst { get; set; }
    [JsonPropertyName("bz_status_kpi_resolveby")] public int? BzStatusKpiResolveby { get; set; }
    [JsonPropertyName("customersatisfactioncode")] public int? CustomerSatisfactionCode { get; set; }
    [JsonPropertyName("customerid_account")] public AccountRef? CustomerAccount { get; set; }
    [JsonPropertyName("bz_data_primeiro_contato")] public string? BzFirstResponseDate { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement> Extra { get; set; } = [];
}

internal class AccountRef
{
    [JsonPropertyName("name")] public string? Name { get; set; }
}