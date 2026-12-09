using D365Assistant.Core.Services.Tools;
using System.Net.Http;

namespace D365SupportAssistant.Tests;

public class SlaServiceTests
{
    private const string Env = "https://org.crm2.dynamics.com";

    [Theory]
    [InlineData(null, "—")]
    [InlineData(2880, "2 dia(s)")]
    [InlineData(240, "4h")]
    [InlineData(90, "90 min")]
    [InlineData(0, "0 min")]
    public void Prazo_em_minutos_vira_texto(int? minutos, string esperado) =>
        Assert.Equal(esperado, SlaService.MinutesToText(minutos));

    [Fact]
    public void Resumo_do_fetchxml_lista_as_condicoes()
    {
        const string xml = """
            <fetch><entity name="incident"><filter type="and">
              <condition attribute="statecode" operator="eq" value="0" />
              <condition attribute="prioritycode" operator="in"><value>1</value><value>2</value></condition>
            </filter></entity></fetch>
            """;
        Assert.Equal("statecode eq 0 · prioritycode in 1, 2", SlaService.SummarizeFetchXml(xml));
    }

    [Theory]
    [InlineData(null, "(não configurado)")]
    [InlineData("<fetch", "(configurado)")]
    public void Resumo_tolera_vazio_e_xml_invalido(string? xml, string esperado) =>
        Assert.Equal(esperado, SlaService.SummarizeFetchXml(xml));

    [Fact]
    public async Task Lista_slas_e_itens_com_lookups_formatados()
    {
        var slaId = Guid.NewGuid();
        var handler = new FakeHandler(new()
        {
            ["/slas?"] = $$"""{"value":[{"slaid":"{{slaId}}","name":"Padrão","isdefault":true,"statecode":1,"objecttypecode":112,"objecttypecode@OData.Community.Display.V1.FormattedValue":"Caso"}]}""",
            ["/slaitems?"] = """
                {"value":[{"name":"Primeira resposta","sequencenumber":1,"warnafter":60,"failureafter":120,
                  "allowpauseresume":true,"_msdyn_slakpiid_value":"x","_msdyn_slakpiid_value@OData.Community.Display.V1.FormattedValue":"First Response By KPI",
                  "applicablewhenxml":"<fetch><condition attribute='statecode' operator='eq' value='0'/></fetch>"}]}
                """,
        });
        var svc = new SlaService(new HttpClient(handler), new FakeAuth());

        var slas = await svc.ListSlasAsync(Env);
        var sla = Assert.Single(slas);
        Assert.Equal(slaId, sla.Id);
        Assert.True(sla.IsActive);
        Assert.Equal("Caso", sla.Entity);

        var item = Assert.Single(await svc.GetItemsAsync(Env, slaId));
        Assert.Equal("1h", item.Warn);
        Assert.Equal("2h", item.Failure);
        Assert.Equal("First Response By KPI", item.Kpi);
        Assert.Equal("Sim", item.Pause);
        Assert.Equal("statecode eq 0", item.ApplicableWhen);
        Assert.Equal("(não configurado)", item.SuccessWhen);
        Assert.Contains(handler.Requested, u => u.Contains($"_slaid_value eq {slaId}") || u.Contains($"_slaid_value%20eq%20{slaId}"));
    }
}
