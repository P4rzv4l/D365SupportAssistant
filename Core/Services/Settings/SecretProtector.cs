using System.Security.Cryptography;
using System.Text;

namespace D365Assistant.Core.Services.Settings;

/// <summary>
/// Cifra segredos de configuração com DPAPI (escopo do usuário do Windows).
/// Valores cifrados são gravados como "dpapi:&lt;base64&gt;"; valores sem o prefixo
/// são tratados como texto puro (compatibilidade com configs antigas).
/// </summary>
public static class SecretProtector
{
    private const string Prefix = "dpapi:";

    public static string Protect(string? plain)
    {
        if (string.IsNullOrEmpty(plain)) return "";
        var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), null, DataProtectionScope.CurrentUser);
        return Prefix + Convert.ToBase64String(bytes);
    }

    public static string Unprotect(string? stored)
    {
        if (string.IsNullOrEmpty(stored)) return "";
        if (!stored.StartsWith(Prefix, StringComparison.Ordinal)) return stored;
        try
        {
            var bytes = Convert.FromBase64String(stored[Prefix.Length..]);
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            // Arquivo copiado de outro usuário/máquina: o segredo não é recuperável.
            Serilog.Log.Warning("Não foi possível decifrar um segredo da configuração: {Error}", ex.Message);
            return "";
        }
    }
}
