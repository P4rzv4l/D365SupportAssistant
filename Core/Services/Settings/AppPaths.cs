using System.IO;

namespace D365Assistant.Core.Services.Settings;

/// <summary>
/// Caminhos de dados do usuário. Tudo fica em %LOCALAPPDATA%\D365SupportAssistant
/// (no MSIX essa pasta é virtualizada por pacote, então continua gravável).
/// </summary>
public static class AppPaths
{
    public static string DataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "D365SupportAssistant");

    /// <summary>Configurações do usuário (sobrepõe o appsettings.json da instalação).</summary>
    public static string UserSettingsFile => Path.Combine(DataDir, "appsettings.user.json");

    /// <summary>Cache MSAL do monitor de chamados (cifrado com DPAPI).</summary>
    public static string TokenCacheFile => Path.Combine(DataDir, "msal_tokens.bin");

    /// <summary>Cache MSAL das ferramentas (ambientes de clientes, cifrado com DPAPI).</summary>
    public static string ExternalTokenCacheFile => Path.Combine(DataDir, "msal_tokens_external.bin");

    /// <summary>Cache MSAL da conta que envia mensagens no Teams (cifrado com DPAPI).</summary>
    public static string TeamsTokenCacheFile => Path.Combine(DataDir, "msal_tokens_teams.bin");

    /// <summary>Cache antigo em texto puro, apagado na inicialização.</summary>
    public static string LegacyTokenCacheFile => Path.Combine(DataDir, ".token_cache.json");
}
