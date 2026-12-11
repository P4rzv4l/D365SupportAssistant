namespace D365Assistant.Core.Models.Vault;

public record VaultClient
{
    public int Id { get; init; }
    public string Name { get; init; } = "";
    public string CrmUrl { get; init; } = "";
    public string Notes { get; init; } = "";
    public string Color { get; init; } = "#1A6CF5";
    public string CreatedAt { get; init; } = "";
    public string UpdatedAt { get; init; } = "";
}

public record VaultCredential
{
    public int Id { get; init; }
    public int ClientId { get; init; }
    public string Label { get; init; } = "";
    public string Username { get; init; } = "";
    public string Password { get; init; } = "";
    public string Extra { get; init; } = "";
    public string Notes { get; init; } = "";
    public string CreatedAt { get; init; } = "";
    public string UpdatedAt { get; init; } = "";
    public DateTime ExpiresAt { get; init; }
    public string Url { get; init; } = "";
}

public record VaultLink
{
    public int Id { get; init; }
    public int ClientId { get; init; }
    public string EnvName { get; init; } = "";
    public string Url { get; init; } = "";
    public string Username { get; init; } = "";
    public string Password { get; init; } = "";
    public string Notes { get; init; } = "";
    public string CreatedAt { get; init; } = "";
}

/// <summary>Snippet ou nota do cliente (aba Snippets do Cofre). Content vai cifrado.</summary>
public record VaultSnippet
{
    public static readonly string[] Kinds = ["FetchXML", "JavaScript", "C#", "SQL", "PowerShell", "Nota"];

    public int Id { get; init; }
    public int ClientId { get; init; }
    public string EnvName { get; init; } = "Geral";
    public string Kind { get; init; } = "Nota";
    public string Title { get; init; } = "";
    public string Content { get; init; } = "";
    public string UpdatedAt { get; init; } = "";
}

public class VaultLockedException()
    : Exception("Vault bloqueado. Desbloqueie com a senha mestre.");

public class WrongPasswordException()
    : Exception("Senha mestre incorreta.");

/// <summary>
/// Conexão salva com um ambiente (como no XrmToolBox). Segredo cifrado no Cofre.
/// Secret guarda o client secret, o thumbprint do certificado ou a connection string,
/// conforme o AuthType.
/// </summary>
public record VaultConnection
{
    public int Id { get; init; }
    public int ClientId { get; init; }
    public string Name { get; init; } = "";
    public string EnvName { get; init; } = "DEV";
    public string Url { get; init; } = "";
    public string AuthType { get; init; } = ConnectionAuth.OAuth;
    public string AppId { get; init; } = ConnectionAuth.MicrosoftAppId;
    public string RedirectUri { get; init; } = ConnectionAuth.DefaultRedirectUri;
    public string TenantId { get; init; } = "";
    public string Username { get; init; } = "";
    public string Secret { get; init; } = "";
    public string Notes { get; init; } = "";
    public string LastUsedAt { get; init; } = "";
}

public static class ConnectionAuth
{
    public const string OAuth = "OAuth";
    public const string ClientSecret = "ClientSecret";
    public const string Certificate = "Certificate";
    public const string DeviceCode = "DeviceCode";
    public const string ConnectionString = "ConnectionString";

    public static readonly string[] All = [OAuth, ClientSecret, Certificate, DeviceCode, ConnectionString];

    /// <summary>App ID público da Microsoft para Dynamics (o mesmo do XrmToolBox e dos samples).</summary>
    public const string MicrosoftAppId = "51f81489-12ee-4a9e-aaae-a2591f45987d";

    /// <summary>
    /// O navegador do sistema só aceita loopback. O app:// do XrmToolBox exige o navegador
    /// embutido, então é trocado por este (que o App ID da Microsoft também aceita).
    /// </summary>
    public const string DefaultRedirectUri = "http://localhost";

    public static string Label(string authType) => authType switch
    {
        OAuth => "OAuth interativo",
        ClientSecret => "Client secret",
        Certificate => "Certificado",
        DeviceCode => "Device code",
        ConnectionString => "Connection string",
        _ => authType,
    };

    /// <summary>
    /// Converte uma connection string do Dataverse (formato do XrmToolBox / ServiceClient)
    /// numa conexão equivalente. Ex.: AuthType=ClientSecret;Url=...;ClientId=...;ClientSecret=...
    /// </summary>
    public static VaultConnection FromConnectionString(VaultConnection baseConn)
    {
        var b = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = baseConn.Secret };
        string Get(params string[] keys)
        {
            foreach (var k in keys)
                if (b.TryGetValue(k, out var v) && v is not null && v.ToString() is { Length: > 0 } s) return s;
            return "";
        }

        var type = Get("AuthType", "AuthenticationType").ToLowerInvariant() switch
        {
            "clientsecret" => ClientSecret,
            "certificate" => Certificate,
            _ => OAuth, // OAuth, Office365 (descontinuado) e vazio viram interativo
        };
        var redirect = Get("RedirectUri", "ReplyUrl");
        if (!redirect.StartsWith("http://localhost", StringComparison.OrdinalIgnoreCase)) redirect = DefaultRedirectUri;

        return baseConn with
        {
            AuthType = type,
            Url = Get("Url", "ServiceUri", "Service Uri", "Server") is { Length: > 0 } u ? u : baseConn.Url,
            AppId = Get("ClientId", "AppId", "ApplicationId") is { Length: > 0 } a ? a : MicrosoftAppId,
            RedirectUri = redirect,
            TenantId = Get("TenantId", "Tenant"),
            Username = Get("Username", "UserName", "User Name", "UserId"),
            Secret = type switch
            {
                ClientSecret => Get("ClientSecret", "Secret"),
                Certificate => Get("Thumbprint", "CertThumbprint"),
                _ => "",
            },
        };
    }
}
