// =============================================================================
//  ExternalAuthService.cs — Autenticação MSAL para qualquer ambiente D365
// =============================================================================
// Client ID público da Microsoft para Dynamics/Power Platform
// (mesmo usado pelo Power Platform CLI, Power Apps, etc.)
// Padrão: login interativo no navegador (como o XrmToolBox), sem registrar app
// no tenant do cliente. O Device Code costuma ser bloqueado por Acesso
// Condicional, então só é usado quando escolhido na aba Conexões do Cofre.
// Se o Cofre estiver desbloqueado e houver conexão salva para a URL, ela manda.
// =============================================================================

using D365Assistant.Core.Models.Vault;
using Microsoft.Identity.Client;
using Serilog;
using System.Security.Cryptography.X509Certificates;
using System.Net.Http;

namespace D365Assistant.Core.Services;

public sealed class ExternalAuthService(VaultService? vault = null) : IExternalAuthService
{

    // ── Cache de tokens por URL de ambiente ───────────────────────────────────
    // Chave: environmentUrl normalizado (lowercase, sem trailing slash)
    private readonly Dictionary<string, AuthenticationResult> _cache = new();
    private readonly SemaphoreSlim _lock = new(1, 1);

    /// <summary>Cliente público do Azure PowerShell, pré-autorizado para as APIs do Power Platform.</summary>
    private const string AdminAppId = "1950a258-227b-4e31-a9cf-717495945fc2";

    public event EventHandler<DeviceCodeEventArgs>? DeviceCodeRequired;

    // ══════════════════════════════════════════════════════════════════════════
    //  PUBLIC API
    // ══════════════════════════════════════════════════════════════════════════

    public async Task<Dictionary<string, string>> GetHeadersAsync(
        string environmentUrl,
        CancellationToken ct = default)
    {
        var token = await AcquireTokenAsync(environmentUrl, ct);
        return BuildHeaders(token);
    }

    public async Task<Dictionary<string, string>> GetResourceHeadersAsync(
        string environmentUrl, string scope, CancellationToken ct = default)
    {
        var token = await AcquireTokenAsync(environmentUrl, ct, scope: scope);
        return new() { ["Authorization"] = $"Bearer {token.AccessToken}", ["Accept"] = "application/json" };
    }

    public async Task<Dictionary<string, string>> GetHeadersAsync(
        VaultConnection connection, CancellationToken ct = default)
    {
        var token = await AcquireTokenAsync(connection.Url, ct, connection);
        return BuildHeaders(token);
    }

    public void InvalidateCache(string environmentUrl)
    {
        var key = NormalizeUrl(environmentUrl);
        lock (_cache)
        {
            foreach (var k in _cache.Keys.Where(k => k.StartsWith(key + "|", StringComparison.Ordinal)).ToList())
                _cache.Remove(k);
        }
        Log.Information("[ExternalAuth] Cache invalidado para {Url}", key);
    }

    public void InvalidateAll()
    {
        lock (_cache) { _cache.Clear(); }
        Log.Information("[ExternalAuth] Todos os caches de token removidos.");
    }

    // ══════════════════════════════════════════════════════════════════════════
    //  TOKEN ACQUISITION
    // ══════════════════════════════════════════════════════════════════════════

