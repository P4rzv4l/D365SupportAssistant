// =============================================================================
//  DependencySearchService.cs — Procura um termo nos metadados e componentes
//  de um ambiente Dataverse (port de find_field.py + levantamento_cnpj.py).
//
//  Onde procura: campos (nome lógico/exibição), Web Resources de texto,
//  formulários, views, workflows/fluxos e plugin steps. A comparação é feita
//  aqui (case-insensitive); o termo nunca vai para a URL OData.
// =============================================================================

using Serilog;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace D365Assistant.Core.Services.Tools;

[Flags]
public enum DependencyScope
{
    None = 0,
    Fields = 1,
    WebResources = 2,
    Forms = 4,
    Views = 8,
    Workflows = 16,
    PluginSteps = 32,
    All = Fields | WebResources | Forms | Views | Workflows | PluginSteps,
}

/// <summary>Uma ocorrência do termo. Entity = tabela relacionada, quando houver.</summary>
public sealed record DependencyHit(string Kind, string Name, string Entity, string Snippet);

public sealed class DependencySearchService
{
    private const int SnippetRadius = 120;
    private const int MaxRetries = 3;

    // Tipos de Web Resource com conteúdo texto: HTML, CSS, JS, XML, XSL, RESX
    private const string TextWebResourceFilter =
        "webresourcetype eq 1 or webresourcetype eq 2 or webresourcetype eq 3 or " +
        "webresourcetype eq 4 or webresourcetype eq 9 or webresourcetype eq 12";

    private readonly HttpClient _http;
    private readonly IExternalAuthService _auth;

    public DependencySearchService(HttpClient http, IExternalAuthService auth)
    {
        _http = http;
        _auth = auth;
    }

    public async Task<List<DependencyHit>> SearchAsync(
        string environmentUrl, string term, DependencyScope scopes,
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(environmentUrl?.Trim(), UriKind.Absolute, out var envUri))
            throw new ArgumentException("Informe a URL do ambiente (ex.: https://org.crm2.dynamics.com).");
        if (string.IsNullOrWhiteSpace(term))
            throw new ArgumentException("Informe o termo a procurar.");

        term = term.Trim();
        var env = envUri.GetLeftPart(UriPartial.Authority);
        var api = $"{env}/api/data/v9.2";
        var hits = new List<DependencyHit>();

        if (scopes.HasFlag(DependencyScope.Fields))
        {
            progress?.Report("Procurando em campos (metadados)...");
            var url = $"{api}/EntityDefinitions?$select=LogicalName,DisplayName" +
                      "&$expand=Attributes($select=LogicalName,DisplayName,AttributeType)";
            foreach (var entity in await GetAllAsync(env, url, ct))
            {
                var entityName = Str(entity, "LogicalName");
                if (!entity.TryGetProperty("Attributes", out var attrs) || attrs.ValueKind != JsonValueKind.Array)
                    continue;
                foreach (var attr in attrs.EnumerateArray())
                {
                    var logical = Str(attr, "LogicalName");
                    var display = Label(attr, "DisplayName");
                    if (Contains(logical, term) || Contains(display, term))
                        hits.Add(new DependencyHit("Campo", logical, entityName,
                            $"{display} ({Str(attr, "AttributeType")})".Trim()));
                }
            }
        }

        if (scopes.HasFlag(DependencyScope.WebResources))
        {
            progress?.Report("Procurando em Web Resources...");
            var url = $"{api}/webresourceset?$select=name,content&$filter={Uri.EscapeDataString(TextWebResourceFilter)}";
            foreach (var wr in await GetAllAsync(env, url, ct))
                AddIfFound(hits, "Web Resource", Str(wr, "name"), "", DecodeBase64(Str(wr, "content")), term);
        }

        if (scopes.HasFlag(DependencyScope.Forms))
        {
            progress?.Report("Procurando em formulários...");
            foreach (var f in await GetAllAsync(env, $"{api}/systemforms?$select=name,formxml,objecttypecode", ct))
                AddIfFound(hits, "Formulário", Str(f, "name"), Str(f, "objecttypecode"), Str(f, "formxml"), term);
        }

        if (scopes.HasFlag(DependencyScope.Views))
        {
            progress?.Report("Procurando em views...");
            foreach (var v in await GetAllAsync(env, $"{api}/savedqueries?$select=name,fetchxml,layoutxml,returnedtypecode", ct))
                AddIfFound(hits, "View", Str(v, "name"), Str(v, "returnedtypecode"),
                    Str(v, "fetchxml") + " " + Str(v, "layoutxml"), term);
        }

