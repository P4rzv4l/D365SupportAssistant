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
            [new("statecode", "eq", "0"), new("fullname", "like", "a&b_1"), new("createdon", "lt", "01/02/2025", IsDate: true), new("emailaddress1", "null", "x"), new("telephone1", "eq", "01/02/2025")],
            null, ["statecode"], 5000);
        var fetch = XElement.Parse(xml);
        Assert.Equal("5000", fetch.Attribute("count")!.Value);
        var entity = fetch.Element("entity")!;
        Assert.Equal(["contactid", "statecode", "fullname"], entity.Elements("attribute").Select(a => a.Attribute("name")!.Value));
        var conds = entity.Element("filter")!.Elements("condition").ToList();
        Assert.Equal("%a&b[_]1%", conds[1].Attribute("value")!.Value); // _ é curinga no like
        Assert.Equal("01/02/2025", conds[4].Attribute("value")!.Value); // texto não vira data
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
        Assert.Equal("100", fetch.Attribute("count")!.Value);
        Assert.Equal("true", fetch.Attribute("distinct")!.Value);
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
    [InlineData("Decimal", "10,5", "10.5")]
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
        var updates = Enumerable.Range(0, 250).Select(_ => (Guid.NewGuid(), new JsonObject { ["statecode"] = 1 }, "W/\"1\"")).ToList();

        var failures = await svc.UpdateAsync("https://org.crm.dynamics.com", Contact, updates, null, default);

        Assert.Equal([100, 100, 100, 50], handler.Sizes); // o 1º lote foi repetido após o 429
        Assert.Single(failures); // o registro com erro não derruba o lote
        Assert.Equal(updates[0].Item1, failures[0].Id);
        Assert.All(handler.Bodies, b => Assert.DoesNotContain("changeset", b));
        Assert.Contains("If-Match: W/\"1\"", handler.Bodies[0]);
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

    [Fact]
    public void Fetch_colado_vazio_ou_com_outer_filtrado_e_recusado()
    {
        Assert.Throws<ArgumentException>(() => BulkUpdateService.BuildFetch(Contact, [], "  ", [], 10));
        Assert.Throws<ArgumentException>(() => BulkUpdateService.BuildFetch(Contact, [],
            """<fetch><entity name="contact"><link-entity name="account" from="accountid" to="parentcustomerid" link-type="outer"><filter><condition attribute="name" operator="eq" value="A"/></filter></link-entity></entity></fetch>""",
            [], 10));
    }

    [Theory]
    [InlineData("1.234")]   // ponto de milhar ou decimal? ambíguo: recusa
    [InlineData("abc")]
    public void Numero_ambiguo_na_tela_e_recusado(string text) =>
        Assert.Throws<FormatException>(() => BulkUpdateService.ToJson(new FieldInfo("f", "F", "Money", true, null), text));

    [Theory]
    [InlineData("Double", "1E-05", "1E-05")]
    [InlineData("Money", "1234.5", "1234.5")]
    [InlineData("String", "   ", "\"   \"")]
    public void Valor_do_backup_volta_igual(string type, string raw, string json) =>
        Assert.Equal(json, BulkUpdateService.ToJson(new FieldInfo("f", "F", type, true, null), raw, fromBackup: true)!.ToJsonString());

    [Theory]
    [InlineData("DateOnly", "01/02/2025", "2025-02-01")]
    [InlineData("DateOnly", "2025-02-01", "2025-02-01")]
    [InlineData("TimeZoneIndependent", "01/02/2025 10:00", "2025-02-01T10:00:00")]
    [InlineData("TimeZoneIndependent", "2025-02-01T10:00:00Z", "2025-02-01T10:00:00")]
    [InlineData("UserLocal", "2025-02-01T10:00:00Z", "2025-02-01T10:00:00Z")]
    public void Data_respeita_o_comportamento_do_campo(string behavior, string text, string expected) =>
        Assert.Equal(expected, BulkUpdateService.ToJson(new FieldInfo("f", "F", "DateTime", true, null, behavior), text)!.GetValue<string>());

    [Fact]
    public async Task Timeout_marca_o_lote_e_continua()
    {
        var calls = 0;
        var handler = new LambdaHandler(_ => ++calls == 1
            ? throw new TaskCanceledException("timeout")
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("--b\r\n\r\nHTTP/1.1 204 No Content\r\n\r\n--b--") });
        var svc = new BulkUpdateService(new HttpClient(handler), new FakeAuth());
        var updates = Enumerable.Range(0, 101).Select(_ => (Guid.NewGuid(), new JsonObject(), "*")).ToList();
        var failures = await svc.UpdateAsync("https://org.crm.dynamics.com", Contact, updates, null, default);
        Assert.Equal(2, calls);
        Assert.Equal(100, failures.Count);
    }

    [Fact]
    public async Task Abortar_no_meio_diz_o_que_foi_gravado_e_o_que_ficou_incerto()
    {
        using var cts = new CancellationTokenSource();
        var calls = 0;
        var handler = new LambdaHandler(_ =>
        {
            if (++calls == 2) { cts.Cancel(); throw new TaskCanceledException(); } // aborta com o 2º lote em voo
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(string.Concat(Enumerable.Repeat("--b\r\n\r\nHTTP/1.1 204 No Content\r\n\r\n", 2)) + "--b--") };
        });
        var svc = new BulkUpdateService(new HttpClient(handler), new FakeAuth());
        var updates = Enumerable.Range(0, 5).Select(_ => (Guid.NewGuid(), new JsonObject(), "*")).ToList();
        var ex = await Assert.ThrowsAsync<BulkCancelledException>(() => svc.UpdateAsync("https://org.crm.dynamics.com", Contact, updates, null, cts.Token, 2));
        Assert.Equal(2, calls);
        Assert.Equal((2, 2), (ex.Done, ex.InFlight));
        Assert.Empty(ex.Failures);
    }

    private sealed class LambdaHandler(Func<HttpRequestMessage, HttpResponseMessage> f) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => Task.FromResult(f(r));
    }

    [Fact]
    public async Task Tamanho_do_lote_configuravel_com_teto()
    {
        var sizes = new List<int>();
        var handler = new LambdaHandler(r =>
        {
            var n = r.Content!.ReadAsStringAsync().Result.Split("PATCH ").Length - 1;
            sizes.Add(n);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(string.Concat(Enumerable.Repeat("--b\r\n\r\nHTTP/1.1 204 No Content\r\n\r\n", n)) + "--b--") };
        });
        var svc = new BulkUpdateService(new HttpClient(handler), new FakeAuth());
        var updates = Enumerable.Range(0, 1200).Select(_ => (Guid.NewGuid(), new JsonObject(), "*")).ToList();
        Assert.Empty(await svc.UpdateAsync("https://org.crm.dynamics.com", Contact, updates, null, default, batchSize: 250));
        Assert.Equal([250, 250, 250, 250, 200], sizes);
        sizes.Clear();
        await svc.UpdateAsync("https://org.crm.dynamics.com", Contact, updates, null, default, batchSize: 5000);
        Assert.Equal([500, 500, 200], sizes); // teto de 500
    }
}
