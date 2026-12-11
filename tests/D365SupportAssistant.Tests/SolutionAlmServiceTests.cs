using D365Assistant.Core.Services.Tools;
using System.Net.Http;

namespace D365SupportAssistant.Tests;

public class SolutionAlmServiceTests
{
    private const string Env = "https://org.crm2.dynamics.com";

    [Theory]
    [InlineData("1.0.0.3", "1.0.0.4")]
    [InlineData("2.1", "2.1.0.1")]
    [InlineData("", "0.0.0.1")]
    public void Incrementa_a_ultima_parte_da_versao(string from, string to) =>
        Assert.Equal(to, SolutionAlmService.IncrementVersion(from));

    [Fact]
    public void Lista_de_solucoes_mostra_faltantes_e_versoes_diferentes_primeiro()
    {
        AlmSolution S(string name, string v) => new(Guid.NewGuid(), name, name, v, false);
        var rows = SolutionAlmService.CompareSolutionLists(
            [S("Core", "1.0.0.2"), S("Igual", "1.0"), S("SoDev", "1.0")],
            [S("core", "1.0.0.1"), S("Igual", "1.0"), S("SoPrd", "1.0")], "DEV", "PRD");

        Assert.Equal("Igual", rows[^1].Status);
        Assert.Equal("Versão diferente", rows.Single(r => r.Name == "Core").Status);
        Assert.Equal("Só em DEV", rows.Single(r => r.Name == "SoDev").Status);
        Assert.Equal("Só em PRD", rows.Single(r => r.Name == "SoPrd").Status);
    }

    [Fact]
    public void Componentes_casam_por_tipo_e_nome_sem_caixa()
    {
        SolutionComponent C(int t, string n) => new(t, "x", n, "", Guid.NewGuid());
        var rows = SolutionAlmService.CompareComponents([C(61, "new_/a.js"), C(1, "account")], [C(61, "NEW_/A.js"), C(1, "contact")], "DEV", "PRD");

        Assert.Equal("Igual", rows.Single(r => r.Name == "new_/a.js").Status);
        Assert.Equal("Só em DEV", rows.Single(r => r.Name == "account").Status);
        Assert.Equal("Só em PRD", rows.Single(r => r.Name == "contact").Status);
    }

    [Fact]
    public async Task Variaveis_sem_valor_nem_padrao_vem_primeiro()
    {
        var handler = new FakeHandler(new()
        {
            ["/environmentvariabledefinitions"] = """
                {"value":[
                  {"environmentvariabledefinitionid":"11111111-1111-1111-1111-111111111111","schemaname":"new_ok","displayname":"Ok","defaultvalue":"x",
                   "environmentvariabledefinition_environmentvariablevalue":[]},
                  {"environmentvariabledefinitionid":"22222222-2222-2222-2222-222222222222","schemaname":"new_vazia","displayname":"Vazia","defaultvalue":"",
                   "environmentvariabledefinition_environmentvariablevalue":[]},
                  {"environmentvariabledefinitionid":"33333333-3333-3333-3333-333333333333","schemaname":"new_def","displayname":"Def","defaultvalue":"",
                   "environmentvariabledefinition_environmentvariablevalue":[{"environmentvariablevalueid":"44444444-4444-4444-4444-444444444444","value":"y"}]}
                ]}
                """,
        });
        var svc = new SolutionAlmService(new HttpClient(handler), new FakeAuth());

        var rows = await svc.GetEnvironmentVariablesAsync(Env);

        Assert.Equal("new_vazia", rows[0].SchemaName);
        Assert.True(rows[0].Missing);
        Assert.Equal("Padrão", rows.Single(r => r.SchemaName == "new_ok").Status);
        var def = rows.Single(r => r.SchemaName == "new_def");
        Assert.Equal(("Definido", "y"), (def.Status, def.Value));
        Assert.NotNull(def.ValueId);
    }
}
