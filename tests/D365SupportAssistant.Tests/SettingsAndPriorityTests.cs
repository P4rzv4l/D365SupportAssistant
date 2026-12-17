using D365Assistant.Core.Models.Config;
using D365Assistant.Core.Models.Incident;
using D365Assistant.Core.Services.Settings;

namespace D365SupportAssistant.Tests;

public class SettingsStoreTests
{
    [Fact]
    public void Segredos_ficam_cifrados_no_disco_e_voltam_em_texto_ao_carregar()
    {
        using var db = new TestDb();
        var userFile = Path.Combine(db.Dir, "appsettings.user.json");
        var settings = new AppSettings();
        settings.Notifications.TeamsWebhookUrl = "https://exemplo.invalid/webhook/segredo";
        settings.AI.Providers["Gemini"] = new() { ApiKey = "chave-secreta" };
        settings.Monitoring.Enabled = true;
        settings.Dataverse.Url = "https://org.crm.dynamics.com";

        SettingsStore.Save(settings, userFile);
        var raw = File.ReadAllText(userFile);
        var loaded = SettingsStore.Load(db.Dir, userFile);

        Assert.DoesNotContain("segredo", raw);
        Assert.DoesNotContain("chave-secreta", raw);
        Assert.Equal("https://exemplo.invalid/webhook/segredo", loaded.Notifications.TeamsWebhookUrl);
        Assert.Equal("chave-secreta", loaded.AI.Current.ApiKey);
        Assert.True(loaded.Monitoring.Enabled);
        Assert.Equal("https://org.crm.dynamics.com", loaded.Dataverse.Url);
    }

    [Fact]
    public void Sem_arquivos_o_padrao_e_modo_toolbox()
    {
        using var db = new TestDb();
        var loaded = SettingsStore.Load(db.Dir, Path.Combine(db.Dir, "nao-existe.json"));

        Assert.False(loaded.Monitoring.Enabled);
        Assert.False(loaded.Dataverse.IsConfigured);
    }

    [Fact]
    public void Migra_config_antiga_so_quando_ha_valores_e_nao_ha_arquivo_do_usuario()
    {
        using var db = new TestDb();
        var userFile = Path.Combine(db.Dir, "appsettings.user.json");

        Assert.False(SettingsStore.MigrateIfNeeded(new AppSettings(), userFile));

        var legacy = new AppSettings();
        legacy.Dataverse.Url = "https://org.crm.dynamics.com";
        Assert.True(SettingsStore.MigrateIfNeeded(legacy, userFile));
        Assert.False(SettingsStore.MigrateIfNeeded(legacy, userFile));
    }
}

public class PriorityOrderTests
{
    [Fact]
    public void Ordena_urgente_alta_normal_baixa_e_sem_prioridade_por_ultimo()
    {
        int?[] codes = [null, PriorityOrder.Low, PriorityOrder.High, PriorityOrder.Urgent, PriorityOrder.Normal];

        var ordered = codes.OrderBy(PriorityOrder.Rank).ToArray();

        Assert.Equal(new int?[] { PriorityOrder.Urgent, PriorityOrder.High, PriorityOrder.Normal, PriorityOrder.Low, null }, ordered);
    }
}

public class SettingsRobustnessTests
{
    [Fact]
    public void Config_do_usuario_corrompida_nao_impede_o_app_de_abrir()
    {
        using var db = new TestDb();
        var userFile = Path.Combine(db.Dir, "appsettings.user.json");
        File.WriteAllText(userFile, "{ isto não é json");

        var loaded = SettingsStore.Load(db.Dir, userFile);

        Assert.False(loaded.Monitoring.Enabled);
        Assert.False(File.Exists(userFile));
        Assert.Single(Directory.GetFiles(db.Dir, "appsettings.user.json.corrompido-*"));
    }

    [Fact]
    public void Migracao_de_quem_ja_monitorava_mantem_o_monitoramento_ligado()
    {
        using var db = new TestDb();
        var userFile = Path.Combine(db.Dir, "appsettings.user.json");
        var legacy = new AppSettings();
        legacy.Dataverse.Url = "https://org.crm.dynamics.com";
        legacy.Dataverse.UserId = Guid.NewGuid().ToString();

        SettingsStore.MigrateIfNeeded(legacy, userFile);

        Assert.True(SettingsStore.Load(db.Dir, userFile).Monitoring.Enabled);
    }
}

public class ExternalAuthTenantTests
{
    [Theory]
    [InlineData("authorization_uri=\"https://login.microsoftonline.com/9471ca37-0000-4649-96e8-3d5f46209045/oauth2/authorize\", resource_id=\"https://org.crm.dynamics.com/\"", "9471ca37-0000-4649-96e8-3d5f46209045")]
    [InlineData("authorization_uri=https://login.microsoftonline.com/11111111-2222-3333-4444-555555555555/oauth2/authorize", "11111111-2222-3333-4444-555555555555")]
    [InlineData("realm=\"\"", null)]
    [InlineData(null, null)]
    public void Extrai_o_tenant_do_header_WWW_Authenticate(string? header, string? expected)
    {
        Assert.Equal(expected, D365Assistant.Core.Services.ExternalAuthService.ParseTenantId(header));
    }
}
