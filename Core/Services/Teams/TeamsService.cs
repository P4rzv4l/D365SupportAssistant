// =============================================================================
//  TeamsService.cs — Envia uma mensagem no Teams para um de três destinos:
//   • Webhook: link de um fluxo (Workflows) que publica num canal ou num chat;
//   • Person:  conversa com uma pessoa, pelo Microsoft Graph;
//   • Me:      conversa consigo mesmo ("48:notes"), também pelo Graph.
//  Toda falha sai como TeamsException, pronta para mostrar ao usuário.
// =============================================================================

using D365Assistant.Core.Models.Config;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace D365Assistant.Core.Services.Teams;

public sealed class TeamsException(string message, Exception? inner = null) : Exception(message, inner);

public sealed record TeamsMessage(string Title, IReadOnlyList<(string Label, string Text)> Lines, string Color = "Accent");

public sealed class TeamsService(HttpClient http, ITeamsAuth auth)
{
    private const string Graph = "https://graph.microsoft.com/v1.0";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private const string UseFlow = "Se preferir não depender do TI, escolha \"Canal ou chat\" e use o link de um fluxo.";

    /// <summary>Espera entre tentativas; trocada nos testes.</summary>
    public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;

    /// <summary>Envia e devolve para onde foi, em texto. interactive permite abrir o navegador para login.</summary>
    public async Task<string> SendAsync(NotifyConfig cfg, TeamsMessage message, bool interactive = false, CancellationToken ct = default)
    {
        if (cfg.TeamsTarget is not (NotifyConfig.ToPerson or NotifyConfig.ToMe))
        {
            await SendWebhookAsync(cfg.TeamsWebhookUrl, message, ct);
            return "o fluxo do Teams";
        }

        if (cfg.TeamsTarget == NotifyConfig.ToPerson && EmailError(cfg.TeamsRecipient) is { } error) throw new TeamsException(error);

        var token = await auth.GetTokenAsync(cfg, interactive, ct);
        using var me = await GraphAsync(HttpMethod.Get, "/me?$select=id,displayName,mail,userPrincipalName", null, token, "ler a sua conta", ct);
        string? Me(string name) => me.RootElement.TryGetProperty(name, out var v) ? v.GetString() : null;
        var recipient = cfg.TeamsRecipient.Trim();

        var toSelf = cfg.TeamsTarget == NotifyConfig.ToMe
            || string.Equals(recipient, Me("mail"), StringComparison.OrdinalIgnoreCase)
            || string.Equals(recipient, Me("userPrincipalName"), StringComparison.OrdinalIgnoreCase);

        // "48:notes" é a conversa consigo mesmo. A Microsoft não documenta esse id, por isso a falha tem mensagem própria.
        var chatId = toSelf ? "48:notes" : await OpenChatAsync(Me("id")!, recipient, token, ct);
        var body = new { body = new { contentType = "html", content = Html(message) } };
        using var sent = await GraphAsync(HttpMethod.Post, $"/chats/{Uri.EscapeDataString(chatId)}/messages", body, token,
            toSelf ? "escrever na conversa com você mesmo" : "enviar a mensagem", ct);
        return toSelf ? $"a sua própria conversa ({Me("userPrincipalName")})" : recipient;
    }

    // ── Webhook (fluxo do Teams) ──────────────────────────────────────────────

