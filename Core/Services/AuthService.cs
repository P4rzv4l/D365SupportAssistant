using D365Assistant.Core.Models.Config;
using D365Assistant.Core.Services.Settings;
using Microsoft.Identity.Client;
using Serilog;
using System.IO;

namespace D365Assistant.Core.Services;

public interface IAuthService
{
    Task<string> GetAccessTokenAsync(CancellationToken ct = default);
    Task<Dictionary<string, string>> GetHeadersAsync(CancellationToken ct = default);
    void InvalidateCache();
    /// <summary>Volta a permitir a janela de login depois de uma falha (a pessoa pediu para atualizar).</summary>
    void AllowLogin();
    event EventHandler<DeviceCodeEventArgs>? DeviceCodeRequired;
}

public class DeviceCodeEventArgs(string userCode, string verificationUrl, string message) : EventArgs
{
    public string UserCode { get; } = userCode;
    public string VerificationUrl { get; } = verificationUrl;
    public string Message { get; } = message;
}

/// <summary>
/// Autenticação do monitor de chamados (tenant/CRM configurados em Configurações).
/// Login no navegador ou por código (AzureAd.AuthMode); o cache de tokens fica em disco cifrado com DPAPI.
/// </summary>
public class AuthService : IAuthService
{
    private readonly AppSettings _settings;
    private AuthenticationResult? _cached;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private IPublicClientApplication? _publicApp;

    public event EventHandler<DeviceCodeEventArgs>? DeviceCodeRequired;

    public AuthService(AppSettings settings)
    {
        _settings = settings;
        Directory.CreateDirectory(AppPaths.DataDir);
    }

    // ── Token ──────────────────────────────────────────────────────────────────

    public async Task<string> GetAccessTokenAsync(CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            if (IsTokenValid())
            {
                Log.Debug("Token reutilizado do cache (expira {ExpiresOn})", _cached!.ExpiresOn);
                return _cached!.AccessToken;
            }

            if (!_settings.Dataverse.IsConfigured)
                throw new InvalidOperationException(
                    "CRM de chamados não configurado. Preencha a URL do Dataverse em Configurações.");

            var result = await AcquireAsync([_settings.Dataverse.Scope], ct);
            _cached = result;
            Log.Information("Token obtido | expira {ExpiresOn:HH:mm:ss}", result.ExpiresOn);
            return result.AccessToken;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<Dictionary<string, string>> GetHeadersAsync(CancellationToken ct = default)
    {
        var token = await GetAccessTokenAsync(ct);
        return new Dictionary<string, string>
        {
            ["Authorization"] = $"Bearer {token}",
            ["Accept"] = "application/json",
            ["OData-MaxVersion"] = "4.0",
            ["OData-Version"] = "4.0",
            ["Prefer"] = "odata.include-annotations=*",
        };
    }

    public void InvalidateCache()
    {
        _cached = null;
        Log.Information("Cache de token invalidado.");
    }

    private bool IsTokenValid() =>
        _cached is not null &&
        _cached.ExpiresOn > DateTimeOffset.UtcNow.AddMinutes(5);

    // ── Login ──────────────────────────────────────────────────────────────────

    // Depois de um login que não deu certo, o monitoramento não abre o navegador a cada ciclo.
    private bool _loginFailed;

    public void AllowLogin() => _loginFailed = false;

    /// <summary>Esquece a conta conectada; o próximo acesso pede login.</summary>
    public async Task SignOutAsync()
    {
        var app = await GetPublicAppAsync();
        foreach (var account in await app.GetAccountsAsync()) await app.RemoveAsync(account);
        _cached = null;
    }

    private async Task<AuthenticationResult> AcquireAsync(
        string[] scopes, CancellationToken ct)
    {
        try
        {
            var app = await GetPublicAppAsync();
            if (await MsalSession.TrySilentAsync(app, scopes, ct) is { } silent)
            {
                _loginFailed = false;
                return silent;
            }
            if (_loginFailed)
                throw new LoginException("O login do ambiente expirou. Clique em Atualizar, ou em Entrar e testar nas Configurações, para entrar de novo.");

            Log.Information("Nenhuma conta válida para o ambiente: pedindo login.");
            _loginFailed = true; // só volta a false se o login abaixo der certo
            var result = _settings.AzureAd.AuthMode == AzureAdConfig.DeviceFlow
                ? await app.AcquireTokenWithDeviceCode(scopes, dcResult =>
                {
                    // A UI (MainWindow) abre o navegador e mostra o código.
                    DeviceCodeRequired?.Invoke(this, new DeviceCodeEventArgs(
                        dcResult.UserCode, dcResult.VerificationUrl, dcResult.Message));
                    Log.Information("Device Flow iniciado | URL={Url}", dcResult.VerificationUrl);
                    return Task.CompletedTask;
                }).ExecuteAsync(ct)
                : await MsalSession.BrowserAsync(app, scopes, ct);
            _loginFailed = false;
            await MsalSession.KeepOnlyAsync(app, result.Account);
            return result;
        }
        catch (MsalException ex) { throw new LoginException(LoginErrors.Describe(ex), ex); }
    }

    private async Task<IPublicClientApplication> GetPublicAppAsync()
    {
        if (_publicApp is not null) return _publicApp;

        var (clientId, tenant) = (_settings.AzureAd.ClientId.Trim(), _settings.AzureAd.TenantId.Trim());
        var app = PublicClientApplicationBuilder
            .Create(clientId.Length == 0 ? Models.Vault.ConnectionAuth.MicrosoftAppId : clientId)
            .WithAuthority($"https://{_settings.Dataverse.LoginHost}/{(tenant.Length == 0 ? "organizations" : tenant)}")
            .WithRedirectUri(Models.Vault.ConnectionAuth.DefaultRedirectUri)
            .Build();

        await MsalTokenCache.RegisterAsync(app.UserTokenCache, AppPaths.TokenCacheFile);
        return _publicApp = app;
    }
}