        if (scopes.HasFlag(DependencyScope.Workflows))
        {
            progress?.Report("Procurando em workflows e fluxos...");
            foreach (var w in await GetAllAsync(env, $"{api}/workflows?$select=name,clientdata,xaml,primaryentity", ct))
                AddIfFound(hits, "Workflow/Fluxo", Str(w, "name"), Str(w, "primaryentity"),
                    Str(w, "clientdata") + " " + Str(w, "xaml"), term);
        }

        if (scopes.HasFlag(DependencyScope.PluginSteps))
        {
            progress?.Report("Procurando em plugin steps...");
            foreach (var s in await GetAllAsync(env, $"{api}/sdkmessageprocessingsteps?$select=name,filteringattributes,configuration", ct))
                AddIfFound(hits, "Plugin Step", Str(s, "name"), "",
                    Str(s, "filteringattributes") + " " + Str(s, "configuration"), term);
        }

        progress?.Report($"{hits.Count} ocorrência(s) de \"{term}\".");
        return hits;
    }

    // ── Busca de texto (pública para testes) ──────────────────────────────────

    /// <summary>
    /// Devolve o trecho ao redor da primeira ocorrência (case-insensitive), em uma
    /// linha, ou null se o termo não aparece.
    /// </summary>
    public static string? FindSnippet(string? text, string term, int radius = SnippetRadius)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(term)) return null;
        var idx = text.IndexOf(term, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;

        var start = Math.Max(0, idx - radius);
        var end = Math.Min(text.Length, idx + term.Length + radius);
        var snippet = text[start..end].Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
        return (start > 0 ? "…" : "") + snippet.Trim() + (end < text.Length ? "…" : "");
    }

    private static void AddIfFound(List<DependencyHit> hits, string kind, string name, string entity, string? text, string term)
    {
        var snippet = FindSnippet(text, term);
        if (snippet is not null)
            hits.Add(new DependencyHit(kind, name, entity, snippet));
    }

    private static bool Contains(string? s, string term) =>
        !string.IsNullOrEmpty(s) && s.Contains(term, StringComparison.OrdinalIgnoreCase);

    private static string? DecodeBase64(string? b64)
    {
        if (string.IsNullOrEmpty(b64)) return null;
        try { return Encoding.UTF8.GetString(Convert.FromBase64String(b64)); }
        catch (FormatException) { return null; }
    }

    private static string Str(JsonElement e, string prop) =>
        e.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static string Label(JsonElement e, string prop) =>
        e.TryGetProperty(prop, out var dn)
        && dn.ValueKind == JsonValueKind.Object
        && dn.TryGetProperty("UserLocalizedLabel", out var ul)
        && ul.ValueKind == JsonValueKind.Object
            ? Str(ul, "Label")
            : "";

    // ── HTTP: paginação + retry em 401/429/5xx ────────────────────────────────

    private async Task<List<JsonElement>> GetAllAsync(string env, string url, CancellationToken ct)
    {
        var all = new List<JsonElement>();
        string? next = url;
        while (next is not null)
        {
            using var doc = await GetJsonAsync(env, next, ct);
            if (doc.RootElement.TryGetProperty("value", out var value))
                foreach (var item in value.EnumerateArray())
                    all.Add(item.Clone());
            next = doc.RootElement.TryGetProperty("@odata.nextLink", out var nl) ? nl.GetString() : null;
        }
        return all;
    }

    private async Task<JsonDocument> GetJsonAsync(string env, string url, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            var headers = await _auth.GetHeadersAsync(env, ct);
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            foreach (var (k, v) in headers)
                req.Headers.TryAddWithoutValidation(k, v);
            req.Headers.TryAddWithoutValidation("Prefer", "odata.maxpagesize=500");

            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (resp.IsSuccessStatusCode)
            {
                await using var stream = await resp.Content.ReadAsStreamAsync(ct);
                return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            }

            if (resp.StatusCode == HttpStatusCode.Unauthorized && attempt <= MaxRetries)
            {
                _auth.InvalidateCache(env);
                continue;
            }

            var transient = resp.StatusCode == HttpStatusCode.TooManyRequests || (int)resp.StatusCode >= 500;
            if (transient && attempt <= MaxRetries)
            {
                var delay = TimeSpan.FromSeconds(Math.Min(60, (resp.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(Math.Pow(2, attempt))).TotalSeconds));
                Log.Warning("[DependencySearch] {Status}, nova tentativa em {Delay}s", (int)resp.StatusCode, delay.TotalSeconds);
                await Task.Delay(delay, ct);
                continue;
            }

            var body = await resp.Content.ReadAsStringAsync(ct);
            throw new HttpRequestException($"Dataverse {(int)resp.StatusCode}: {body[..Math.Min(300, body.Length)]}");
        }
    }
}