    /// <summary>Problema no link do fluxo, ou null se parece certo.</summary>
    public static string? WebhookError(string? text)
    {
        var url = (text ?? "").Trim();
        if (url.Length == 0) return "Cole o link do fluxo do Teams.";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https") return "O link precisa começar com https://. Copie inteiro, do jeito que o Teams mostrou.";
        if (uri.Host.Equals("teams.microsoft.com", StringComparison.OrdinalIgnoreCase) || uri.Host.Equals("teams.cloud.microsoft", StringComparison.OrdinalIgnoreCase))
            return "Este é o link do canal, não o do fluxo. Crie o fluxo no Teams e copie o link que aparece no final.";
        if (uri.Host.EndsWith("make.powerautomate.com", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith("flow.microsoft.com", StringComparison.OrdinalIgnoreCase))
            return "Este é o endereço da página do fluxo. Abra o gatilho dentro do fluxo e copie a \"URL do HTTP POST\".";
        return null;
    }

    private async Task SendWebhookAsync(string url, TeamsMessage message, CancellationToken ct)
    {
        if (WebhookError(url) is { } error) throw new TeamsException(error);
        using var resp = await SendAsync(() => new HttpRequestMessage(HttpMethod.Post, url.Trim()) { Content = Json(Card(message)) }, ct);
        if (resp.IsSuccessStatusCode) return;

        var old = new Uri(url.Trim()).Host.EndsWith("webhook.office.com", StringComparison.OrdinalIgnoreCase);
        throw new TeamsException(old
            ? "O Teams recusou este link. Ele é do modelo antigo de conector, que a Microsoft está desativando. Crie um fluxo e cole o link novo."
            : (int)resp.StatusCode switch
            {
                400 => "O fluxo não aceitou a mensagem. Use o modelo pronto de aviso por webhook do Teams, sem alterar o gatilho.",
                401 or 403 => "O fluxo recusou o envio. Confira se o link foi copiado inteiro e se o gatilho aceita \"Qualquer pessoa\".",
                404 or 410 => "Este fluxo não existe mais ou está desligado. Ligue o fluxo ou crie outro e cole o link novo.",
                429 => "O Teams está recebendo mensagens demais agora. Tente de novo em um minuto.",
                var s => $"O fluxo do Teams está com problema (erro {s}). Tente de novo em alguns minutos.",
            });
    }

    /// <summary>Adaptive Card no envelope que os modelos de fluxo do Teams esperam.</summary>
    public static JsonObject Card(TeamsMessage m) => new()
    {
        ["type"] = "message",
        ["attachments"] = new JsonArray(new JsonObject
        {
            ["contentType"] = "application/vnd.microsoft.card.adaptive",
            ["contentUrl"] = null,
            ["content"] = new JsonObject
            {
                ["$schema"] = "http://adaptivecards.io/schemas/adaptive-card.json",
                ["type"] = "AdaptiveCard",
                ["version"] = "1.4",
                ["body"] = new JsonArray(
                    new JsonObject { ["type"] = "TextBlock", ["text"] = m.Title, ["weight"] = "Bolder", ["size"] = "Medium", ["color"] = m.Color, ["wrap"] = true },
                    new JsonObject
                    {
                        ["type"] = "FactSet",
                        ["facts"] = new JsonArray(m.Lines.Select(l => (JsonNode)new JsonObject { ["title"] = l.Label, ["value"] = l.Text }).ToArray()),
                    }),
            },
        }),
    };

    // ── Microsoft Graph ───────────────────────────────────────────────────────

    public static string? EmailError(string? text) =>
        string.IsNullOrWhiteSpace(text) ? "Informe o e-mail de quem vai receber."
        : System.Text.RegularExpressions.Regex.IsMatch(text.Trim(), @"^[^@\s/]+@[^@\s/]+\.[^@\s/]+$") ? null
        : "Este e-mail não parece válido. Use o e-mail de trabalho da pessoa, ex.: maria@empresa.com.";

    /// <summary>Abre (ou reaproveita: o Graph devolve a existente) a conversa com a pessoa.</summary>
    private async Task<string> OpenChatAsync(string myId, string recipient, string token, CancellationToken ct)
    {
        JsonObject Member(string id) => new()
        {
            ["@odata.type"] = "#microsoft.graph.aadUserConversationMember",
            ["roles"] = new JsonArray("owner"),
            ["user@odata.bind"] = $"{Graph}/users('{id.Replace("'", "''")}')",
        };
        using var chat = await GraphAsync(HttpMethod.Post, "/chats",
            new JsonObject { ["chatType"] = "oneOnOne", ["members"] = new JsonArray(Member(myId), Member(recipient)) },
            token, $"abrir a conversa com {recipient}", ct);
        return chat.RootElement.GetProperty("id").GetString()!;
    }

    private async Task<JsonDocument> GraphAsync(HttpMethod method, string path, object? body, string token, string action, CancellationToken ct)
    {
        using var resp = await SendAsync(() =>
        {
            var req = new HttpRequestMessage(method, Graph + path);
            req.Headers.Authorization = new("Bearer", token);
            if (body is not null) req.Content = Json(body);
            return req;
        }, ct);
        var text = await resp.Content.ReadAsStringAsync(ct);
        if (resp.IsSuccessStatusCode)
        {
            try { return JsonDocument.Parse(text.Length == 0 ? "{}" : text); }
            catch (JsonException ex) { throw new TeamsException("O Teams devolveu uma resposta inesperada. Verifique se um proxy da empresa está no caminho.", ex); }
        }

        Serilog.Log.Warning("[Teams] Graph {Status} ao {Action}", (int)resp.StatusCode, action);
        var self = path.Contains("48%3Anotes");
        throw new TeamsException((int)resp.StatusCode switch
        {
            401 => "A conexão com o Teams expirou. Entre de novo.",
            429 => "O Teams está recebendo mensagens demais agora. Tente de novo em um minuto.",
            >= 500 => $"O Teams está instável agora (erro {(int)resp.StatusCode}). Tente de novo em alguns minutos.",
            _ when self => "O Teams não deixou escrever na conversa com você mesmo. Abra no Teams a conversa com o seu próprio nome, mande qualquer mensagem e tente de novo. " + UseFlow,
            403 => $"A sua conta não tem permissão para {action}. Um administrador pode liberar Chat.Create e ChatMessage.Send. {UseFlow}",
            400 or 404 when path == "/chats" => $"Não foi possível {action}. Confira o e-mail e se a pessoa usa o Teams na sua empresa.",
            var s => $"O Teams não deixou {action} (erro {s}). {UseFlow}",
        });
    }

    // ── Comum ─────────────────────────────────────────────────────────────────

    /// <summary>Envia com limite de tempo e uma nova tentativa quando o serviço pede para esperar (429/503: nada foi entregue).</summary>
    private async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> build, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(Timeout);
            HttpResponseMessage resp;
            try
            {
                using var req = build();
                resp = await http.SendAsync(req, cts.Token);
            }
            catch (OperationCanceledException ex) when (!ct.IsCancellationRequested) { throw new TeamsException("O Teams não respondeu em 30 segundos. Tente de novo.", ex); }
            catch (HttpRequestException ex) { throw new TeamsException("Sem conexão com o Teams. Verifique a internet, a VPN, o proxy da empresa e se o link está certo.", ex); }

            if (attempt > 1 || resp.StatusCode is not (HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)) return resp;
            var wait = Math.Clamp((resp.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(3)).TotalSeconds, 1, 15);
            resp.Dispose();
            await Delay(TimeSpan.FromSeconds(wait), ct);
        }
    }

    private static StringContent Json(object body) => new(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

    public static string Html(TeamsMessage m)
    {
        static string E(string s) => WebUtility.HtmlEncode(s);
        return $"<p><strong>{E(m.Title)}</strong></p><ul>{string.Concat(m.Lines.Select(l => $"<li><strong>{E(l.Label)}:</strong> {E(l.Text)}</li>"))}</ul>";
    }
}
