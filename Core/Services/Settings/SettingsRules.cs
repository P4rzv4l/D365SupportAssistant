using System.Globalization;

namespace D365Assistant.Core.Services.Settings;

/// <summary>Regras dos campos de Configurações. Cada *Error devolve o que corrigir, ou null se está certo.</summary>
public static class SettingsRules
{
    private static readonly string[] DataverseHosts = [".dynamics.com", ".microsoftdynamics.us", ".appsplatform.us", ".dynamics.cn"];

    /// <summary>
    /// Aceita qualquer endereço copiado do navegador (com página, parâmetros, sem https) e
    /// deixa só o do ambiente: https://org.crm2.dynamics.com.
    /// </summary>
    public static string NormalizeEnvironment(string? text)
    {
        var url = (text ?? "").Trim();
        if (url.Length == 0) return "";
        if (!url.Contains("://")) url = "https://" + url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return (text ?? "").Trim();
        // org.api.crm2.dynamics.com (recursos do desenvolvedor) é o mesmo ambiente de org.crm2.dynamics.com
        return "https://" + uri.Host.ToLowerInvariant().Replace(".api.crm", ".crm");
    }

    public static string? EnvironmentError(string? text, bool required)
    {
        var url = NormalizeEnvironment(text);
        if (url.Length == 0) return required ? "Informe o endereço do ambiente para monitorar chamados." : null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return "Endereço inválido. Copie da barra do navegador com o Dynamics aberto.";
        if (uri.Host.StartsWith("make.") || uri.Host.EndsWith("powerapps.com") || uri.Host.StartsWith("admin.") || uri.Host == "home.dynamics.com")
            return "Este é o endereço do portal, não o do ambiente. Abra o Dynamics e copie algo como https://empresa.crm2.dynamics.com.";
        return DataverseHosts.Any(h => uri.Host.EndsWith(h, StringComparison.OrdinalIgnoreCase))
            ? null
            : "O app funciona com o Dynamics 365 online, com endereço como https://empresa.crm2.dynamics.com. Instalação local (on-premises) não é aceita.";
    }

    public static string? NumberError(string? text, int min, int max, string unit) =>
        int.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= min && n <= max
            ? null : $"Use um número de {min} a {max} {unit}.";

    public static string? TimeError(string? text) =>
        TimeOnly.TryParseExact(text?.Trim(), ["HH:mm", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
            ? null : "Use o formato 08:00.";

    /// <summary>Tenant: GUID ou domínio (empresa.onmicrosoft.com). Vazio = automático.</summary>
    public static string? TenantError(string? text) =>
        string.IsNullOrWhiteSpace(text) || Guid.TryParse(text.Trim(), out _) || System.Text.RegularExpressions.Regex.IsMatch(text.Trim(), @"^[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)+$")
            ? null : "Use o ID (formato 00000000-0000-0000-0000-000000000000) ou o domínio da organização.";

    public static string? GuidError(string? text, bool required) =>
        string.IsNullOrWhiteSpace(text) ? (required ? "Clique em Entrar e testar para preencher sozinho." : null)
        : Guid.TryParse(text.Trim(), out _) ? null : "Este ID não é válido. O formato é 00000000-0000-0000-0000-000000000000.";

    public static string? ApiVersionError(string? text) =>
        System.Text.RegularExpressions.Regex.IsMatch(text?.Trim() ?? "", @"^9\.\d$") ? null : "Use 9.2, ou outra versão 9.x.";
}
