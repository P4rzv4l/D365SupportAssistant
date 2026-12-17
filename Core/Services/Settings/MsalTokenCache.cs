using Microsoft.Identity.Client;
using Microsoft.Identity.Client.Extensions.Msal;
using System.IO;

namespace D365Assistant.Core.Services.Settings;

/// <summary>
/// Persiste o cache de tokens MSAL em disco cifrado com DPAPI (MsalCacheHelper).
/// </summary>
public static class MsalTokenCache
{
    public static async Task RegisterAsync(ITokenCache cache, string filePath)
    {
        var props = new StorageCreationPropertiesBuilder(Path.GetFileName(filePath), Path.GetDirectoryName(filePath)!)
            .Build(); // No Windows o padrão é DPAPI (escopo do usuário)
        var helper = await MsalCacheHelper.CreateAsync(props);
        helper.RegisterCache(cache);
    }

    /// <summary>Apaga o cache antigo em texto puro, se existir.</summary>
    public static void DeleteLegacyPlaintextCache()
    {
        try
        {
            if (File.Exists(AppPaths.LegacyTokenCacheFile))
            {
                File.Delete(AppPaths.LegacyTokenCacheFile);
                Serilog.Log.Information("Cache de token antigo (texto puro) removido.");
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning("Não foi possível remover o cache de token antigo: {Error}", ex.Message);
        }
    }

    public static void DeleteAll()
    {
        foreach (var f in new[] { AppPaths.TokenCacheFile, AppPaths.ExternalTokenCacheFile, AppPaths.TeamsTokenCacheFile, AppPaths.LegacyTokenCacheFile })
            if (File.Exists(f)) File.Delete(f);
    }
}
