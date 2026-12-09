using D365Assistant.Core.Models.Alerts;
using D365Assistant.Core.Models.Config;
using D365Assistant.Core.Models.Incident;
using D365Assistant.Core.Services;

namespace D365SupportAssistant.Tests;

public class RulesEngineTests
{
    private static Incident Ticket(string id) => new()
    {
        IncidentId = id,
        TicketNumber = "CAS-" + id,
        Title = "Teste " + id,
        StateCode = 0,
        PriorityCode = PriorityOrder.Normal,
        CreatedOn = DateTime.UtcNow,
        ModifiedOn = DateTime.UtcNow,
        FirstResponseSent = true,
    };

    [Fact]
    public void Primeira_sincronizacao_nao_gera_alerta_de_novo_chamado()
    {
        using var db = new TestDb();
        var engine = new RulesEngine(new MonitoringConfig(), db.CreateStorage());

        var result = engine.Run([Ticket("1"), Ticket("2")]);

        Assert.DoesNotContain(result.Alerts, a => a.Type == AlertType.NewIncident);
    }

    [Fact]
    public void Chamado_que_aparece_depois_gera_alerta_de_novo_chamado()
    {
        using var db = new TestDb();
        var engine = new RulesEngine(new MonitoringConfig(), db.CreateStorage());
        engine.Run([Ticket("1")]);

        var result = engine.Run([Ticket("1"), Ticket("2")]);

        var novo = Assert.Single(result.Alerts, a => a.Type == AlertType.NewIncident);
        Assert.Equal("2", novo.IncidentId);
    }

    [Fact]
    public void Chamado_ja_conhecido_nao_gera_alerta_de_novo_de_novo()
    {
        using var db = new TestDb();
        var engine = new RulesEngine(new MonitoringConfig(), db.CreateStorage());
        engine.Run([Ticket("1")]);
        engine.Run([Ticket("1"), Ticket("2")]);

        var result = engine.Run([Ticket("1"), Ticket("2")]);

        Assert.DoesNotContain(result.Alerts, a => a.Type == AlertType.NewIncident);
    }
}
