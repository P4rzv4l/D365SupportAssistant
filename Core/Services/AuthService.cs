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
/// Usa Device Code Flow; o cache de tokens fica em disco cifrado com DPAPI.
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

            var result = await AcquireDeviceFlowAsync([_settings.Dataverse.Scope], ct);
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

    // ── Device Flow ────────────────────────────────────────────────────────────

    private async Task<AuthenticationResult> AcquireDeviceFlowAsync(
        string[] scopes, CancellationToken ct)
    {
        var app = await GetPublicAppAsync();
        var account = (await app.GetAccountsAsync()).FirstOrDefault();

        if (account is not null)
        {
            try
            {
                var silent = await app.AcquireTokenSilent(scopes, account).ExecuteAsync(ct);
                Log.Debug("Token restaurado do cache em disco.");
                return silent;
            }
            catch (MsalUiRequiredException)
            {
                Log.Information("Token expirado — iniciando Device Flow.");
            }
        }

        return await app
            .AcquireTokenWithDeviceCode(scopes, dcResult =>
            {
                // A UI (MainWindow) abre o navegador e mostra o código.
                DeviceCodeRequired?.Invoke(this, new DeviceCodeEventArgs(
                    dcResult.UserCode, dcResult.VerificationUrl, dcResult.Message));
                Log.Information("Device Flow iniciado | URL={Url}", dcResult.VerificationUrl);
                return Task.CompletedTask;
            })
            .ExecuteAsync(ct);
    }

    private async Task<IPublicClientApplication> GetPublicAppAsync()
    {
        if (_publicApp is not null) return _publicApp;

        var app = PublicClientApplicationBuilder
            .Create(_settings.AzureAd.ClientId)
            .WithAuthority("https://login.microsoftonline.com/organizations")
            .Build();

        await MsalTokenCache.RegisterAsync(app.UserTokenCache, AppPaths.TokenCacheFile);
        return _publicApp = app;
    }
}
