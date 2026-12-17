using Microsoft.Identity.Client;

namespace D365Assistant.Core.Services;

/// <summary>Traduz as falhas de login da Microsoft para o que aconteceu e o que fazer.</summary>
public static class LoginErrors
{
    private const string NeedsAdmin = "A sua empresa exige que um administrador aprove este acesso. Envie o pedido na tela de login ou fale com o TI.";

    public static string Describe(Exception ex)
    {
        var text = ex.Message;
        bool Has(params string[] codes) => codes.Any(c => text.Contains(c, StringComparison.OrdinalIgnoreCase));

        if (ex is MsalClientException { ErrorCode: "authentication_canceled" } || Has("access_denied", "AADSTS65004"))
            return "O login foi cancelado.";
        if (Has("AADSTS65001", "AADSTS90094", "AADSTS65002", "AADSTS900941"))
            return NeedsAdmin;
        if (Has("AADSTS53003", "AADSTS53000", "AADSTS53001", "AADSTS530"))
            return "A política de segurança da empresa (Acesso Condicional) bloqueou este login. Fale com o TI.";
        if (Has("AADSTS50105")) return "Seu usuário não está liberado para este aplicativo. Fale com o TI.";
        if (Has("AADSTS50020", "AADSTS50034")) return "Esta conta não existe na organização do ambiente. Entre com outra conta.";
        if (Has("AADSTS700016")) return "O App ID informado não existe nesta organização. Confira as opções avançadas.";
        if (Has("AADSTS50011", "AADSTS500113", "AADSTS7000218"))
            return "O App ID informado não aceita login de aplicativo de desktop. Inclua http://localhost como URI de redirecionamento e permita fluxos de cliente público.";
        if (Has("AADSTS90002", "AADSTS900023")) return "O Tenant ID informado não existe. Confira as opções avançadas.";
        if (Has("AADSTS500011", "AADSTS650057")) return "O endereço informado não é um ambiente desta organização. Confira a URL.";
        if (ex is MsalServiceException { StatusCode: 0 or >= 500 } || ex.InnerException is System.Net.Http.HttpRequestException || ex is System.Net.Http.HttpRequestException { StatusCode: null })
            return "Sem conexão com o login da Microsoft. Verifique a internet, a VPN ou o proxy da empresa.";
        // Por último: as mensagens de URL e de App ID errados também citam "consented".
        if (Has("consent_required", "has not consented", "admin approval"))
            return NeedsAdmin;
        // Só a primeira linha: o resto da mensagem do Entra traz IDs de rastreio.
        var line = text.Split('\n')[0].Trim();
        return $"O login não foi concluído. {(line.Length > 220 ? line[..220] + "..." : line)}";
    }
}
