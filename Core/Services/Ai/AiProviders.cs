namespace D365Assistant.Core.Services.Ai;

/// <summary>O que a tela de Configurações precisa saber de cada provedor de IA.</summary>
public sealed record AiProvider(string Id, string Name, string DefaultModel, string KeyUrl, string Hint);

/// <summary>Serviço compatível com a API da OpenAI (provedor "Outra").</summary>
public sealed record AiPreset(string Name, string BaseUrl);

public static class AiProviders
{
    public const string Anthropic = "Anthropic";
    public const string OpenAi = "OpenAI";
    public const string Gemini = "Gemini";
    public const string Custom = "Custom";

    public static readonly IReadOnlyList<AiProvider> All =
    [
        new(Anthropic, "Claude (Anthropic)", "claude-opus-5-5", "https://platform.claude.com/settings/keys",
            "A chave da API é criada no Claude Console e cobrada por uso; a conta é separada da do claude.ai."),
        new(OpenAi, "ChatGPT (OpenAI)", "gpt-6.2-sol", "https://platform.openai.com/api-keys",
            "A chave é criada na plataforma da OpenAI e cobrada por uso. A assinatura do ChatGPT não inclui a API."),
        new(Gemini, "Gemini (Google)", "gemini-flash-latest", "https://aistudio.google.com/apikey",
            "A chave é criada no Google AI Studio com uma conta Google."),
        new(Custom, "Outra", "", "",
            "Qualquer serviço compatível com a API da OpenAI: Azure OpenAI, OpenRouter, Groq, Mistral, DeepSeek ou um modelo local no Ollama."),
    ];

    public static readonly IReadOnlyList<AiPreset> Presets =
    [
        new("Ollama (neste computador)", "http://localhost:11434/v1"),
        new("Azure OpenAI", "https://SEU-RECURSO.openai.azure.com/openai/v1"),
        new("OpenRouter", "https://openrouter.ai/api/v1"),
        new("Groq", "https://api.groq.com/openai/v1"),
        new("Mistral", "https://api.mistral.ai/v1"),
        new("DeepSeek", "https://api.deepseek.com/v1"),
    ];

    /// <summary>Provedor pelo Id; desconhecido (arquivo editado à mão) vira Gemini, o original.</summary>
    public static AiProvider Get(string? id) =>
        All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) ?? All.First(p => p.Id == Gemini);

    /// <summary>
    /// Confere o endereço do provedor "Outra" e devolve sem barra final nem /chat/completions.
    /// http só é aceito neste computador: fora dele a chave viajaria sem criptografia.
    /// </summary>
    public static string NormalizeBaseUrl(string? text)
    {
        var url = (text ?? "").Trim().TrimEnd('/');
        if (url.Length == 0) throw new AiException("Informe o endereço do serviço de IA.");
        if (url.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)) url = url[..^"/chat/completions".Length];
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != "https" && uri.Scheme != "http"))
            throw new AiException("O endereço precisa começar com https://, por exemplo https://openrouter.ai/api/v1.");
        if (uri.Scheme == "http" && !uri.IsLoopback)
            throw new AiException("Use https://. Endereço http:// só é aceito para um serviço neste computador (localhost).");
        if (url.Contains("SEU-RECURSO", StringComparison.OrdinalIgnoreCase))
            throw new AiException("Troque SEU-RECURSO pelo nome do seu recurso no Azure.");
        return url;
    }
}

/// <summary>Falha ao falar com a IA. A mensagem já está pronta para mostrar ao usuário e nunca contém a chave.</summary>
public sealed class AiException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>Status HTTP, quando houve resposta do provedor.</summary>
    public int? Status { get; init; }
}