    private async Task<AuthenticationResult> AcquireTokenAsync(
        string environmentUrl, CancellationToken ct, VaultConnection? explicitConn = null, string? scope = null)
    {
        var key = NormalizeUrl(environmentUrl);

        await _lock.WaitAsync(ct);
        try
        {
            // 0. Conexão salva no Cofre para esta URL (ou o padrão: OAuth interativo)
            var conn = explicitConn ?? vault?.FindConnectionByUrl(key) ?? new VaultConnection { Url = key };
            if (conn.AuthType == ConnectionAuth.ConnectionString)
                conn = ConnectionAuth.FromConnectionString(conn) with { Url = key };
            var isApp = conn.AuthType is ConnectionAuth.ClientSecret or ConnectionAuth.Certificate;
            // Outro recurso (APIs de admin) com usuário: o app do Dataverse não tem consentimento
            // para elas; o cliente público do Azure PowerShell tem (é o que o módulo de admin usa).
            var appId = scope is not null && !isApp ? AdminAppId
                : string.IsNullOrWhiteSpace(conn.AppId) ? ConnectionAuth.MicrosoftAppId : conn.AppId.Trim();

            // 1. Cache hit — token ainda válido (>5 min restantes) e da mesma conexão
            var cacheKey = $"{key}|{conn.Id}|{conn.AuthType}|{appId}|{scope}";
            if (_cache.TryGetValue(cacheKey, out var cached)
                && cached.ExpiresOn > DateTimeOffset.UtcNow.AddMinutes(5))
            {
                Log.Debug("[ExternalAuth] Token em cache para {Url}", key);
                return cached;
            }

            // 2. Descobre o tenant dono do ambiente. Com autoridade "common", uma conta do
            //    tenant A conseguiria um token emitido por A para o ambiente B (que responde 401);
            //    pedindo o token no tenant certo, contas convidadas também funcionam.
            var tenantId = string.IsNullOrWhiteSpace(conn.TenantId) ? await GetTenantIdAsync(key, ct) : conn.TenantId.Trim();
            var scopes = scope is null ? BuildScopes(environmentUrl) : [scope];

            // 3. App (client secret / certificado): sem usuário
            if (isApp)
            {
                var appResult = await AcquireForAppAsync(conn, appId, tenantId, scopes, ct);
                _cache[cacheKey] = appResult;
                return appResult;
            }

            // 4. Usuário: tenta silent com cada conta em cache (cache persistente com DPAPI)
            var pca = await GetPublicClientAsync(appId, conn.RedirectUri);
            foreach (var account in await pca.GetAccountsAsync())
            {
                if (!string.IsNullOrWhiteSpace(conn.Username)
                    && !string.Equals(account.Username, conn.Username.Trim(), StringComparison.OrdinalIgnoreCase))
                    continue;
                try
                {
                    var builder = pca.AcquireTokenSilent(scopes, account);
                    if (tenantId is not null) builder = builder.WithTenantId(tenantId);
                    var silent = await builder.ExecuteAsync(ct);
                    _cache[cacheKey] = silent;
                    Log.Debug("[ExternalAuth] Token silent para {Url}", key);
                    return silent;
                }
                catch (MsalServiceException)
                {
                    // conta sem acesso/sem token para este ambiente — tenta a próxima
                }
            }

            // 5. Login: Device Code só se escolhido; o padrão é o navegador (como o XrmToolBox)
            var result = conn.AuthType == ConnectionAuth.DeviceCode
                ? await AcquireViaDeviceCodeAsync(pca, scopes, environmentUrl, tenantId, ct)
                : await AcquireInteractiveAsync(pca, scopes, tenantId, conn.Username, ct);
            _cache[cacheKey] = result;
            return result;
        }
        finally
        {
            _lock.Release();
        }
    }

    private static async Task<AuthenticationResult> AcquireInteractiveAsync(
        IPublicClientApplication pca, string[] scopes, string? tenantId, string loginHint, CancellationToken ct)
    {
        Log.Information("[ExternalAuth] Abrindo o navegador para login interativo");
        var builder = pca.AcquireTokenInteractive(scopes)
            .WithUseEmbeddedWebView(false)
            .WithPrompt(Prompt.SelectAccount);
        if (!string.IsNullOrWhiteSpace(loginHint)) builder = builder.WithLoginHint(loginHint.Trim());
        if (tenantId is not null) builder = builder.WithTenantId(tenantId);
        // shortcut: sem limite de tempo próprio; se o navegador for fechado, o login fica pendente até cancelar.
        return await builder.ExecuteAsync(ct);
    }

    private static async Task<AuthenticationResult> AcquireForAppAsync(
        VaultConnection conn, string appId, string? tenantId, string[] scopes, CancellationToken ct)
    {
        if (tenantId is null)
            throw new InvalidOperationException("Não foi possível descobrir o tenant do ambiente. Preencha o Tenant ID na conexão.");
        if (string.IsNullOrWhiteSpace(conn.Secret))
            throw new InvalidOperationException(conn.AuthType == ConnectionAuth.Certificate
                ? "Conexão sem thumbprint do certificado." : "Conexão sem client secret.");

        var builder = ConfidentialClientApplicationBuilder.Create(appId)
            .WithAuthority($"https://login.microsoftonline.com/{tenantId}");
        builder = conn.AuthType == ConnectionAuth.Certificate
            ? builder.WithCertificate(FindCertificate(conn.Secret))
            : builder.WithClientSecret(conn.Secret.Trim());

        var result = await builder.Build().AcquireTokenForClient(scopes).ExecuteAsync(ct);
        Log.Information("[ExternalAuth] Token de aplicação ({Type}) obtido para {Url}", conn.AuthType, conn.Url);
        return result;
    }

    /// <summary>Procura o certificado pelo thumbprint em Usuário\Pessoal e depois em Máquina\Pessoal.</summary>
    private static X509Certificate2 FindCertificate(string thumbprint)
    {
        var tp = thumbprint.Replace(" ", "").Trim().ToUpperInvariant();
        foreach (var location in new[] { StoreLocation.CurrentUser, StoreLocation.LocalMachine })
        {
            using var store = new X509Store(StoreName.My, location);
            store.Open(OpenFlags.ReadOnly);
            var found = store.Certificates.Find(X509FindType.FindByThumbprint, tp, validOnly: false);
            if (found.Count > 0) return found[0];
        }
        throw new InvalidOperationException($"Certificado {tp} não encontrado no repositório Pessoal do Windows.");
    }

