using Microsoft.Identity.Client;

namespace D365Assistant.Core.Services;

/// <summary>O login não foi concluído. A mensagem já está pronta para mostrar ao usuário.</summary>
public sealed class LoginException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Passos de login comuns ao ambiente monitorado e ao Teams.</summary>
public static class MsalSession
{
    private static readonly TimeSpan LoginTimeout = TimeSpan.FromMinutes(5);

    /// <summary>Token sem interação, tentando todas as contas salvas. Null = precisa de login.</summary>
    public static async Task<AuthenticationResult?> TrySilentAsync(IPublicClientApplication app, string[] scopes, CancellationToken ct)
    {
        foreach (var account in await app.GetAccountsAsync())
        {
            try { return await app.AcquireTokenSilent(scopes, account).ExecuteAsync(ct); }
            catch (MsalServiceException ex) when (NeedsOtherAccount(ex)) { /* sessão vencida ou conta de outra organização */ }
        }
        return null;
    }

    /// <summary>A conta não serve (pede login), ao contrário de rede fora ou serviço ocupado, em que login não ajuda.</summary>
    public static bool NeedsOtherAccount(MsalServiceException ex) =>
        ex is MsalUiRequiredException || ex.StatusCode is >= 400 and < 500 and not 429;

    /// <summary>Login no navegador. Fechar a aba não avisa o app, por isso há limite de tempo.</summary>
    public static async Task<AuthenticationResult> BrowserAsync(IPublicClientApplication app, string[] scopes, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(LoginTimeout);
        try
        {
            return await app.AcquireTokenInteractive(scopes)
                .WithUseEmbeddedWebView(false).WithPrompt(Prompt.SelectAccount).ExecuteAsync(cts.Token);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new LoginException("O login não foi concluído em 5 minutos. Tente de novo.", ex);
        }
    }

    /// <summary>Vale a última conta que entrou: as outras sairiam na frente no próximo acesso.</summary>
    public static async Task KeepOnlyAsync(IPublicClientApplication app, IAccount chosen)
    {
        foreach (var a in await app.GetAccountsAsync())
            if (a.HomeAccountId?.Identifier != chosen.HomeAccountId?.Identifier) await app.RemoveAsync(a);
    }
}
