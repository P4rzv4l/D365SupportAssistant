// =============================================================================
//  PowerPlatformAdminService.cs — APIs de admin do Power Platform (BAP),
//  Power Apps (conexões) e Power Automate (reenvio de execução), com o token
//  de outro recurso no mesmo tenant do ambiente (GetResourceHeadersAsync).
//  São as mesmas APIs do módulo PowerShell de admin; não são documentadas
//  como contrato estável, então qualquer erro vira aviso, nunca quebra a tela.
// =============================================================================

using System.Net;
using System.Net.Http;
using System.Text.Json;
using static D365Assistant.Core.Services.Tools.DataverseReader;

namespace D365Assistant.Core.Services.Tools;

public sealed class PowerPlatformAdminService(HttpClient http, IExternalAuthService auth)
{
    // Os recursos têm "/" no fim do App ID URI: por isso o "//.default".
    public const string PowerAppsScope = "https://service.powerapps.com//.default";
    public const string FlowScope = "https://service.flow.microsoft.com//.default";

    private const string Bap = "https://api.bap.microsoft.com/providers/Microsoft.BusinessAppPlatform";
    private const string PowerApps = "https://api.powerapps.com/providers/Microsoft.PowerApps";
    private const string Flow = "https://api.flow.microsoft.com/providers/Microsoft.ProcessSimple";

    private readonly Dictionary<string, string> _envIds = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Id do ambiente no Power Platform (o GUID das URLs do Admin Center).</summary>
    public async Task<string> EnvironmentIdAsync(string environmentUrl, CancellationToken ct = default)
    {
        var (env, _) = ParseEnvironment(environmentUrl);
        if (_envIds.TryGetValue(env, out var known)) return known;
        var id = await new DiagnosticsService(http, auth).EnvironmentIdAsync(env, ct);
        if (id.Length == 0) throw new InvalidOperationException("O Dataverse não informou o id do ambiente no Power Platform.");
        return _envIds[env] = id;
    }

