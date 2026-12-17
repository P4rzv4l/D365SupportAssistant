// =============================================================================
//  AiClient.cs — Uma pergunta, uma resposta, em qualquer provedor de IA.
//  Claude usa o SDK oficial; OpenAI (Responses), Gemini (generateContent) e os
//  compatíveis (chat/completions) são HTTP direto. Toda falha sai como
//  AiException, com o que aconteceu e o que fazer, em português.
// =============================================================================

using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta.Messages;
using D365Assistant.Core.Models.Config;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace D365Assistant.Core.Services.Ai;

public sealed class AiClient
{
    private const string OpenAiBase = "https://api.openai.com/v1";
    private const string GeminiBase = "https://generativelanguage.googleapis.com/v1beta";
    private const int MaxOutputTokens = 16000;

    /// <summary>Modelos do Claude que aceitam o desvio automático quando uma resposta é recusada.</summary>
    private static readonly string[] FallbackModels =
        ["claude-opus-5-5", "claude-opus-5", "claude-sonnet-5-5", "claude-fable-5-2", "claude-fable-5-1"];

    private readonly HttpClient _http;

    /// <summary>Modelos que pensam antes de responder podem passar de um minuto.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(120);

    public AiClient(HttpClient http)
    {
        _http = http;
        _http.Timeout = System.Threading.Timeout.InfiniteTimeSpan; // o limite é o Timeout acima, com mensagem própria
    }

    // ── API pública ───────────────────────────────────────────────────────────

    /// <summary>Envia a pergunta e devolve o texto da resposta.</summary>
    public Task<string> AskAsync(string provider, AiProviderConfig cfg, string system, string prompt, CancellationToken ct = default)
    {
        var p = AiProviders.Get(provider);
        var model = string.IsNullOrWhiteSpace(cfg.Model) ? p.DefaultModel : cfg.Model.Trim();
        if (model.Length == 0) throw new AiException("Escolha o modelo de IA em Configurações.");

        return GuardAsync(p, cfg, async token =>
        {
            var text = p.Id switch
            {
                AiProviders.Anthropic => await AskClaudeAsync(cfg, model, system, prompt, token),
                AiProviders.OpenAi => OpenAiText(await SendAsync(p, HttpMethod.Post, $"{OpenAiBase}/responses", cfg.ApiKey,
                    new { model, instructions = system, input = prompt, store = false }, token)),
                AiProviders.Gemini => GeminiText(await SendAsync(p, HttpMethod.Post, $"{GeminiBase}/models/{Uri.EscapeDataString(model)}:generateContent", cfg.ApiKey,
                    new
                    {
                        systemInstruction = new { parts = new[] { new { text = system } } },
                        contents = new[] { new { role = "user", parts = new[] { new { text = prompt } } } },
                    }, token)),
                _ => ChatText(await SendAsync(p, HttpMethod.Post, $"{AiProviders.NormalizeBaseUrl(cfg.BaseUrl)}/chat/completions", cfg.ApiKey,
                    new { model, messages = new[] { new { role = "system", content = system }, new { role = "user", content = prompt } } }, token)),
            };
            return string.IsNullOrWhiteSpace(text) ? throw new AiException($"{p.Name} respondeu sem texto. Tente de novo ou escolha outro modelo.") : text.Trim();
        }, ct);
    }

    /// <summary>Modelos de texto que a chave pode usar. Vazio quando o serviço não oferece a lista.</summary>
    public Task<IReadOnlyList<string>> ListModelsAsync(string provider, AiProviderConfig cfg, CancellationToken ct = default)
    {
        var p = AiProviders.Get(provider);
        return GuardAsync<IReadOnlyList<string>>(p, cfg, async token =>
        {
            switch (p.Id)
            {
                case AiProviders.Anthropic:
                    return (await Claude(cfg).Models.List(cancellationToken: token)).Items.Select(m => m.ID).ToList();
                case AiProviders.OpenAi:
                    return Ids(await SendAsync(p, HttpMethod.Get, $"{OpenAiBase}/models", cfg.ApiKey, null, token)).Where(IsOpenAiTextModel).ToList();
                case AiProviders.Gemini:
                    return GeminiModels(await SendAsync(p, HttpMethod.Get, $"{GeminiBase}/models?pageSize=1000", cfg.ApiKey, null, token));
                default:
                    try { return Ids(await SendAsync(p, HttpMethod.Get, $"{AiProviders.NormalizeBaseUrl(cfg.BaseUrl)}/models", cfg.ApiKey, null, token)); }
                    catch (AiException ex) when (ex.Status is 404 or 405) { return []; } // serviço sem lista: o nome é digitado
            }
        }, ct);
    }

