using D365Assistant.Core.Services.Tools;
using System.Net.Http;

namespace D365SupportAssistant.Tests;

public class DiagnosticsServiceTests
{
    private const string Env = "https://org.crm2.dynamics.com";

    [Fact]
    public void Resumo_do_erro_tira_o_json_e_corta()
    {
        Assert.Equal("Falhou o conector", DiagnosticsService.Summarize("""{"error":{"code":"X","message":"Falhou o conector\nlinha 2"}}""", "X"));
        Assert.Equal("ActionFailed", DiagnosticsService.Summarize("", "ActionFailed"));
        Assert.Equal(180, DiagnosticsService.Summarize(new string('a', 500), "").Length);
        Assert.Equal("{quebrado", DiagnosticsService.Summarize("{quebrado", ""));
    }

    [Fact]
    public void Acha_o_guid_no_link_do_registro()
    {
        var id = DiagnosticsService.ParseRecordId("https://org.crm2.dynamics.com/main.aspx?appid=x&pagetype=entityrecord&etn=account&id=6f9619ff-8b86-d011-b42d-00c04fc964ff");
        Assert.Equal(Guid.Parse("6f9619ff-8b86-d011-b42d-00c04fc964ff"), id);
        Assert.Null(DiagnosticsService.ParseRecordId("sem guid"));
    }

    [Fact]
    public void Changedata_json_vira_uma_linha_por_campo()
    {
        var rows = DiagnosticsService.ParseChanges(DateTime.Now, "Ana", "Update",
            """{"changedAttributes":[{"logicalName":"name","oldValue":"A","newValue":"B"},{"logicalName":"revenue","oldValue":null,"newValue":10}]}""").ToList();
        Assert.Equal(2, rows.Count);
        Assert.Equal(("name", "A", "B"), (rows[0].Field, rows[0].OldValue, rows[0].NewValue));
        Assert.Equal(("", "10"), (rows[1].OldValue, rows[1].NewValue));

        var legacy = DiagnosticsService.ParseChanges(DateTime.Now, "Ana", "Update", "A~B~").Single();
        Assert.Equal("A~B~", legacy.NewValue);
    }

    [Fact]
    public async Task Falhas_de_fluxo_filtram_por_status_e_periodo()
    {
        var handler = new FakeHandler(new()
        {
            ["/flowruns?"] = """
                {"value":[{"name":"0858","starttime":"2026-12-11T10:00:00Z","errorcode":"ActionFailed","errormessage":"boom",
                  "workflowid":"11111111-1111-1111-1111-111111111111",
                  "_workflow_value@OData.Community.Display.V1.FormattedValue":"Meu fluxo"}]}
                """,
        });
        var svc = new DiagnosticsService(new HttpClient(handler), new FakeAuth());

        var runs = await svc.FailedFlowRunsAsync(Env, TimeSpan.FromHours(24));

        var r = Assert.Single(runs);
        Assert.Equal(("Meu fluxo", "boom"), (r.FlowName, r.Summary));
        Assert.Contains("status eq 'Failed' and starttime ge ", Uri.UnescapeDataString(handler.Requested[0]));
        Assert.EndsWith("/flows/11111111-1111-1111-1111-111111111111/runs/0858", DiagnosticsService.RunUrl("env", r));
    }
}
