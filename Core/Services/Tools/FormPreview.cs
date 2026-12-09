// =============================================================================
//  FormPreview.cs — pré-visualização de formulário do Customer Insights - Journeys.
//  Substitui o "Validador de Formulario Site" (server.py do uteis): monta uma
//  página com o formulário e serve em http://localhost, porque o formulário
//  hospedado costuma não carregar a partir de um arquivo local (file://).
// =============================================================================

using System.Net;
using System.Text;

namespace D365Assistant.Core.Services.Tools;

public static class FormPreview
{
    /// <summary>
    /// Aceita o link do formulário independente (vira um iframe) ou o código de
    /// incorporação copiado do Journeys (entra na página como está).
    /// </summary>
    public static string BuildHtml(string input)
    {
        var text = (input ?? "").Trim();
        if (text.Length == 0) throw new ArgumentException("Cole o link do formulário ou o código de incorporação.");

        string body;
        if (text.StartsWith('<'))
            body = text;
        else if (Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
            body = $"<iframe src=\"{WebUtility.HtmlEncode(uri.AbsoluteUri)}\" title=\"Formulário\" " +
                   "style=\"width:100%;min-height:600px;border:none\"></iframe>";
        else
            throw new ArgumentException("Use um link https do formulário ou o código de incorporação (começa com <).");

        return $$"""
            <!DOCTYPE html>
            <html lang="pt-BR">
            <head>
            <meta charset="UTF-8">
            <meta name="viewport" content="width=device-width, initial-scale=1.0">
            <title>Pré-visualização do formulário</title>
            <style>
              body { margin:0; background:#f5f5f5; font-family:Segoe UI, sans-serif; }
              .wrap { max-width:960px; margin:40px auto; padding:0 16px; }
              h1 { font-size:20px; font-weight:600; color:#333; margin:0 0 16px; }
              .card { background:#fff; border-radius:12px; box-shadow:0 2px 12px rgba(0,0,0,.08); padding:24px; }
            </style>
            </head>
            <body>
            <div class="wrap">
              <h1>Pré-visualização do formulário</h1>
              <div class="card">
            {{body}}
              </div>
            </div>
            </body>
            </html>
            """;
    }
}

/// <summary>Servidor local de uma página só. Fica de pé enquanto o app estiver aberto.</summary>
public sealed class FormPreviewServer : IDisposable
{
    private HttpListener? _listener;
    private volatile string _html = "";

    public string? Address { get; private set; }

    /// <summary>Publica a página e devolve o endereço local (porta 8000 ou a próxima livre).</summary>
    public string Publish(string html)
    {
        _html = html;
        if (_listener is null) Start();
        return Address!;
    }

    private void Start()
    {
        for (var port = 8000; port < 8020; port++)
        {
            var listener = new HttpListener();
            var prefix = $"http://localhost:{port}/";
            listener.Prefixes.Add(prefix);
            try { listener.Start(); }
            catch (HttpListenerException) { listener.Close(); continue; }

            _listener = listener;
            Address = prefix;
            _ = Task.Run(Serve);
            return;
        }
        throw new InvalidOperationException("Nenhuma porta livre entre 8000 e 8019 para abrir a pré-visualização.");
    }

    private async Task Serve()
    {
        while (_listener is { IsListening: true } l)
        {
            HttpListenerContext ctx;
            try { ctx = await l.GetContextAsync(); }
            catch { return; } // listener fechado
            try
            {
                var bytes = Encoding.UTF8.GetBytes(_html);
                ctx.Response.ContentType = "text/html; charset=utf-8";
                ctx.Response.ContentLength64 = bytes.Length;
                await ctx.Response.OutputStream.WriteAsync(bytes);
            }
            catch { /* navegador cancelou */ }
            finally { ctx.Response.Close(); }
        }
    }

    public void Dispose() => _listener?.Close();
}
