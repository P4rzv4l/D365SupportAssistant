using D365Assistant.Core.Services;

namespace D365SupportAssistant.Tests;

public class VaultServiceTests
{
    private const string Senha = "senha-forte-123";

    [Fact]
    public void Credencial_cifrada_volta_igual_apos_desbloquear()
    {
        using var db = new TestDb();
        var vault = new VaultService(Path.Combine(db.Dir, "vault.db"));
        vault.SetupMaster(Senha);
        vault.Unlock(Senha);
        var client = vault.AddClient("Cliente A");
        vault.AddCredential(client, "Admin", "user@x.com", "P@ss!");

        vault.Lock();
        vault.Unlock(Senha);

        var cred = Assert.Single(vault.GetCredentials(client));
        Assert.Equal("P@ss!", cred.Password);
        vault.Dispose();
    }

    [Fact]
    public void Snippet_cifrado_salva_edita_e_sai_com_o_cliente()
    {
        using var db = new TestDb();
        var vault = new VaultService(Path.Combine(db.Dir, "vault.db"));
        vault.SetupMaster(Senha);
        vault.Unlock(Senha);
        var client = vault.AddClient("Cliente A");
        var id = vault.SaveSnippet(new D365Assistant.Core.Models.Vault.VaultSnippet
            { ClientId = client, EnvName = "DEV", Kind = "FetchXML", Title = "Contas", Content = "<fetch/>" });
        vault.SaveSnippet(vault.GetSnippets(client)[0] with { Title = "Contas ativas" });

        var s = Assert.Single(vault.GetSnippets(client));
        Assert.Equal((id, "Contas ativas", "<fetch/>", "DEV"), (s.Id, s.Title, s.Content, s.EnvName));

        vault.DeleteClient(client);
        Assert.Empty(vault.GetSnippets(client));
        vault.Dispose();
    }

    [Fact]
    public void Senha_errada_e_recusada()
    {
        using var db = new TestDb();
        var vault = new VaultService(Path.Combine(db.Dir, "vault.db"));
        vault.SetupMaster(Senha);

        Assert.ThrowsAny<Exception>(() => vault.Unlock("outra-senha"));
        vault.Dispose();
    }

    [Fact]
    public void Senha_mestre_curta_e_recusada_na_criacao()
    {
        using var db = new TestDb();
        var vault = new VaultService(Path.Combine(db.Dir, "vault.db"));

        Assert.Throws<ArgumentException>(() => vault.SetupMaster("1234"));
        vault.Dispose();
    }

    [Fact]
    public void Excluir_cliente_apaga_credenciais_e_links()
    {
        using var db = new TestDb();
        var vault = new VaultService(Path.Combine(db.Dir, "vault.db"));
        vault.SetupMaster(Senha);
        vault.Unlock(Senha);
        var client = vault.AddClient("Cliente B");
        vault.AddCredential(client, "Admin", "u", "p");
        vault.AddLink(client, "DEV", "https://dev.crm.dynamics.com");

        vault.DeleteClient(client);

        Assert.Empty(vault.GetCredentials(client));
        Assert.Empty(vault.GetLinks(client));
        vault.Dispose();
    }
}
