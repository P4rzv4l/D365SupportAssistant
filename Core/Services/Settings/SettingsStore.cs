using D365Assistant.Core.Models.Config;
using D365Assistant.Core.Services.Ai;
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
        AppSettings settings;
        try
        {
            settings = Read(installDir, userFile);
        }
        catch (Exception ex) when (ex is InvalidDataException or FormatException or JsonException or InvalidOperationException)
        {
            // Arquivo do usuário corrompido: guarda uma cópia e abre com os padrões,
            // em vez de impedir o app de iniciar.
            Serilog.Log.Error(ex, "Configuração do usuário inválida; usando padrões.");
            if (File.Exists(userFile))
                File.Move(userFile, userFile + $".corrompido-{DateTime.Now:yyyyMMddHHmmss}", overwrite: true);
            settings = Read(installDir, userFile);
            settings.WasReset = true;
        }

        // Até a 1.8 o Tenant ID aparecia na tela mas não era usado no login: um valor errado
        // nunca fez diferença e não pode passar a bloquear o acesso. Salvar na tela nova o ativa.
        if (File.Exists(userFile) && new ConfigurationBuilder().AddJsonFile(userFile).Build()["AI:Provider"] is null)
            settings.AzureAd.TenantId = "";

        string Open(string stored)
        {
            var plain = SecretProtector.Unprotect(stored);
            if (plain.Length == 0 && !string.IsNullOrEmpty(stored)) settings.SecretsLost = true;
            return plain;
        }
        settings.Notifications.TeamsWebhookUrl = Open(settings.Notifications.TeamsWebhookUrl);
        settings.AI.GeminiApiKey = Open(settings.AI.GeminiApiKey);
        foreach (var p in settings.AI.Providers.Values) p.ApiKey = Open(p.ApiKey);

        settings.AI.Provider = AiProviders.Get(settings.AI.Provider).Id;
        MoveLegacyGemini(settings.AI);
        settings.Monitoring.PollIntervalMinutes = Math.Clamp(settings.Monitoring.PollIntervalMinutes, 1, 1440); // fora disso o timer vira laço ou impede o app de abrir
        return settings;
    }

    /// <summary>Até a 1.8 só havia Gemini, em dois campos soltos: leva a chave para Providers.</summary>
    private static void MoveLegacyGemini(AiConfig ai)
    {
        if (ai.GeminiApiKey.Length > 0 && !ai.Providers.ContainsKey(AiProviders.Gemini))
            ai.Providers[AiProviders.Gemini] = new AiProviderConfig
            {
                ApiKey = ai.GeminiApiKey,
                // O Google desligou o gemini-2.0-flash, que era o padrão antigo: vazio usa o padrão atual.
                Model = ai.GeminiModel.StartsWith("gemini-2.0") ? "" : ai.GeminiModel,
            };
        ai.GeminiApiKey = ai.GeminiModel = "";
    }

    private static AppSettings Read(string installDir, string userFile) =>
        new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(installDir, "appsettings.json"), optional: true, reloadOnChange: false)
            .AddJsonFile(userFile, optional: true, reloadOnChange: false)
            .Build().Get<AppSettings>() ?? new AppSettings();

    /// <summary>Grava as configurações do usuário, cifrando os segredos. Escrita atômica.</summary>
    public static void Save(AppSettings settings, string userFile)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(userFile)!);

        // Cópia rasa por JSON para não alterar a instância em uso com valores cifrados.
        var copy = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings))!;
        copy.Notifications.TeamsWebhookUrl = SecretProtector.Protect(settings.Notifications.TeamsWebhookUrl);
        foreach (var p in copy.AI.Providers.Values) p.ApiKey = SecretProtector.Protect(p.ApiKey);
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
            loaded.AI.Providers.Values.Any(p => !string.IsNullOrWhiteSpace(p.ApiKey));
        if (!hasLegacyValues) return false;

        // Quem vinha de uma versão antiga com CRM configurado continua monitorando
        // (a opção não existia; antes o monitoramento era sempre ligado).
        if (loaded.Dataverse.IsConfigured && !string.IsNullOrWhiteSpace(loaded.Dataverse.UserId))
            loaded.Monitoring.Enabled = true;

        Save(loaded, userFile);
        return true;
    }
}
