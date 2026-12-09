using D365Assistant.Core.Models.Config;
using Microsoft.Extensions.Configuration;
using System.IO;
using System.Text.Json;

namespace D365Assistant.Core.Services.Settings;

/// <summary>
/// Carrega e grava as configurações.
///  • appsettings.json (pasta de instalação) = padrões, somente leitura, sem segredos.
///  • appsettings.user.json (%LOCALAPPDATA%) = valores do usuário; segredos cifrados com DPAPI.
/// </summary>
public static class SettingsStore
{
    private static readonly JsonSerializerOptions WriteOpts = new() { WriteIndented = true };

    public static AppSettings Load(string installDir, string userFile)
    {
        var config = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(installDir, "appsettings.json"), optional: true, reloadOnChange: false)
            .AddJsonFile(userFile, optional: true, reloadOnChange: false)
            .Build();

        var settings = config.Get<AppSettings>() ?? new AppSettings();
        settings.Notifications.TeamsWebhookUrl = SecretProtector.Unprotect(settings.Notifications.TeamsWebhookUrl);
        settings.AI.GeminiApiKey = SecretProtector.Unprotect(settings.AI.GeminiApiKey);
        return settings;
    }

    /// <summary>Grava as configurações do usuário, cifrando os segredos. Escrita atômica.</summary>
    public static void Save(AppSettings settings, string userFile)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(userFile)!);

        // Cópia rasa por JSON para não alterar a instância em uso com valores cifrados.
        var copy = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings))!;
        copy.Notifications.TeamsWebhookUrl = SecretProtector.Protect(settings.Notifications.TeamsWebhookUrl);
        copy.AI.GeminiApiKey = SecretProtector.Protect(settings.AI.GeminiApiKey);

        var tmp = userFile + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(copy, WriteOpts));
        File.Move(tmp, userFile, overwrite: true);
    }

    /// <summary>
    /// Versões antigas gravavam tudo no appsettings.json da instalação. Se ainda não há
    /// arquivo do usuário e os valores carregados não são os padrões, copia-os para lá.
    /// </summary>
    public static bool MigrateIfNeeded(AppSettings loaded, string userFile)
    {
        if (File.Exists(userFile)) return false;

        var hasLegacyValues =
            !string.IsNullOrWhiteSpace(loaded.Dataverse.Url) ||
            !string.IsNullOrWhiteSpace(loaded.AzureAd.TenantId) ||
            !string.IsNullOrWhiteSpace(loaded.Notifications.TeamsWebhookUrl) ||
            !string.IsNullOrWhiteSpace(loaded.AI.GeminiApiKey);
        if (!hasLegacyValues) return false;

        Save(loaded, userFile);
        return true;
    }
}
