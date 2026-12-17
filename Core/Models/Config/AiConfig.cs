namespace D365Assistant.Core.Models.Config;

public class AiConfig
{
    /// <summary>Analisar sozinho os alertas mais críticos a cada ciclo do monitoramento.</summary>
    public bool Enabled { get; set; }

    /// <summary>Id do provedor em uso (AiProviders). Os outros ficam guardados em Providers.</summary>
    public string Provider { get; set; } = "Gemini";

    public Dictionary<string, AiProviderConfig> Providers { get; set; } = [];

    // Formato até a 1.8, quando só havia Gemini. O SettingsStore move para Providers ao carregar.
    public string GeminiApiKey { get; set; } = "";
    public string GeminiModel { get; set; } = "";

    /// <summary>Configuração do provedor em uso (vazia se nunca foi preenchida).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public AiProviderConfig Current => Providers.TryGetValue(Provider, out var c) ? c : new();

    /// <summary>Há o suficiente para chamar a IA? O provedor "Custom" pode não ter chave (modelo local).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsConnected => Provider == "Custom"
        ? !string.IsNullOrWhiteSpace(Current.BaseUrl) && !string.IsNullOrWhiteSpace(Current.Model)
        : !string.IsNullOrWhiteSpace(Current.ApiKey);
}

public class AiProviderConfig
{
    public string ApiKey { get; set; } = "";
    public string Model { get; set; } = "";
    /// <summary>Só para o provedor "Custom" (compatível com OpenAI).</summary>
    public string BaseUrl { get; set; } = "";
}
