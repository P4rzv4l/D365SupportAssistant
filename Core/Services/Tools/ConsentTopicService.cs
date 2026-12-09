// =============================================================================
//  ConsentTopicService.cs — Tópicos de consentimento ativos do Customer Insights
//  Journeys / Marketing (port de lista_topicos.py): Id, nome e finalidade.
// =============================================================================

using System.Net.Http;
using static D365Assistant.Core.Services.Tools.DataverseReader;

namespace D365Assistant.Core.Services.Tools;

public sealed record ConsentTopic(string Id, string Name, string Purpose);

public sealed class ConsentTopicService(HttpClient http, IExternalAuthService auth)
{
    private readonly DataverseReader _reader = new(http, auth, "ConsentTopics");

    public async Task<List<ConsentTopic>> ListActiveAsync(string environmentUrl, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        var url = $"{api}/msdynmkt_topics?$select=msdynmkt_topicid,msdynmkt_name" +
                  "&$expand=msdynmkt_purposeId($select=msdynmkt_name)" +
                  "&$filter=statecode eq 0&$orderby=msdynmkt_name asc";
        try
        {
            var rows = await _reader.GetAllAsync(env, url, ct);
            return rows.Select(r => new ConsentTopic(
                Str(r, "msdynmkt_topicid"),
                Str(r, "msdynmkt_name"),
                r.TryGetProperty("msdynmkt_purposeId", out var p) && p.ValueKind == System.Text.Json.JsonValueKind.Object
                    ? Str(p, "msdynmkt_name")
                    : "(sem finalidade)")).ToList();
        }
        catch (HttpRequestException ex) when (ex.Message.StartsWith("Dataverse 404"))
        {
            throw new InvalidOperationException("Este ambiente não tem a tabela de tópicos (Customer Insights - Journeys não instalado).");
        }
    }
}
