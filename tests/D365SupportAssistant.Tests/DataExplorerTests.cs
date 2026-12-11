using D365Assistant.Core.Services.Tools;
using System.Data;
using System.Net.Http;
using System.Text.Json;

namespace D365SupportAssistant.Tests;

public class DataExplorerTests
{
    private static readonly Dictionary<string, string> Types = new()
    {
        ["name"] = "String", ["statecode"] = "State", ["parentcustomerid"] = "Customer",
        ["donotemail"] = "Boolean", ["revenue"] = "Money", ["createdon"] = "DateTime",
    };

    [Fact]
    public void OData_converte_colunas_filtros_ordem_e_top()
    {
        const string fetch = """
            <fetch top="10"><entity name="contact">
              <attribute name="name"/><attribute name="parentcustomerid"/>
              <filter type="and">
                <condition attribute="statecode" operator="eq" value="0"/>
                <condition attribute="name" operator="like" value="%O'Neil[_]1%"/>
                <filter type="or">
                  <condition attribute="donotemail" operator="eq" value="1"/>
                  <condition attribute="parentcustomerid" operator="null"/>
                </filter>
                <condition attribute="createdon" operator="last-x-days" value="7"/>
                <condition attribute="statecode" operator="in"><value>0</value><value>1</value></condition>
              </filter>
              <order attribute="name" descending="true"/>
            </entity></fetch>
            """;
        var q = FetchToOData.Convert(fetch, "contacts", Types);
        Assert.Equal(
            "contacts?$select=name,_parentcustomerid_value" +
            "&$filter=statecode eq 0 and contains(name,'O''Neil_1') and (donotemail eq true or _parentcustomerid_value eq null)" +
            " and Microsoft.Dynamics.CRM.LastXDays(PropertyName='createdon',PropertyValue=7)" +
            " and Microsoft.Dynamics.CRM.In(PropertyName='statecode',PropertyValues=['0','1'])" +
            "&$orderby=name desc&$top=10", q);
    }

    [Theory]
    [InlineData("abc%", "startswith(name,'abc')")]
    [InlineData("%abc", "endswith(name,'abc')")]
    [InlineData("abc", "name eq 'abc'")]
    [InlineData("50[%]%", "startswith(name,'50%')")]
    public void OData_like_vira_funcao_de_texto(string pattern, string expected) =>
        Assert.Equal($"contacts?$filter={expected}",
            FetchToOData.Convert($"<fetch><entity name='contact'><filter><condition attribute='name' operator='like' value='{pattern}'/></filter></entity></fetch>", "contacts", Types));

    [Theory]
    [InlineData("<fetch aggregate='true'><entity name='contact'/></fetch>")]
    [InlineData("<fetch><entity name='contact'><link-entity name='account' from='accountid' to='parentcustomerid'/></entity></fetch>")]
    [InlineData("<fetch><entity name='contact'><filter><condition attribute='name' operator='like' value='a%b'/></filter></entity></fetch>")]
    public void OData_recusa_o_que_nao_tem_equivalente(string fetch) =>
        Assert.Throws<NotSupportedException>(() => FetchToOData.Convert(fetch, "contacts", Types));

    [Fact]
    public void Fetch_invalido_ou_tabela_estranha_da_erro_legivel()
    {
        Assert.Throws<ArgumentException>(() => DataExplorerService.ParseFetch("<fetch>", out _));
        Assert.Throws<ArgumentException>(() => DataExplorerService.ParseFetch("<fetch><entity name=\"a/../b\"/></fetch>", out _));
    }

    [Fact]
    public void Registros_viram_tabela_com_lookup_renomeado_e_rotulos()
    {
        using var doc = JsonDocument.Parse("""
            [{"@odata.etag":"x","name":"A","_parentcustomerid_value":"11111111-1111-1111-1111-111111111111",
              "_parentcustomerid_value@OData.Community.Display.V1.FormattedValue":"Conta A","statecode":0,
              "statecode@OData.Community.Display.V1.FormattedValue":"Ativo"},
             {"name":"B","extra":null}]
            """);
        var rows = doc.RootElement.EnumerateArray().ToList();
        var t = DataExplorerService.RecordsToTable(rows, formatted: true);
        Assert.Equal(["name", "parentcustomerid", "statecode", "extra"], t.Columns.Cast<DataColumn>().Select(c => c.ColumnName));
        Assert.Equal("Conta A", t.Rows[0]["parentcustomerid"]);
        Assert.Equal("Ativo", t.Rows[0]["statecode"]);
        Assert.Equal("0", DataExplorerService.RecordsToTable(rows, formatted: false).Rows[0]["statecode"]);
    }

