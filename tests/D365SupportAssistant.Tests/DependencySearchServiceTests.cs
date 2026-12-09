using D365Assistant.Core.Services;
using D365Assistant.Core.Services.Tools;
using System.Net;
using System.Net.Http;
using System.Text;

namespace D365SupportAssistant.Tests;

public class DependencySearchServiceTests
{
    private const string Env = "https://org.crm2.dynamics.com";

    private sealed class FakeAuth : IExternalAuthService
    {
        public event EventHandler<DeviceCodeEventArgs>? DeviceCodeRequired { add { } remove { } }
        public Task<Dictionary<string, string>> GetHeadersAsync(string environmentUrl, CancellationToken ct = default) =>
            Task.FromResult(new Dictionary<string, string> { ["Authorization"] = "Bearer x" });
        public void InvalidateCache(string environmentUrl) { }
        public void InvalidateAll() { }
    }

    /// <summary>Responde por prefixo de caminho; registra as URLs pedidas.</summary>
    private sealed class FakeHandler(Dictionary<string, string> routes) : HttpMessageHandler
    {
        public List<string> Requested { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.ToString();
            Requested.Add(url);
            var key = routes.Keys.FirstOrDefault(k => url.Contains(k));
            var resp = key is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{}") }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(routes[key], Encoding.UTF8, "application/json") };
            return Task.FromResult(resp);
        }
    }

    private static string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s));

    [Fact]
    public void Trecho_e_case_insensitive_e_em_uma_linha()
    {
        var snippet = DependencySearchService.FindSnippet("linha 1\nvar x = Xrm.Page.getAttribute('BZP_CNPJ');\nfim", "bzp_cnpj", radius: 10);

        Assert.NotNull(snippet);
        Assert.Contains("BZP_CNPJ", snippet);
        Assert.DoesNotContain("\n", snippet);
    }

    [Fact]
    public void Sem_ocorrencia_devolve_null()
    {
        Assert.Null(DependencySearchService.FindSnippet("nada aqui", "cnpj"));
        Assert.Null(DependencySearchService.FindSnippet(null, "cnpj"));
    }

    [Fact]
    public async Task Encontra_em_campos_web_resources_e_segue_paginacao()
    {
        var routes = new Dictionary<string, string>
        {
            ["EntityDefinitions"] = """
                {"value":[{"LogicalName":"account","Attributes":[
                    {"LogicalName":"bzp_cnpj","AttributeType":"String","DisplayName":{"UserLocalizedLabel":{"Label":"CNPJ"}}},
                    {"LogicalName":"name","AttributeType":"String","DisplayName":{"UserLocalizedLabel":{"Label":"Nome"}}}]}]}
                """,
            ["webresourceset?$select=name,content&$filter"] = $$"""
                {"value":[{"name":"new_/a.js","content":"{{B64("Xrm.Page.getAttribute('bzp_cnpj')")}}"}],
                 "@odata.nextLink":"{{Env}}/api/data/v9.2/webresourceset?page=2"}
                """,
            ["webresourceset?page=2"] = $$"""
                {"value":[{"name":"new_/b.js","content":"{{B64("sem relação")}}"},
                          {"name":"new_/c.js","content":"{{B64("form.bzp_CNPJ")}}"}]}
                """,
        };
        var handler = new FakeHandler(routes);
        var service = new DependencySearchService(new HttpClient(handler), new FakeAuth());

        var hits = await service.SearchAsync(Env, "bzp_cnpj", DependencyScope.Fields | DependencyScope.WebResources);

        Assert.Contains(hits, h => h.Kind == "Campo" && h.Name == "bzp_cnpj" && h.Entity == "account");
        Assert.Contains(hits, h => h.Kind == "Web Resource" && h.Name == "new_/a.js");
        Assert.Contains(hits, h => h.Kind == "Web Resource" && h.Name == "new_/c.js");
        Assert.DoesNotContain(hits, h => h.Name == "new_/b.js" || h.Name == "name");
        Assert.Contains(handler.Requested, u => u.Contains("page=2"));
        // O termo nunca vai para a URL
        Assert.DoesNotContain(handler.Requested, u => u.Contains("bzp_cnpj"));
    }

    [Fact]
    public async Task Url_invalida_e_recusada()
    {
        var service = new DependencySearchService(new HttpClient(new FakeHandler([])), new FakeAuth());

        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.SearchAsync("org.crm", "x", DependencyScope.All));
    }
}
