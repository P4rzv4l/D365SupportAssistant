using D365Assistant.Core.Services.Tools;
using System.Net.Http;

namespace D365SupportAssistant.Tests;

public class CodeGenServiceTests
{
    private const string Env = "https://org.crm2.dynamics.com";

    private static readonly Dictionary<string, string> Routes = new()
    {
        ["PicklistAttributeMetadata"] = """
            {"value":[{"LogicalName":"industrycode","OptionSet":{"Options":[
              {"Value":1,"Label":{"UserLocalizedLabel":{"Label":"Contabilidade"}}},
              {"Value":2,"Label":{"UserLocalizedLabel":{"Label":"Não definido (2)"}}},
              {"Value":3,"Label":{"UserLocalizedLabel":{"Label":"Contabilidade"}}}]}}]}
            """,
        ["AttributeMetadata?"] = """{"value":[]}""",
        ["EntityDefinitions(LogicalName='account')?"] = """
            {"LogicalName":"account","SchemaName":"Account","EntitySetName":"accounts","PrimaryIdAttribute":"accountid",
             "DisplayName":{"UserLocalizedLabel":{"Label":"Conta"}},
             "Attributes":[
               {"LogicalName":"accountid","SchemaName":"AccountId","AttributeType":"Uniqueidentifier","IsValidForCreate":true},
               {"LogicalName":"name","SchemaName":"Name","AttributeType":"String","IsValidForCreate":true,"IsValidForUpdate":true,
                "DisplayName":{"UserLocalizedLabel":{"Label":"Nome"}}},
               {"LogicalName":"industrycode","SchemaName":"IndustryCode","AttributeType":"Picklist","IsValidForCreate":true,"IsValidForUpdate":true},
               {"LogicalName":"parentaccountid","SchemaName":"ParentAccountId","AttributeType":"Lookup","IsValidForCreate":true,"IsValidForUpdate":true},
               {"LogicalName":"parentaccountidname","SchemaName":"ParentAccountIdName","AttributeType":"String","AttributeOf":"parentaccountid"},
               {"LogicalName":"createdon","SchemaName":"CreatedOn","AttributeType":"DateTime"},
               {"LogicalName":"id","SchemaName":"Id","AttributeType":"String","IsValidForCreate":true},
               {"LogicalName":"new_tags","SchemaName":"new_Tags","AttributeType":"Virtual","AttributeTypeName":{"Value":"MultiSelectPicklistType"}},
               {"LogicalName":"virtualthing","SchemaName":"VirtualThing","AttributeType":"Virtual","AttributeTypeName":{"Value":"VirtualType"}}
             ]}
            """,
    };

    private static Task<TableMetadata> Account() =>
        new CodeGenService(new HttpClient(new FakeHandler(Routes)), new FakeAuth()).GetTableAsync(Env, " Account ");

    [Fact]
    public async Task Le_colunas_ignorando_auxiliares_e_virtuais()
    {
        var t = await Account();
        Assert.Equal(["accountid", "createdon", "id", "industrycode", "name", "new_tags", "parentaccountid"], t.Columns.Select(c => c.LogicalName));
        Assert.Equal("MultiSelectPicklist", t.Columns.Single(c => c.LogicalName == "new_tags").Type);
        Assert.True(t.Columns.Single(c => c.LogicalName == "createdon").ReadOnly);
        Assert.Equal(3, t.Columns.Single(c => c.LogicalName == "industrycode").Options.Count);
    }

    [Fact]
    public async Task CSharp_gera_entidade_com_enum_e_nomes_unicos()
    {
        var cs = CodeGenService.CSharp([await Account()], "Meu.Modelo");
        Assert.Contains("namespace Meu.Modelo;", cs);
        Assert.Contains("[EntityLogicalName(\"account\")]", cs);
        Assert.Contains("public partial class Account : Entity", cs);
        Assert.Contains("Contabilidade = 1,", cs);
        Assert.Contains("NaoDefinido2 = 2,", cs);
        Assert.Contains("Contabilidade_2 = 3,", cs);
        Assert.Contains("public account_industrycode? IndustryCode", cs);
        Assert.Contains("public EntityReference ParentAccountId { get", cs);
        Assert.Contains("public DateTime? CreatedOn => GetAttributeValue<DateTime?>(\"createdon\");", cs);
        Assert.Contains("public string Id_1 {", cs); // não colide com Entity.Id
        Assert.Contains("public OptionSetValueCollection new_Tags", cs);
        Assert.DoesNotContain("ParentAccountIdName", cs);
    }

    [Fact]
    public async Task TypeScript_usa_nomes_da_web_api()
    {
        var ts = CodeGenService.TypeScript([await Account()]);
        Assert.Contains("export const enum account_industrycode {", ts);
        Assert.Contains("export interface Account {", ts);
        Assert.Contains("_parentaccountid_value?: string | null;", ts);
        Assert.Contains("industrycode?: account_industrycode | null;", ts);
        Assert.Contains("name: \"name\",", ts);
    }

    [Fact]
    public async Task Nome_logico_invalido_e_rejeitado()
    {
        var svc = new CodeGenService(new HttpClient(new FakeHandler(Routes)), new FakeAuth());
        await Assert.ThrowsAsync<ArgumentException>(() => svc.GetTableAsync(Env, "account')/x"));
    }
}
