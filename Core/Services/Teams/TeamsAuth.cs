using D365Assistant.Core.Models.Config;
using D365Assistant.Core.Services.Settings;
using Microsoft.Identity.Client;

namespace D365Assistant.Core.Services.Teams;

/// <summary>Login no Microsoft Graph com a conta de quem usa o app, só para enviar mensagens no Teams.</summary>
public interface ITeamsAuth
{
    /// <summary>Token da conta conectada. Sem interactive, nunca abre o navegador: falha se precisar de login.</summary>
    Task<string> GetTokenAsync(NotifyConfig cfg, bool interactive, CancellationToken ct = default);
    Task SignOutAsync(NotifyConfig cfg);
}

public sealed class TeamsAuth : ITeamsAuth
{
    /// <summary>App público da Microsoft (Graph Command Line Tools), feito para pedir permissões do Graph sob demanda.</summary>
    private const string MicrosoftGraphAppId = "14d82eec-204b-4c2f-b7e8-296a70dab67e";

    private static readonly string[] Scopes =
        ["https://graph.microsoft.com/User.Read", "https://graph.microsoft.com/Chat.Create", "https://graph.microsoft.com/ChatMessage.Send"];

    private readonly Dictionary<string, IPublicClientApplication> _apps = [];
    private readonly SemaphoreSlim _lock = new(1, 1);

    public async Task<string> GetTokenAsync(NotifyConfig cfg, bool interactive, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var app = await GetAppAsync(cfg);
            if (await MsalSession.TrySilentAsync(app, Scopes, ct) is { } silent) return silent.AccessToken;
            if (!interactive)
                throw new TeamsException("A conexão com o Teams expirou ou ainda não foi feita. Abra Configurações > Avisos e Teams e envie um teste para entrar de novo.");

            var result = await MsalSession.BrowserAsync(app, Scopes, ct);
            await MsalSession.KeepOnlyAsync(app, result.Account);
            return result.AccessToken;
        }
        catch (LoginException ex) { throw new TeamsException(ex.Message, ex); }
        catch (MsalException ex) { throw new TeamsException(LoginErrors.Describe(ex), ex); }
        finally { _lock.Release(); }
    }

    public async Task SignOutAsync(NotifyConfig cfg)
    {
        var app = await GetAppAsync(cfg);
        foreach (var account in await app.GetAccountsAsync()) await app.RemoveAsync(account);
    }

    private async Task<IPublicClientApplication> GetAppAsync(NotifyConfig cfg)
    {
        var id = string.IsNullOrWhiteSpace(cfg.TeamsClientId) ? MicrosoftGraphAppId : cfg.TeamsClientId.Trim();
        var tenant = string.IsNullOrWhiteSpace(cfg.TeamsTenantId) ? "organizations" : cfg.TeamsTenantId.Trim();
        if (_apps.TryGetValue($"{id}|{tenant}", out var existing)) return existing;

        var app = PublicClientApplicationBuilder.Create(id)
            .WithAuthority($"https://login.microsoftonline.com/{tenant}")
            .WithRedirectUri("http://localhost")
            .Build();
        await MsalTokenCache.RegisterAsync(app.UserTokenCache, AppPaths.TeamsTokenCacheFile);
        return _apps[$"{id}|{tenant}"] = app;
    }
}