    [Fact]
    public void Paging_cookie_e_decodificado_duas_vezes()
    {
        var inner = "<cookie page=\"1\"><accountid last=\"{A}\" /></cookie>";
        var annotation = $"<cookie pagenumber=\"2\" pagingcookie=\"{Uri.EscapeDataString(Uri.EscapeDataString(inner))}\" istracking=\"False\" />";
        Assert.Equal(inner, DataExplorerService.PagingCookie(annotation));
        Assert.Null(DataExplorerService.PagingCookie(""));
    }

    [Fact]
    public async Task Executa_fetch_paginando_ate_acabar()
    {
        var cookie = Uri.EscapeDataString(Uri.EscapeDataString("<cookie page=\"1\"/>")).Replace("%", "%25");
        var handler = new FakeHandler(new()
        {
            ["EntityDefinitions(LogicalName='account')"] = """{"EntitySetName":"accounts"}""",
            ["page%3D\"2\""] = """{"value":[{"name":"C"}]}""",
            ["accounts?fetchXml"] = $$"""{"value":[{"name":"A"},{"name":"B"}],"@Microsoft.Dynamics.CRM.morerecords":true,"@Microsoft.Dynamics.CRM.fetchxmlpagingcookie":"<cookie pagingcookie=\"{{cookie}}\" />"}""",
        });
        var svc = new DataExplorerService(new HttpClient(handler), new FakeAuth());
        var run = await svc.RunFetchAsync("https://org.crm.dynamics.com", "<fetch><entity name='account'><attribute name='name'/></entity></fetch>", true);
        Assert.Equal(["A", "B", "C"], run.Table.Rows.Cast<DataRow>().Select(r => (string)r["name"]));
        Assert.False(run.More);
        Assert.Contains("paging-cookie", Uri.UnescapeDataString(handler.Requested.Last()));
    }

    private static readonly FieldInfo Name = new("name", "Nome", "String", true, null);
    private static readonly FieldInfo Revenue = new("revenue", "Receita", "Money", true, null);
    private static readonly FieldInfo Status = new("industrycode", "Setor", "Picklist", true, [new(1, "Contabilidade"), new(2, "Agricultura")]);

    private static DataTable File(params string[][] rows)
    {
        var t = new DataTable();
        foreach (var c in new[] { "id", "nome", "receita", "setor" }) t.Columns.Add(c);
        foreach (var r in rows) t.Rows.Add(r);
        return t;
    }

    [Fact]
    public void Importacao_monta_corpos_e_aponta_linhas_ruins()
    {
        var id = Guid.NewGuid();
        var file = File(
            [id.ToString(), "Alfa", "1234,50", "Agricultura"],
            ["", "Beta", "99.5", "1"],
            ["", "Gama", "abc", ""],
            ["", "", "", ""]);
        var map = new List<(string, FieldInfo)> { ("nome", Name), ("receita", Revenue), ("setor", Status) };

        var (ok, errors) = DataExplorerService.BuildImport(file, map, "id", ImportMode.Create, "accountid");
        Assert.Equal([2, 3], ok.Select(o => o.Row));
        Assert.All(ok, o => Assert.Equal(Guid.Empty, o.Id)); // criar = POST
        Assert.Equal(id.ToString(), (string)ok[0].Body["accountid"]!);
        Assert.Equal(1234.50m, (decimal)ok[0].Body["revenue"]!);
        Assert.Equal(2, (int)ok[0].Body["industrycode"]!);
        Assert.Equal(99.5m, (decimal)ok[1].Body["revenue"]!);
        Assert.Equal([4, 5], errors.Select(e => e.Row));

        var upd = DataExplorerService.BuildImport(file, map, "id", ImportMode.Update, "accountid");
        Assert.Equal(id, upd.Ok.Single().Id);
        Assert.False(upd.Ok.Single().Body.ContainsKey("accountid"));
        Assert.Throws<ArgumentException>(() => DataExplorerService.BuildImport(file, map, null, ImportMode.Upsert, "accountid"));
    }

