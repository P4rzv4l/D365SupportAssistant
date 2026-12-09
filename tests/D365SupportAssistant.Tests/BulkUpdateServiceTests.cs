using D365Assistant.Core.Services.Tools;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace D365SupportAssistant.Tests;

public class BulkUpdateServiceTests
{
    private static readonly TableInfo Contact = new(Guid.NewGuid(), "contact", "contacts", "Contato", "contactid", "fullname");

    [Fact]
    public void Fetch_monta_filtro_com_limite_e_colunas()
    {
        var xml = BulkUpdateService.BuildFetch(Contact,
            [new("statecode", "eq", "0"), new("fullname", "like", "a&b"), new("createdon", "lt", "01/02/2025"), new("emailaddress1", "null", "x")],
            null, ["statecode"], 5000);
        var fetch = XElement.Parse(xml);
        Assert.Equal("5001", fetch.Attribute("count")!.Value);
        var entity = fetch.Element("entity")!;
        Assert.Equal(["contactid", "statecode", "fullname"], entity.Elements("attribute").Select(a => a.Attribute("name")!.Value));
        var conds = entity.Element("filter")!.Elements("condition").ToList();
        Assert.Equal("%a&b%", conds[1].Attribute("value")!.Value); // escapado pelo XML, não por concatenação
        Assert.Equal("2025-02-01", conds[2].Attribute("value")!.Value);
        Assert.Null(conds[3].Attribute("value"));
    }

    [Fact]
    public void Fetch_colado_mantem_filtro_e_troca_colunas()
    {
        const string custom = """
            <fetch top="10" aggregate="false"><entity name="contact"><all-attributes/><attribute name="x"/>
            <filter><condition attribute="statecode" operator="eq" value="0"/></filter>
            <link-entity name="account" from="accountid" to="parentcustomerid"><filter><condition attribute="name" operator="eq" value="A"/></filter></link-entity>
            </entity></fetch>
            """;
        var fetch = XElement.Parse(BulkUpdateService.BuildFetch(Contact, [], custom, ["statecode"], 100));
        var entity = fetch.Element("entity")!;
        Assert.Null(fetch.Attribute("top"));
        Assert.Equal("101", fetch.Attribute("count")!.Value);
        Assert.Empty(entity.Elements("all-attributes"));
        Assert.Equal(["contactid", "statecode", "fullname"], entity.Elements("attribute").Select(a => a.Attribute("name")!.Value));
        Assert.NotNull(entity.Element("filter"));
        Assert.NotNull(entity.Element("link-entity"));
    }

    [Fact]
    public void Fetch_colado_de_outra_tabela_e_recusado() =>
        Assert.Throws<ArgumentException>(() =>
            BulkUpdateService.BuildFetch(Contact, [], "<fetch><entity name=\"account\"/></fetch>", [], 10));

    [Theory]
    [InlineData("Integer", "42", "42")]
    [InlineData("Money", "1.234,50", "1234.50")]
    [InlineData("Decimal", "10.5", "10.5")]
    [InlineData("Boolean", "Não", "false")]
    [InlineData("Status", "2", "2")]
    [InlineData("String", " texto ", "\" texto \"")]
    public void Valor_digitado_vira_json_do_tipo(string type, string text, string json) =>
        Assert.Equal(json, BulkUpdateService.ToJson(new FieldInfo("f", "F", type, true, null), text)!.ToJsonString());

    [Fact]
    public void Valor_vazio_limpa_e_invalido_explica()
    {
        Assert.Null(BulkUpdateService.ToJson(new FieldInfo("f", "F", "Integer", true, null), ""));
        Assert.Throws<FormatException>(() => BulkUpdateService.ToJson(new FieldInfo("f", "F", "Integer", true, null), "abc"));
    }

    [Fact]
    public void Resposta_do_batch_por_registro()
    {
        const string resp = "--batchresponse_1\r\nContent-Type: application/http\r\n\r\nHTTP/1.1 204 No Content\r\n\r\n" +
                            "--batchresponse_1\r\nContent-Type: application/http\r\n\r\nHTTP/1.1 400 Bad Request\r\nContent-Type: application/json\r\n\r\n" +
                            "{\"error\":{\"code\":\"0x1\",\"message\":\"Campo \\\"x\\\" inválido\"}}\r\n--batchresponse_1--";
        var r = BulkUpdateService.ParseBatchResponse(resp);
        Assert.Equal([(204, ""), (400, "Campo \"x\" inválido")], r);
    }

    [Fact]
    public async Task Envia_em_lotes_de_100_e_repete_no_429()
    {
        var handler = new BatchHandler();
        var svc = new BulkUpdateService(new HttpClient(handler), new FakeAuth()) { Delay = (_, _) => Task.CompletedTask };
        var updates = Enumerable.Range(0, 250).Select(_ => (Guid.NewGuid(), new JsonObject { ["statecode"] = 1 })).ToList();

        var failures = await svc.UpdateAsync("https://org.crm.dynamics.com", Contact, updates, null, default);

        Assert.Equal([100, 100, 100, 50], handler.Sizes); // o 1º lote foi repetido após o 429
        Assert.Single(failures); // o registro com erro não derruba o lote
        Assert.Equal(updates[0].Item1, failures[0].Id);
        Assert.All(handler.Bodies, b => Assert.DoesNotContain("changeset", b));
    }

    private sealed class BatchHandler : HttpMessageHandler
    {
        public List<int> Sizes { get; } = [];
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = await request.Content!.ReadAsStringAsync(ct);
            Bodies.Add(body);
            var count = body.Split("PATCH ").Length - 1;
            Sizes.Add(count);
            Assert.Contains("odata.continue-on-error", request.Headers.GetValues("Prefer"));
            if (Sizes.Count == 1)
                return new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Headers = { RetryAfter = new(TimeSpan.Zero) } };
            var sb = new StringBuilder();
            for (var i = 0; i < count; i++)
                sb.Append(Sizes.Count == 2 && i == 0
                    ? "--b\r\n\r\nHTTP/1.1 412 Precondition Failed\r\n\r\n{\"error\":{\"message\":\"não existe\"}}\r\n"
                    : "--b\r\n\r\nHTTP/1.1 204 No Content\r\n\r\n");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sb + "--b--") };
        }
    }
}
