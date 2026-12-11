// =============================================================================
//  EnvironmentInventoryService.cs — Inventário de um ambiente pela Web API do
//  Dataverse: apps (canvas e model-driven), fluxos de nuvem, connection
//  references e registros por tabela. Marca o que pede atenção: dono
//  desativado, fluxo desligado, referência sem conexão.
//  Com withAdmin, junta a capacidade em GB e o status real das conexões, que só
//  saem das APIs de admin do Power Platform (PowerPlatformAdminService).
// =============================================================================

using System.Net.Http;
using System.Text.Json;
using static D365Assistant.Core.Services.Tools.DataverseReader;

namespace D365Assistant.Core.Services.Tools;

/// <summary>Uma linha do inventário. Issue vazio = nada a apontar.</summary>
public sealed record InventoryRow(string Kind, string Name, string Detail, string Issue = "");

public sealed class EnvironmentInventoryService(HttpClient http, IExternalAuthService auth)
{
    private readonly DataverseReader _reader = new(http, auth, "Inventory");
    public const int TopTables = 30;

    public async Task<List<InventoryRow>> LoadAsync(string environmentUrl, CancellationToken ct = default, bool withAdmin = false)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        var rows = new List<InventoryRow>();

        // Cada parte isolada: falta de permissão numa não derruba o resto.
        async Task Part(string what, Func<Task> run)
        {
            try { await run(); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                rows.Add(new InventoryRow("Aviso", $"Não foi possível ler {what}", ex.Message, "Erro"));
            }
        }

        var disabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await Part("usuários desativados", async () =>
        {
            foreach (var u in await _reader.GetAllAsync(env, $"{api}/systemusers?$select=systemuserid&$filter=isdisabled eq true", ct))
                disabled.Add(Str(u, "systemuserid"));
        });
        string OwnerIssue(JsonElement e) => disabled.Contains(Str(e, "_ownerid_value")) ? "Dono desativado" : "";
        string Owner(JsonElement e) => Formatted(e, "_ownerid_value") is { Length: > 0 } o ? $"Dono: {o}" : "";

        await Part("apps canvas", async () =>
        {
            foreach (var a in await _reader.GetAllAsync(env, $"{api}/canvasapps?$select=displayname,name,_ownerid_value,lastpublishtime", ct))
                rows.Add(new InventoryRow("App canvas", Name(a, "displayname", "name"),
                    Join(Owner(a), Date(a, "lastpublishtime", "publicado")), OwnerIssue(a)));
        });

        await Part("apps model-driven", async () =>
        {
            foreach (var a in await _reader.GetAllAsync(env, $"{api}/appmodules?$select=name,uniquename,modifiedon", ct))
                rows.Add(new InventoryRow("App model-driven", Name(a, "name", "uniquename"),
                    Join(Str(a, "uniquename"), Date(a, "modifiedon", "alterado"))));
        });

        await Part("fluxos", async () =>
        {
            // category 5 = fluxo de nuvem (Power Automate); statecode 1 = ligado.
            foreach (var f in await _reader.GetAllAsync(env, $"{api}/workflows?$select=name,statecode,_ownerid_value,modifiedon&$filter=category eq 5", ct))
            {
                var issue = OwnerIssue(f) is { Length: > 0 } o ? o : Int(f, "statecode") == 1 ? "" : "Desligado";
                rows.Add(new InventoryRow("Fluxo", Name(f, "name"), Join(Owner(f), Date(f, "modifiedon", "alterado")), issue));
            }
        });

        await Part("connection references", async () =>
        {
            foreach (var c in await _reader.GetAllAsync(env, $"{api}/connectionreferences?$select=connectionreferencedisplayname,connectionreferencelogicalname,connectorid,connectionid", ct))
                rows.Add(new InventoryRow("Conexão", Name(c, "connectionreferencedisplayname", "connectionreferencelogicalname"),
                    Join(Str(c, "connectorid").Split('/')[^1], Str(c, "connectionreferencelogicalname")),
                    Str(c, "connectionid").Length == 0 ? "Sem conexão" : ""));
        });

        await Part("registros por tabela", async () =>
        {
            foreach (var (table, count) in (await CountsAsync(env, api, ct)).OrderByDescending(t => t.Value).Take(TopTables))
                rows.Add(new InventoryRow("Tabela", table, $"{count:N0} registros"));
        });

        if (withAdmin)
        {
            var admin = new PowerPlatformAdminService(http, auth);
            await Part("a capacidade (API de admin)", async () => rows.AddRange(await admin.CapacityAsync(env, ct)));
            await Part("o status das conexões (API de admin)", async () => rows.AddRange(await admin.ConnectionsAsync(env, ct)));
        }

        return rows;
    }

    /// <summary>Contagem por tabela (snapshot do Dataverse, atualizado a cada ~24h).</summary>
    private async Task<Dictionary<string, long>> CountsAsync(string env, string api, CancellationToken ct)
    {
        var tables = (await _reader.GetAllAsync(env, $"{api}/EntityDefinitions?$select=LogicalName&$filter=IsValidForAdvancedFind eq true", ct))
            .Select(e => Str(e, "LogicalName")).Where(n => n.Length > 0).ToList();
        var counts = new Dictionary<string, long>();
        foreach (var chunk in tables.Chunk(100)) // limita o tamanho da URL
        {
            var names = Uri.EscapeDataString(JsonSerializer.Serialize(chunk));
            using var doc = await _reader.GetJsonAsync(env, $"{api}/RetrieveTotalRecordCount(EntityNames=@p)?@p={names}", ct);
            if (!doc.RootElement.TryGetProperty("EntityRecordCountCollection", out var col)) continue;
            var keys = col.GetProperty("Keys").EnumerateArray().Select(k => k.GetString() ?? "").ToList();
            var values = col.GetProperty("Values").EnumerateArray().Select(v => v.GetInt64()).ToList();
            for (var i = 0; i < Math.Min(keys.Count, values.Count); i++) counts[keys[i]] = values[i];
        }
        return counts;
    }

    private static string Name(JsonElement e, params string[] props) =>
        props.Select(p => Str(e, p)).FirstOrDefault(s => s.Length > 0) ?? "(sem nome)";

    private static string Date(JsonElement e, string prop, string label) =>
        DateTime.TryParse(Str(e, prop), out var d) ? $"{label} em {d:dd/MM/yyyy}" : "";

    private static string Join(params string[] parts) => string.Join("  ·  ", parts.Where(p => p.Length > 0));
}