    [Fact]
    public async Task Lookup_resolve_por_nome_e_marca_ambiguo_e_ausente()
    {
        var handler = new FakeHandler(new()
        {
            ["ManyToOneRelationships"] = """{"value":[{"ReferencingAttribute":"parentaccountid","ReferencedEntity":"account","ReferencingEntityNavigationPropertyName":"parentaccountid"},{"ReferencingAttribute":"ownerid","ReferencedEntity":"systemuser","ReferencingEntityNavigationPropertyName":"ownerid"}]}""",
            ["LogicalName='account')?"] = """{"LogicalName":"account","EntitySetName":"accounts","PrimaryIdAttribute":"accountid","PrimaryNameAttribute":"name","Keys":[]}""",
            ["\"Contoso\""] = """{"value":[{"accountid":"11111111-1111-1111-1111-111111111111"}]}""",
            ["\"Dup\""] = """{"value":[{"accountid":"11111111-1111-1111-1111-111111111111"},{"accountid":"22222222-2222-2222-2222-222222222222"}]}""",
            ["\"Nada\""] = """{"value":[]}""",
        });
        var svc = new DataExplorerService(new HttpClient(handler), new FakeAuth());
        var parent = new FieldInfo("parentaccountid", "Conta pai", "Lookup", false, null, Targets: ["account"]);
        var binds = await svc.ResolveLookupAsync("https://org.crm.dynamics.com", "account", parent, null, ["Contoso", "contoso ", "Dup", "Nada", ""]);

        Assert.Equal(3, binds.Count);
        Assert.Equal("parentaccountid", binds["Contoso"].Property);
        Assert.Equal("https://org.crm.dynamics.com/api/data/v9.2/accounts(11111111-1111-1111-1111-111111111111)", binds["Contoso"].Path);
        Assert.Contains("ambíguo", binds["Dup"].Error);
        Assert.Contains("não encontrado", binds["Nada"].Error);

        var file = new DataTable();
        file.Columns.Add("nome"); file.Columns.Add("pai");
        file.Rows.Add("A", "Contoso"); file.Rows.Add("B", "Dup"); file.Rows.Add("C", "");
        var (ok, errors) = DataExplorerService.BuildImport(file, [("nome", Name), ("pai", parent)], null, ImportMode.Create, "accountid",
            new Dictionary<string, Dictionary<string, LookupBind>> { ["pai"] = binds });
        Assert.Equal(binds["Contoso"].Path, (string)ok[0].Body["parentaccountid@odata.bind"]!);
        Assert.False(ok[1].Body.ContainsKey("parentaccountid@odata.bind")); // célula vazia não mexe
        Assert.Equal(3, errors.Single().Row);
    }

    [Fact]
    public void Lote_cria_com_POST_e_upsert_sem_If_Match()
    {
        var id = Guid.NewGuid();
        var body = BulkUpdateService.BuildBatchBody("b", "https://o/api/data/v9.2", "accounts",
            [(Guid.Empty, new() { ["name"] = "A" }, ""), (id, new() { ["name"] = "B" }, ""), (id, new() { ["name"] = "C" }, "*")]);
        Assert.Contains("POST https://o/api/data/v9.2/accounts HTTP/1.1", body);
        Assert.Contains($"PATCH https://o/api/data/v9.2/accounts({id}) HTTP/1.1", body);
        Assert.Equal(1, body.Split("If-Match").Length - 1);
    }

    [Fact]
    public void Duplicados_com_duas_colunas_e_sem_pontuacao()
    {
        var accounts = TabularFile.FromJson("""
            [{"name":"Alfa","cnpj":"11.111.111/0001-11","cidade":"São Paulo"},
             {"name":"Alfa LTDA","cnpj":"11111111000111","cidade":"Sao Paulo"},
             {"name":"Beta","cnpj":"22.222.222/0001-22","cidade":"Campinas"},
             {"name":"Beta","cnpj":"22.222.222/0001-22","cidade":"Santos"}]
            """);
        Assert.Equal(2, DataTools.FindDuplicates(accounts, "cnpj").Rows.Count);
        var loose = DataTools.FindDuplicates(accounts, ["cnpj"], loose: true);
        Assert.Equal(4, loose.Rows.Count);
        Assert.Equal(2, DataTools.GroupCount(loose));
        var both = DataTools.FindDuplicates(accounts, ["cnpj", "cidade"], loose: true);
        Assert.Equal(["Alfa", "Alfa LTDA"], both.Rows.Cast<DataRow>().Select(r => (string)r["name"]));
        Assert.Equal(3, DataTools.RemoveDuplicates(accounts, ["cnpj", "cidade"], true, null).Rows.Count);
    }
}
