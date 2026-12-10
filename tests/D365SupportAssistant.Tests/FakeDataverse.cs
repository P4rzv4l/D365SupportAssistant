using D365Assistant.Core.Services;
using System.Net;
using System.Net.Http;
using System.Text;

namespace D365SupportAssistant.Tests;

internal sealed class FakeAuth : IExternalAuthService
{
    public event EventHandler<DeviceCodeEventArgs>? DeviceCodeRequired { add { } remove { } }
    public Task<Dictionary<string, string>> GetHeadersAsync(string environmentUrl, CancellationToken ct = default) =>
        Task.FromResult(new Dictionary<string, string> { ["Authorization"] = "Bearer x" });
    public Task<Dictionary<string, string>> GetHeadersAsync(D365Assistant.Core.Models.Vault.VaultConnection connection, CancellationToken ct = default) =>
        GetHeadersAsync(connection.Url, ct);
    public void InvalidateCache(string environmentUrl) { }
    public void InvalidateAll() { }
}

/// <summary>Responde pela primeira chave contida na URL; registra as URLs pedidas.</summary>
internal sealed class FakeHandler(Dictionary<string, string> routes) : HttpMessageHandler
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
