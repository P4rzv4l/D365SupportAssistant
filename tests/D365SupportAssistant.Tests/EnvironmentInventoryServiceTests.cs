using D365Assistant.Core.Services.Tools;
using System.Net.Http;

namespace D365SupportAssistant.Tests;

public class EnvironmentInventoryServiceTests
{
    [Fact]
    public async Task Aponta_dono_desativado_fluxo_desligado_e_referencia_sem_conexao()
    {
        const string Off = "aaaaaaaa-0000-0000-0000-000000000001";
        var handler = new FakeHandler(new()
        {
            ["/systemusers?"] = $$"""{"value":[{"systemuserid":"{{Off}}"}]}""",
            ["/canvasapps?"] = $$"""{"value":[{"displayname":"App Vendas","_ownerid_value":"{{Off}}"}]}""",
            ["/appmodules?"] = """{"value":[{"name":"Hub","uniquename":"hub"}]}""",
            ["/workflows?"] = """{"value":[{"name":"Fluxo parado","statecode":0},{"name":"Fluxo ok","statecode":1}]}""",
            ["/connectionreferences?"] = """
                {"value":[{"connectionreferencedisplayname":"Outlook","connectorid":"/providers/x/apis/shared_office365"},
                          {"connectionreferencedisplayname":"SQL","connectionid":"abc"}]}
                """,
            ["/EntityDefinitions?"] = """{"value":[{"LogicalName":"account"},{"LogicalName":"contact"}]}""",
            ["/RetrieveTotalRecordCount("] = """{"EntityRecordCountCollection":{"Keys":["account","contact"],"Values":[10,500]}}""",
        });
        var svc = new EnvironmentInventoryService(new HttpClient(handler), new FakeAuth());

        var rows = await svc.LoadAsync("https://org.crm2.dynamics.com");

        Assert.Equal("Dono desativado", rows.Single(r => r.Name == "App Vendas").Issue);
        Assert.Equal("Desligado", rows.Single(r => r.Name == "Fluxo parado").Issue);
        Assert.Equal("", rows.Single(r => r.Name == "Fluxo ok").Issue);
        Assert.Equal("Sem conexão", rows.Single(r => r.Name == "Outlook").Issue);
        Assert.StartsWith("shared_office365", rows.Single(r => r.Name == "Outlook").Detail);
        Assert.Equal("", rows.Single(r => r.Name == "SQL").Issue);
        Assert.Equal(["contact", "account"], rows.Where(r => r.Kind == "Tabela").Select(r => r.Name));
        Assert.DoesNotContain(rows, r => r.Kind == "Aviso");
    }

    [Fact]
    public async Task Falha_numa_parte_vira_aviso_e_nao_derruba_o_resto()
    {
        // Só fluxos respondem; o resto dá 404 no FakeHandler.
        var handler = new FakeHandler(new() { ["/workflows?"] = """{"value":[{"name":"F","statecode":1}]}""" });
        var svc = new EnvironmentInventoryService(new HttpClient(handler), new FakeAuth());

        var rows = await svc.LoadAsync("https://org.crm2.dynamics.com");

        Assert.Single(rows, r => r.Kind == "Fluxo");
        Assert.Contains(rows, r => r.Kind == "Aviso" && r.Name.Contains("apps canvas"));
    }
}
