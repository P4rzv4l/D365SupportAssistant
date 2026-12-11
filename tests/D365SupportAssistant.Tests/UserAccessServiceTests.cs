using D365Assistant.Core.Services.Tools;
using System.Net.Http;

namespace D365SupportAssistant.Tests;

public class UserAccessServiceTests
{
    private const string Env = "https://org.crm2.dynamics.com";

    private static UserAccess User(string name, string[] roles, string[] teams) =>
        new(Guid.NewGuid(), name, name + "@x.com", roles, teams);

    [Fact]
    public void Comparacao_mostra_diferencas_primeiro()
    {
        var a = User("Ana", ["Vendedor", "Básico"], ["Time A"]);
        var b = User("Bia", ["básico", "Gerente"], ["Time A"]);

        var rows = UserAccessService.Compare(a, b);

        Assert.Equal(4, rows.Count); // Básico (ignora caixa), Vendedor, Gerente, Time A
        Assert.All(rows.Take(2), r => Assert.NotEqual(r.InA, r.InB));
        Assert.Equal("Só B", rows.Single(r => r.Name == "Gerente").Status);
        Assert.Equal("Ambos", rows.Single(r => r.Name == "Time A").Status);
    }

    [Fact]
    public void Um_usuario_so_lista_roles_e_equipes()
    {
        var rows = UserAccessService.Compare(User("Ana", ["Vendedor"], ["Time A"]), null);
        Assert.All(rows, r => Assert.Equal("Só A", r.Status));
        Assert.Equal(["Equipe", "Role"], rows.Select(r => r.Kind).Order());
    }

    [Fact]
    public async Task Busca_por_email_escapa_aspas_e_le_roles_e_equipes()
    {
        var handler = new FakeHandler(new()
        {
            ["/systemusers?"] = """
                {"value":[{"systemuserid":"6f9619ff-8b86-d011-b42d-00c04fc964ff","fullname":"Ana D'Arc","domainname":"ana.d'arc@x.com"}]}
                """,
            ["/systemuserroles_association"] = """{"value":[{"name":"Vendedor"},{"name":"Vendedor"}]}""",
            ["/teammembership_association"] = """{"value":[{"name":"Time A"}]}""",
        });
        var svc = new UserAccessService(new HttpClient(handler), new FakeAuth());

        var user = await svc.GetAsync(Env, "ana.d'arc@x.com");

        Assert.Equal("Ana D'Arc", user.FullName);
        Assert.Equal(["Vendedor"], user.Roles); // duplicado (vários BUs) aparece uma vez
        Assert.Equal(["Time A"], user.Teams);
        var url = Uri.UnescapeDataString(handler.Requested[0]);
        Assert.Contains("domainname eq 'ana.d''arc@x.com' or internalemailaddress eq 'ana.d''arc@x.com'", url);
        Assert.Equal(3, handler.Requested.Count); // usuário + roles + equipes
    }

    [Fact]
    public async Task Le_bu_e_roles_herdadas_das_equipes()
    {
        var handler = new FakeHandler(new()
        {
            // GET por id; as coleções também começam com "/systemusers(".
            ["c964ff)?$select"] = """
                {"systemuserid":"6f9619ff-8b86-d011-b42d-00c04fc964ff","fullname":"Ana",
                 "_businessunitid_value@OData.Community.Display.V1.FormattedValue":"Vendas SP"}
                """,
            ["/systemuserroles_association"] = """{"value":[{"name":"Vendedor"}]}""",
            ["/teammembership_association"] = """{"value":[{"name":"Time A","teamid":"11111111-1111-1111-1111-111111111111"}]}""",
            ["/teamroles_association"] = """{"value":[{"name":"Gerente"}]}""",
        });
        var svc = new UserAccessService(new HttpClient(handler), new FakeAuth());

        var ana = await svc.GetAsync(Env, "6f9619ff-8b86-d011-b42d-00c04fc964ff");
        var rows = UserAccessService.Compare(ana, User("Bia", ["Vendedor"], []));

        Assert.Equal("Vendas SP", ana.BusinessUnit);
        Assert.Equal(["Gerente"], ana.TeamRoles);
        Assert.Equal("Só A", rows.Single(r => r.Kind == "Role via equipe").Status);
        Assert.Equal("Só A", rows.Single(r => r.Kind == "BU").Status); // Bia sem BU informada
    }

    [Fact]
    public async Task Usuario_inexistente_da_mensagem_clara()
    {
        var handler = new FakeHandler(new() { ["/systemusers?"] = """{"value":[]}""" });
        var svc = new UserAccessService(new HttpClient(handler), new FakeAuth());

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => svc.GetAsync(Env, "ninguem@x.com"));
        Assert.Contains("não encontrado", ex.Message);
    }
}
