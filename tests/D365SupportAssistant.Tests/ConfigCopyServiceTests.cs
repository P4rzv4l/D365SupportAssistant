using D365Assistant.Core.Services.Tools;
using System.Text.Json;

namespace D365SupportAssistant.Tests;

public class ConfigCopyServiceTests
{
    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static CopyTable Table()
    {
        var attrs = J("""
            [
              {"LogicalName":"queueid","AttributeType":"Uniqueidentifier","IsValidForCreate":true,"IsValidForUpdate":false},
              {"LogicalName":"name","AttributeType":"String","IsValidForCreate":true,"IsValidForUpdate":true},
              {"LogicalName":"emailaddress","AttributeType":"String","IsValidForCreate":true,"IsValidForUpdate":true},
              {"LogicalName":"ownerid","AttributeType":"Owner","IsValidForCreate":true,"IsValidForUpdate":true},
              {"LogicalName":"businessunitid","AttributeType":"Lookup","IsValidForCreate":true,"IsValidForUpdate":true},
              {"LogicalName":"parentid","AttributeType":"Lookup","IsValidForCreate":true,"IsValidForUpdate":true},
              {"LogicalName":"createdon","AttributeType":"DateTime","IsValidForCreate":false,"IsValidForUpdate":false},
              {"LogicalName":"parentidname","AttributeType":"String","IsValidForCreate":false,"IsValidForUpdate":false,"AttributeOf":"parentid"},
              {"LogicalName":"code","AttributeType":"String","IsValidForCreate":true,"IsValidForUpdate":false}
            ]
            """).EnumerateArray();
        var rels = J("""
            [
              {"ReferencingAttribute":"businessunitid","ReferencedEntity":"businessunit","ReferencingEntityNavigationPropertyName":"businessunitid"},
              {"ReferencingAttribute":"parentid","ReferencedEntity":"queue","ReferencingEntityNavigationPropertyName":"parentid_queue"}
            ]
            """).EnumerateArray();
        var cols = ConfigCopyService.BuildColumns(attrs, rels, "queueid");
        return new CopyTable("queue", "queues", "queueid", "name", cols, new Dictionary<string, string> { ["queue"] = "queues" });
    }

    [Fact]
    public void Colunas_sem_dono_bu_calculadas_e_id()
    {
        var names = Table().Columns.Select(c => c.LogicalName).ToList();
        Assert.Equal(["code", "emailaddress", "name", "parentid"], names);
    }

    [Fact]
    public void Diff_compara_valores_e_lookups_e_ignora_campo_so_de_criacao()
    {
        var t = Table();
        var src = J("""{"queueid":"1","name":"Fila","emailaddress":"a@x.com","code":"A","_parentid_value":"AAAA"}""");
        var dst = J("""{"queueid":"1","name":"Fila","emailaddress":"b@x.com","code":"B","_parentid_value":"aaaa"}""");
        Assert.Equal(["emailaddress"], ConfigCopyService.Diff(t, src, dst));
    }

    [Fact]
    public void Payload_de_criacao_leva_id_e_bind_do_lookup()
    {
        var src = J("""{"queueid":"11111111-1111-1111-1111-111111111111","name":"Fila","emailaddress":null,"code":"A","_parentid_value":"22222222-2222-2222-2222-222222222222","_parentid_value@Microsoft.Dynamics.CRM.lookuplogicalname":"queue"}""");
        var create = ConfigCopyService.Payload(Table(), src, create: true);
        Assert.Equal("11111111-1111-1111-1111-111111111111", (string?)create["queueid"]);
        Assert.Equal("/queues(22222222-2222-2222-2222-222222222222)", (string?)create["parentid_queue@odata.bind"]);
        Assert.Equal("A", (string?)create["code"]);

        var update = ConfigCopyService.Payload(Table(), J("""{"queueid":"1","name":"Fila","code":"A","_parentid_value":null}"""), create: false);
        Assert.False(update.ContainsKey("queueid"));
        Assert.False(update.ContainsKey("code")); // só vale na criação
        Assert.True(update.ContainsKey("parentid_queue@odata.bind")); // limpa o lookup no destino
        Assert.Null(update["parentid_queue@odata.bind"]);
    }

    [Fact]
    public void Role_achada_pelo_nome_na_bu_do_usuario()
    {
        var (bu1, bu2) = (Guid.NewGuid(), Guid.NewGuid());
        NamedItem[] roles = [new(Guid.NewGuid(), "Vendedor", bu1), new(Guid.NewGuid(), "Vendedor", bu2)];
        Assert.Equal(roles[1], UserBulkService.RoleFor(roles, "vendedor", bu2));
        Assert.Null(UserBulkService.RoleFor(roles, "Gerente", bu1));
    }

    [Fact]
    public void Template_xsl_vira_html_com_campos()
    {
        var xsl = """<?xml version="1.0" ?><xsl:stylesheet><xsl:template match="/data"><![CDATA[<p>Olá ]]><xsl:value-of select="contact/firstname"/><![CDATA[!</p>]]></xsl:template></xsl:stylesheet>""";
        Assert.Equal("<p>Olá {firstname}!</p>", TemplateService.ToHtml(xsl));
        Assert.Equal("texto puro", TemplateService.ToHtml("texto puro"));
    }
}