    // ── Claude (SDK oficial) ──────────────────────────────────────────────────

    private AnthropicClient Claude(AiProviderConfig cfg) => new()
    {
        ApiKey = cfg.ApiKey.Trim(),
        // Fixos: variáveis de ambiente da máquina não podem desviar a chave nem trocar a credencial.
        AuthToken = null,
        BaseUrl = "https://api.anthropic.com",
        HttpClient = _http,
        MaxRetries = 1,
        Timeout = Timeout,
    };

    private async Task<string> AskClaudeAsync(AiProviderConfig cfg, string model, string system, string prompt, CancellationToken ct)
    {
        var request = new MessageCreateParams
        {
            Model = model,
            MaxTokens = MaxOutputTokens,
            System = system,
            Messages = [new BetaUserMessageParam { Content = prompt }],
        };
        if (FallbackModels.Contains(model))
            request = request with { Betas = ["server-side-fallback-2026-07-01"], Fallbacks = new Default() };

        var response = await Claude(cfg).Beta.Messages.Create(request, ct);
        if (response.StopReason?.Raw() == "refusal")
            throw new AiException("O Claude recusou responder a este conteúdo.");
        return string.Concat(response.Content.Select(b => b.Value).OfType<BetaTextBlock>().Select(t => t.Text));
    }

    // ── HTTP ──────────────────────────────────────────────────────────────────

    private async Task<string> SendAsync(AiProvider p, HttpMethod method, string url, string key, object? body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, url);
        key = key.Trim();
        // Sempre no header: na URL a chave iria parar em logs e proxies.
        if (p.Id == AiProviders.Gemini) req.Headers.Add("x-goog-api-key", key);
        else if (key.Length > 0) req.Headers.Authorization = new("Bearer", key);
        if (body is not null) req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

