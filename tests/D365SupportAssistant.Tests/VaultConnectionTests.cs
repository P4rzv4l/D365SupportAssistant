using D365Assistant.Core.Models.Vault;
using D365Assistant.Core.Services;

namespace D365SupportAssistant.Tests;

public class VaultConnectionTests
{
    private const string Senha = "senha-forte-123";

    [Fact]
    public void Segredo_da_conexao_fica_cifrado_e_volta_igual()
    {
        using var db = new TestDb();
        var path = Path.Combine(db.Dir, "vault.db");
        var vault = new VaultService(path);
        vault.SetupMaster(Senha);
        var client = vault.AddClient("Cliente A");
        vault.SaveConnection(new VaultConnection
        {
            ClientId = client, Name = "Dev app", EnvName = "DEV", Url = "https://dev.crm2.dynamics.com/",
            AuthType = ConnectionAuth.ClientSecret, AppId = "app", Secret = "s3gr3d0-unico",
        });
        vault.Lock();
        vault.Dispose();

        // banco + WAL, lidos sem brigar com o handle do SQLite
        var bytes = Directory.GetFiles(db.Dir, "vault.db*").Select(f =>
        {
            using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sr = new StreamReader(fs, System.Text.Encoding.Latin1);
            return sr.ReadToEnd();
        });
        Assert.DoesNotContain(bytes, b => b.Contains("s3gr3d0-unico"));

        vault = new VaultService(path);
        Assert.Null(vault.FindConnectionByUrl("https://dev.crm2.dynamics.com")); // bloqueado
        vault.Unlock(Senha);
        var found = vault.FindConnectionByUrl("https://DEV.crm2.dynamics.com");
        Assert.NotNull(found);
        Assert.Equal("s3gr3d0-unico", found!.Secret);
        vault.Dispose();
    }

    [Fact]
    public void Ultima_conexao_usada_vence_para_a_mesma_url()
    {
        using var db = new TestDb();
        var vault = new VaultService(Path.Combine(db.Dir, "vault.db"));
        vault.SetupMaster(Senha);
        var client = vault.AddClient("Cliente A");
        var url = "https://org.crm.dynamics.com";
        vault.SaveConnection(new VaultConnection { ClientId = client, Name = "Interativo", Url = url });
        var app = vault.SaveConnection(new VaultConnection { ClientId = client, Name = "App", Url = url, AuthType = ConnectionAuth.ClientSecret, Secret = "x" });

        vault.MarkConnectionUsed(app);

        Assert.Equal("App", vault.FindConnectionByUrl(url)!.Name);
        vault.DeleteClient(client);
        Assert.Null(vault.FindConnectionByUrl(url));
        vault.Dispose();
    }

    [Fact]
    public void Connection_string_do_xrmtoolbox_vira_conexao_equivalente()
    {
        var secret = ConnectionAuth.FromConnectionString(new VaultConnection
        {
            AuthType = ConnectionAuth.ConnectionString,
            Secret = "AuthType=ClientSecret;Url=https://org.crm.dynamics.com;ClientId=abc;ClientSecret=xyz",
        });
        Assert.Equal(ConnectionAuth.ClientSecret, secret.AuthType);
        Assert.Equal("https://org.crm.dynamics.com", secret.Url);
        Assert.Equal("abc", secret.AppId);
        Assert.Equal("xyz", secret.Secret);

        var oauth = ConnectionAuth.FromConnectionString(new VaultConnection
        {
            Secret = "AuthType=OAuth;Username=eu@x.com;Url=https://org.crm.dynamics.com;AppId=51f81489-12ee-4a9e-aaae-a2591f45987d;RedirectUri=app://58145B91-0C36-4500-8554-080854F2AC97;LoginPrompt=Auto",
        });
        Assert.Equal(ConnectionAuth.OAuth, oauth.AuthType);
        Assert.Equal("eu@x.com", oauth.Username);
        Assert.Equal(ConnectionAuth.DefaultRedirectUri, oauth.RedirectUri); // app:// só funciona no navegador embutido
        Assert.Equal("", oauth.Secret);
    }
}
