// =============================================================================
//  DataverseReader.cs — Leitura (GET) na Web API de qualquer ambiente, com o
//  login externo. Compartilhado pelas ferramentas: paginação via nextLink,
//  retry em 401/429/5xx (Retry-After limitado a 60s) e helpers de JSON.
// =============================================================================

using Serilog;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace D365Assistant.Core.Services.Tools;

public sealed class DataverseReader(HttpClient http, IExternalAuthService auth, string logTag)
{
    private const int MaxRetries = 3;

    // Rótulos legíveis de lookups e option sets vêm como anotação FormattedValue.
    private const string Prefer =
        "odata.maxpagesize=500,odata.include-annotations=\"OData.Community.Display.V1.FormattedValue\"";

    /// <summary>Valida a URL e devolve (origem do ambiente, base da API v9.2).</summary>
    public static (string Env, string Api) ParseEnvironment(string? environmentUrl)
    {
        if (!Uri.TryCreate(environmentUrl?.Trim(), UriKind.Absolute, out var uri))
            throw new ArgumentException("Informe a URL do ambiente (ex.: https://org.crm2.dynamics.com).");
        var env = uri.GetLeftPart(UriPartial.Authority);
        return (env, $"{env}/api/data/v9.2");
    }

    public async Task<List<JsonElement>> GetAllAsync(string env, string url, CancellationToken ct, string prefer = Prefer)
    {
        var all = new List<JsonElement>();
        string? next = url;
        while (next is not null)
        {
            using var doc = await GetJsonAsync(env, next, ct, prefer);
            if (doc.RootElement.TryGetProperty("value", out var value))
                foreach (var item in value.EnumerateArray())
                    all.Add(item.Clone());
            next = doc.RootElement.TryGetProperty("@odata.nextLink", out var nl) ? nl.GetString() : null;
        }
        return all;
    }

    public async Task<JsonDocument> GetJsonAsync(string env, string url, CancellationToken ct, string prefer = Prefer)
    {
        for (var attempt = 1; ; attempt++)
        {
            var headers = await auth.GetHeadersAsync(env, ct);
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            foreach (var (k, v) in headers)
                req.Headers.TryAddWithoutValidation(k, v);
            req.Headers.TryAddWithoutValidation("Prefer", prefer);

            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (resp.IsSuccessStatusCode)
            {
                await using var stream = await resp.Content.ReadAsStreamAsync(ct);
                return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            }

            if (resp.StatusCode == HttpStatusCode.Unauthorized && attempt <= MaxRetries)
            {
                auth.InvalidateCache(env);
                continue;
            }

            var transient = resp.StatusCode == HttpStatusCode.TooManyRequests || (int)resp.StatusCode >= 500;
            if (transient && attempt <= MaxRetries)
            {
                var delay = TimeSpan.FromSeconds(Math.Min(60, (resp.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(Math.Pow(2, attempt))).TotalSeconds));
                Log.Warning("[{Tag}] {Status}, nova tentativa em {Delay}s", logTag, (int)resp.StatusCode, delay.TotalSeconds);
                await Task.Delay(delay, ct);
                continue;
            }

            var body = await resp.Content.ReadAsStringAsync(ct);
            throw new HttpRequestException($"Dataverse {(int)resp.StatusCode}: {body[..Math.Min(300, body.Length)]}");
        }
    }

    /// <summary>
    /// POST/PATCH/DELETE com corpo JSON (json null = sem corpo). Devolve o JSON da resposta
    /// (null em 204). Só repete em 401/429, quando o Dataverse não executou o pedido; 5xx pode ter gravado.
    /// </summary>
    public async Task<JsonDocument?> SendJsonAsync(string env, HttpMethod method, string url, string? json, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            using var req = new HttpRequestMessage(method, url);
            if (json is not null)
                req.Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
            foreach (var (k, v) in await auth.GetHeadersAsync(env, ct))
                req.Headers.TryAddWithoutValidation(k, v);

            using var resp = await http.SendAsync(req, ct);
            if (resp.IsSuccessStatusCode)
            {
                if (resp.StatusCode == HttpStatusCode.NoContent) return null;
                await using var stream = await resp.Content.ReadAsStreamAsync(ct);
                return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            }
            if (resp.StatusCode == HttpStatusCode.Unauthorized && attempt <= MaxRetries)
            {
                auth.InvalidateCache(env);
                continue;
            }
            if (resp.StatusCode == HttpStatusCode.TooManyRequests && attempt <= MaxRetries)
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(60, resp.Headers.RetryAfter?.Delta?.TotalSeconds ?? 5 * attempt)), ct);
                continue;
            }
            var body = await resp.Content.ReadAsStringAsync(ct);
            throw new HttpRequestException($"Dataverse {(int)resp.StatusCode}: {body[..Math.Min(400, body.Length)]}");
        }
    }

    // ── JSON helpers ──────────────────────────────────────────────────────────

    public static string Str(JsonElement e, string prop) =>
        e.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    public static int? Int(JsonElement e, string prop) =>
        e.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : null;

    public static bool Bool(JsonElement e, string prop) =>
        e.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.True;

    /// <summary>Texto legível de lookup/option set (anotação FormattedValue).</summary>
    public static string Formatted(JsonElement e, string prop) =>
        Str(e, prop + "@OData.Community.Display.V1.FormattedValue");

    /// <summary>Label localizado de metadados (ex.: DisplayName.UserLocalizedLabel.Label).</summary>
    public static string Label(JsonElement e, string prop) =>
        e.TryGetProperty(prop, out var dn)
        && dn.ValueKind == JsonValueKind.Object
        && dn.TryGetProperty("UserLocalizedLabel", out var ul)
        && ul.ValueKind == JsonValueKind.Object
            ? Str(ul, "Label")
            : "";
}