        using var resp = await _http.SendAsync(req, ct);
        var text = await resp.Content.ReadAsStringAsync(ct);
        return resp.IsSuccessStatusCode ? text : throw HttpError(p, (int)resp.StatusCode, text);
    }

    /// <summary>Valida a chave, aplica o tempo limite e traduz qualquer falha para AiException.</summary>
    private async Task<T> GuardAsync<T>(AiProvider p, AiProviderConfig cfg, Func<CancellationToken, Task<T>> call, CancellationToken ct)
    {
        var key = cfg.ApiKey.Trim();
        if (key.Length == 0 && p.Id != AiProviders.Custom)
            throw new AiException($"Falta a chave de {p.Name}. Cole a chave em Configurações > Inteligência artificial.");
        if (key.Any(c => c is <= ' ' or > '~'))
            throw new AiException("A chave tem espaços ou caracteres inválidos. Copie e cole de novo, sem texto em volta.");

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(Timeout);
        try { return await call(cts.Token); }
        catch (AiException) { throw; }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException ex) { throw new AiException($"{p.Name} não respondeu em {Timeout.TotalSeconds:0} segundos. Tente de novo ou escolha um modelo mais rápido.", ex); }
        catch (AnthropicApiException ex) { throw HttpError(p, (int)ex.StatusCode, ex.Message); }
        catch (Exception ex) when (ex is AnthropicIOException or HttpRequestException or System.IO.IOException)
        {
            throw new AiException(p.Id == AiProviders.Custom && Uri.TryCreate(cfg.BaseUrl, UriKind.Absolute, out var u) && u.IsLoopback
                ? $"Nada respondeu em {cfg.BaseUrl}. Confira se o programa (por exemplo, o Ollama) está aberto."
                : $"Sem conexão com {p.Name}. Verifique a internet, a VPN ou o proxy da empresa.", ex);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or AnthropicException)
        {
            throw new AiException($"{p.Name} devolveu uma resposta que o app não entendeu. Confira o endereço e o modelo.", ex);
        }
    }

    public static AiException HttpError(AiProvider p, int status, string body)
    {
        bool Has(params string[] terms) => terms.Any(t => body.Contains(t, StringComparison.OrdinalIgnoreCase));

        // Nos erros de chave o texto do provedor fica de fora: alguns repetem parte dela.
        var message = status switch
        {
            401 => $"{p.Name} recusou a chave. Confira se ela foi copiada inteira e se ainda está ativa.",
            400 when Has("API_KEY_INVALID", "API key not valid") => $"{p.Name} recusou a chave. Confira se ela foi copiada inteira e se ainda está ativa.",
            402 => $"A conta em {p.Name} está sem crédito. Adicione saldo no site do provedor.",
            400 or 429 when Has("insufficient_quota", "credit balance", "billing") => $"A conta em {p.Name} está sem crédito ou sem forma de pagamento. Resolva no site do provedor.",
            429 => $"Limite de uso de {p.Name} atingido. Aguarde um minuto e tente de novo.",
            403 => $"A chave de {p.Name} não tem permissão para isso. Confira as permissões da chave, o projeto e se o serviço está liberado no seu país.",
            404 => $"Modelo ou endereço não encontrado em {p.Name}. Escolha outro modelo na lista.",
            413 => "O texto é grande demais para este modelo. Envie um trecho menor.",
            >= 500 => $"{p.Name} está instável agora (erro {status}). Tente de novo em alguns minutos.",
            _ => $"{p.Name} não aceitou o pedido (erro {status}). {Detail(body)}".TrimEnd(),
        };
        return new AiException(message) { Status = status };
    }

    /// <summary>error.message do JSON de erro (formato comum a OpenAI, Google e compatíveis), curto.</summary>
    private static string Detail(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("error", out var e))
            {
                var msg = e.ValueKind == JsonValueKind.String ? e.GetString()
                    : e.ValueKind == JsonValueKind.Object && e.TryGetProperty("message", out var m) ? m.ToString() : null;
                if (msg is { Length: > 0 }) return msg.Length > 200 ? msg[..200] + "..." : msg;
            }
        }
        catch (JsonException) { }
        return "";
    }

    // ── Leitura das respostas ─────────────────────────────────────────────────

    private static string OpenAiText(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var sb = new StringBuilder();
        foreach (var item in doc.RootElement.GetProperty("output").EnumerateArray())
        {
            if (!item.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array) continue; // raciocínio
            foreach (var part in content.EnumerateArray())
                if (part.GetProperty("type").GetString() == "output_text") sb.Append(part.GetProperty("text").GetString());
        }
        return sb.ToString();
    }

    private static string GeminiText(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("candidates", out var candidates) || candidates.GetArrayLength() == 0)
            throw new AiException("O Gemini bloqueou este conteúdo.");
        var sb = new StringBuilder();
        if (candidates[0].TryGetProperty("content", out var content) && content.TryGetProperty("parts", out var parts))
            foreach (var part in parts.EnumerateArray())
                if (part.TryGetProperty("text", out var t) && !(part.TryGetProperty("thought", out var th) && th.ValueKind == JsonValueKind.True))
                    sb.Append(t.GetString());
        return sb.ToString();
    }

    private static string ChatText(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var choices = doc.RootElement.GetProperty("choices");
        if (choices.GetArrayLength() == 0) return "";
        var content = choices[0].GetProperty("message").GetProperty("content");
        return content.ValueKind == JsonValueKind.String ? content.GetString() ?? "" : "";
    }

    private static List<string> Ids(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("data").EnumerateArray()
            .Select(m => m.GetProperty("id").GetString() ?? "").Where(id => id.Length > 0)
            .OrderByDescending(id => id, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static readonly string[] NotText =
        ["image", "audio", "realtime", "live", "transcribe", "tts", "whisper", "search", "instruct", "embedding", "cyber", "robotics", "computer-use"];

    private static bool IsOpenAiTextModel(string id) =>
        (id.StartsWith("gpt-") || id.StartsWith("chatgpt-") || (id.Length > 1 && id[0] == 'o' && char.IsDigit(id[1]))) && !NotText.Any(id.Contains);

    private static List<string> GeminiModels(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("models", out var models)) return [];
        return models.EnumerateArray()
            .Where(m => m.TryGetProperty("supportedGenerationMethods", out var g) && g.EnumerateArray().Any(x => x.GetString() == "generateContent"))
            .Select(m => (m.GetProperty("name").GetString() ?? "").Replace("models/", ""))
            .Where(id => id.StartsWith("gemini-") && !NotText.Any(id.Contains) && !id.Contains("nano-banana"))
            .OrderByDescending(id => id, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