    private async Task<AuthenticationResult> AcquireViaDeviceCodeAsync(
        IPublicClientApplication pca,
        string[] scopes,
        string environmentUrl,
        string? tenantId,
        CancellationToken ct)
    {

        var builder = pca.AcquireTokenWithDeviceCode(scopes, deviceCode =>
        {
            Log.Information("[ExternalAuth] Device Code para {Url}: {Code} → {Url2}",
                environmentUrl, deviceCode.UserCode, deviceCode.VerificationUrl);

            // Notifica a UI para abrir o browser
            DeviceCodeRequired?.Invoke(this, new DeviceCodeEventArgs(
                deviceCode.UserCode,
                deviceCode.VerificationUrl,
                deviceCode.Message));

            // Tenta abrir o browser automaticamente
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                    deviceCode.VerificationUrl)
                { UseShellExecute = true });
            }
            catch { /* ignora — usuário abre manualmente */ }

            return Task.CompletedTask;
        });
        if (tenantId is not null) builder = builder.WithTenantId(tenantId);
        var result = await builder.ExecuteAsync(ct);

        Log.Information("[ExternalAuth] Token obtido via Device Code para {Url}", environmentUrl);
        return result;
    }

    // ══════════════════════════════════════════════════════════════════════════
    //  HELPERS
    // ══════════════════════════════════════════════════════════════════════════

    // ── Descoberta do tenant do ambiente ──────────────────────────────────────
    //  Um GET sem token na Web API responde 401 com
    //  WWW-Authenticate: Bearer authorization_uri=https://login.microsoftonline.com/{tenant}/oauth2/authorize
    private static readonly HttpClient Discovery = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly Dictionary<string, string?> _tenants = new();

    private async Task<string?> GetTenantIdAsync(string envKey, CancellationToken ct)
    {
        if (_tenants.TryGetValue(envKey, out var known)) return known;

        string? tenant = null;
        try
        {
            using var resp = await Discovery.GetAsync($"{envKey}/api/data/v9.2/", ct);
            foreach (var header in resp.Headers.WwwAuthenticate)
            {
                tenant = ParseTenantId(header.Parameter);
                if (tenant is not null) break;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            Log.Debug("[ExternalAuth] Não foi possível descobrir o tenant de {Url}: {Error}", envKey, ex.Message);
        }

        _tenants[envKey] = tenant;
        return tenant;
    }

    /// <summary>Extrai o tenant (GUID) do authorization_uri do header WWW-Authenticate.</summary>
    public static string? ParseTenantId(string? wwwAuthenticateParameter)
    {
        if (string.IsNullOrEmpty(wwwAuthenticateParameter)) return null;
        var m = System.Text.RegularExpressions.Regex.Match(
            wwwAuthenticateParameter,
            @"authorization_uri=""?https://[^/""]+/([0-9a-fA-F-]{36})/",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : null;
    }

    // Um cliente MSAL por App ID + redirect; todos no mesmo cache em disco (DPAPI).
    private readonly Dictionary<string, IPublicClientApplication> _pcas = new();

    private async Task<IPublicClientApplication> GetPublicClientAsync(string appId, string redirectUri)
    {
        // O navegador do sistema só aceita loopback (o app:// do XrmToolBox é do navegador embutido)
        var redirect = redirectUri.StartsWith("http://localhost", StringComparison.OrdinalIgnoreCase)
            ? redirectUri : ConnectionAuth.DefaultRedirectUri;
        var pcaKey = $"{appId}|{redirect}".ToLowerInvariant();
        if (_pcas.TryGetValue(pcaKey, out var existing)) return existing;

        // "common" aceita qualquer tenant (pessoal ou corporativo)
        var pca = PublicClientApplicationBuilder
            .Create(appId)
            .WithAuthority("https://login.microsoftonline.com/common")
            .WithRedirectUri(redirect)
            .Build();

        await D365Assistant.Core.Services.Settings.MsalTokenCache.RegisterAsync(
            pca.UserTokenCache, D365Assistant.Core.Services.Settings.AppPaths.ExternalTokenCacheFile);
        return _pcas[pcaKey] = pca;
    }

    /// <summary>
    /// O scope para Dynamics é sempre {environmentUrl}/.default
    /// Ex: https://org.crm.dynamics.com/.default
    /// </summary>
    private static string[] BuildScopes(string environmentUrl)
    {
        var baseUrl = NormalizeUrl(environmentUrl);
        return [$"{baseUrl}/.default"];
    }

    private static Dictionary<string, string> BuildHeaders(AuthenticationResult token) =>
        new()
        {
            ["Authorization"] = $"Bearer {token.AccessToken}",
            ["OData-MaxVersion"] = "4.0",
            ["OData-Version"] = "4.0",
            ["Accept"] = "application/json",
        };

    private static string NormalizeUrl(string url) =>
        url.TrimEnd('/').ToLowerInvariant();
}