    /// <summary>Capacidade consumida (Banco de dados, Arquivo, Log). Precisa de admin do Power Platform.</summary>
    public async Task<List<InventoryRow>> CapacityAsync(string environmentUrl, CancellationToken ct = default)
    {
        var id = await EnvironmentIdAsync(environmentUrl, ct);
        using var doc = await SendAsync(environmentUrl, PowerAppsScope, HttpMethod.Get,
            $"{Bap}/scopes/admin/environments/{id}?api-version=2021-04-01&$expand=properties.capacity", ct);
        var rows = new List<InventoryRow>();
        if (doc?.RootElement.TryGetProperty("properties", out var p) == true
            && p.TryGetProperty("capacity", out var cap) && cap.ValueKind == JsonValueKind.Array)
            foreach (var c in cap.EnumerateArray())
            {
                var mb = c.TryGetProperty("actualConsumption", out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
                var unit = Str(c, "capacityUnit");
                var gb = unit.Equals("GB", StringComparison.OrdinalIgnoreCase) ? mb : mb / 1024;
                var when = DateTime.TryParse(Str(c, "updatedOn"), out var d) ? $"  ·  medido em {d:dd/MM/yyyy}" : "";
                rows.Add(new InventoryRow("Capacidade", CapacityName(Str(c, "capacityType")), $"{gb:N2} GB{when}"));
            }
        if (rows.Count == 0) rows.Add(new InventoryRow("Capacidade", "Sem dados", "A API de admin não devolveu a capacidade deste ambiente."));
        return rows;
    }

    /// <summary>Conexões do ambiente com status. Tenta a visão de admin; sem permissão, só as suas.</summary>
    public async Task<List<InventoryRow>> ConnectionsAsync(string environmentUrl, CancellationToken ct = default)
    {
        var id = await EnvironmentIdAsync(environmentUrl, ct);
        List<JsonElement> items;
        try
        {
            items = await GetAllAsync(environmentUrl, PowerAppsScope, $"{PowerApps}/scopes/admin/environments/{id}/connections?api-version=2016-11-01", ct);
        }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
        {
            var filter = Uri.EscapeDataString($"environment eq '{id}'");
            items = await GetAllAsync(environmentUrl, PowerAppsScope, $"{PowerApps}/connections?api-version=2016-11-01&$filter={filter}", ct);
        }

        return items.Select(c =>
        {
            var p = c.TryGetProperty("properties", out var pp) ? pp : default;
            var (status, error) = ConnectionStatus(p);
            var owner = p.ValueKind == JsonValueKind.Object && p.TryGetProperty("createdBy", out var cb) && cb.ValueKind == JsonValueKind.Object
                ? Str(cb, "displayName") : "";
            var api = p.ValueKind == JsonValueKind.Object ? Str(p, "apiId").Split('/')[^1] : "";
            var detail = string.Join("  ·  ", new[] { api, owner.Length > 0 ? $"Criada por {owner}" : "", error }.Where(s => s.Length > 0));
            var name = p.ValueKind == JsonValueKind.Object && Str(p, "displayName") is { Length: > 0 } dn ? dn : Str(c, "name");
            return new InventoryRow("Conexão (status)", name, detail, status.Equals("Connected", StringComparison.OrdinalIgnoreCase) ? "" : "Conexão com erro");
        }).ToList();
    }

    /// <summary>"Connected" quando todos os status estão ok; senão o primeiro erro.</summary>
    public static (string Status, string Error) ConnectionStatus(JsonElement properties)
    {
        if (properties.ValueKind != JsonValueKind.Object
            || !properties.TryGetProperty("statuses", out var st) || st.ValueKind != JsonValueKind.Array)
            return ("Connected", "");
        foreach (var s in st.EnumerateArray())
        {
            var status = Str(s, "status");
            if (status.Equals("Connected", StringComparison.OrdinalIgnoreCase)) continue;
            var msg = s.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object ? Str(e, "message") : "";
            return (status.Length > 0 ? status : "Error", msg.Length > 0 ? msg : status);
        }
        return ("Connected", "");
    }

    /// <summary>Reenvia uma execução de cloud flow (o mesmo "Reenviar" do Power Automate).</summary>
    public async Task ResubmitAsync(string environmentUrl, string flowId, string runName, CancellationToken ct = default)
    {
        if (!Guid.TryParse(flowId, out _) || !System.Text.RegularExpressions.Regex.IsMatch(runName, "^[A-Za-z0-9_-]+$"))
            throw new ArgumentException("Execução sem id de fluxo ou de execução válido.");
        var id = await EnvironmentIdAsync(environmentUrl, ct);

        // Dono/coproprietário usa a rota normal; admin sem acesso ao fluxo, a de admin.
        foreach (var scope in new[] { "", "/scopes/admin" })
        {
            var flow = $"{Flow}{scope}/environments/{id}/flows/{flowId}";
            try
            {
                using var run = await SendAsync(environmentUrl, FlowScope, HttpMethod.Get, $"{flow}/runs/{runName}?api-version=2016-11-01", ct);
                var trigger = run?.RootElement.TryGetProperty("properties", out var p) == true
                              && p.TryGetProperty("trigger", out var t) && t.ValueKind == JsonValueKind.Object
                    ? Str(t, "name") : "";
                if (trigger.Length == 0) throw new InvalidOperationException("O Power Automate não informou o gatilho da execução.");
                using var _ = await SendAsync(environmentUrl, FlowScope, HttpMethod.Post,
                    $"{flow}/triggers/{Uri.EscapeDataString(trigger)}/histories/{runName}/resubmit?api-version=2016-11-01", ct);
                return;
            }
            catch (HttpRequestException ex) when (scope.Length == 0 && ex.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
            {
                // tenta a rota de admin
            }
        }
    }

    private static string CapacityName(string type) => type switch
    {
        "Database" => "Banco de dados",
        "File" => "Arquivo",
        "Log" => "Log",
        _ => type,
    };

    // ── HTTP ──────────────────────────────────────────────────────────────────

    private async Task<List<JsonElement>> GetAllAsync(string environmentUrl, string scope, string url, CancellationToken ct)
    {
        var all = new List<JsonElement>();
        string? next = url;
        while (next is not null)
        {
            using var doc = await SendAsync(environmentUrl, scope, HttpMethod.Get, next, ct);
            if (doc is null) break;
            if (doc.RootElement.TryGetProperty("value", out var value))
                foreach (var item in value.EnumerateArray()) all.Add(item.Clone());
            next = doc.RootElement.TryGetProperty("nextLink", out var nl) ? nl.GetString() : null;
        }
        return all;
    }

    // shortcut: uma tentativa só (sem retry em 429/5xx); se o throttling aparecer, copiar o laço do DataverseReader.
    private async Task<JsonDocument?> SendAsync(string environmentUrl, string scope, HttpMethod method, string url, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, url);
        foreach (var (k, v) in await auth.GetResourceHeadersAsync(environmentUrl, scope, ct))
            req.Headers.TryAddWithoutValidation(k, v);
        if (method == HttpMethod.Post) req.Content = new StringContent("", System.Text.Encoding.UTF8, "application/json");

        using var resp = await http.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
        {
            var hint = resp.StatusCode == HttpStatusCode.Forbidden ? " (precisa ser admin do Power Platform ou dono do item)" : "";
            throw new HttpRequestException($"API do Power Platform {(int)resp.StatusCode}{hint}: {body[..Math.Min(300, body.Length)]}", null, resp.StatusCode);
        }
        return body.Trim().Length == 0 ? null : JsonDocument.Parse(body);
    }
}
