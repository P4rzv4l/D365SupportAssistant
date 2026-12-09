using D365Assistant.Core.Services.Tools;
using System.Data;

namespace D365SupportAssistant.Tests;

public class DataFilesTests
{
    private static DataTable Table(string json) => TabularFile.FromJson(json);

    [Fact]
    public void Json_odata_e_aninhado_vira_colunas()
    {
        var t = Table("""{"value":[{"nome":"Ana","end":{"cidade":"SP"},"tags":["a","b"]},{"nome":"Bia","extra":1}]}""");
        Assert.Equal(2, t.Rows.Count);
        Assert.Equal("SP", t.Rows[0]["end.cidade"]);
        Assert.Equal("a, b", t.Rows[0]["tags"]);
        Assert.Equal("1", t.Rows[1]["extra"]);
    }

    [Fact]
    public void Json_de_grupos_ganha_coluna_grupo()
    {
        var t = Table("""{"x@a.com":[{"id":"1"},{"id":"2"}],"y@a.com":[{"id":"3"}]}""");
        Assert.Equal(3, t.Rows.Count);
        Assert.Equal("x@a.com", t.Rows[1]["_grupo"]);
    }

    [Fact]
    public void Remove_duplicados_mantem_o_mais_recente_e_ignora_caixa()
    {
        var t = Table("""
            [{"email":"A@x.com","criado":"2026-01-01 10:00:00","id":"1"},
             {"email":"a@x.com","criado":"2026-03-01 10:00:00","id":"2"},
             {"email":"b@x.com","criado":"2026-02-01","id":"3"},
             {"email":"","criado":"","id":"4"}]
            """);

        var dups = DataTools.FindDuplicates(t, "email");
        Assert.Equal(2, dups.Rows.Count);
        Assert.All(dups.Rows.Cast<DataRow>(), r => Assert.Equal("2", r["_qtd"]));

        var clean = DataTools.RemoveDuplicates(t, "email", "criado");
        Assert.Equal(["4", "2", "3"], clean.Rows.Cast<DataRow>().Select(r => (string)r["id"]));
    }

    [Fact]
    public void Comparar_aponta_so_em_a_so_em_b_e_diferencas()
    {
        var a = Table("""[{"id":"1","nome":"Ana"},{"id":"2","nome":"Bia"},{"id":"3","nome":"Caio"}]""");
        var b = Table("""[{"id":"1","nome":"Ana"},{"id":"2","nome":"Beatriz"},{"id":"4","nome":"Duda"}]""");

        var r = DataTools.Compare(a, b, "id").Rows.Cast<DataRow>().ToDictionary(x => (string)x["Chave"], x => x);

        Assert.Equal(3, r.Count); // id 1 é igual: não aparece
        Assert.Equal("Diferente", r["2"]["Situação"]);
        Assert.Contains("\"Bia\" → \"Beatriz\"", (string)r["2"]["Diferenças"]);
        Assert.Equal("Só em A", r["3"]["Situação"]);
        Assert.Equal("Só em B", r["4"]["Situação"]);
    }

    [Fact]
    public void Resumo_conta_preenchidos_vazios_e_distintos()
    {
        var s = DataTools.Summary(Table("""[{"uf":"SP"},{"uf":"SP"},{"uf":""},{"uf":"RJ"}]""")).Rows[0];
        Assert.Equal(("3", "1", "2"), ((string)s["Preenchidos"], (string)s["Vazios"], (string)s["Distintos"]));
    }

    [Theory]
    [InlineData(".xlsx")]
    [InlineData(".csv")]
    [InlineData(".json")]
    public void Salvar_e_abrir_preserva_os_dados(string ext)
    {
        var t = Table("""[{"nome":"Ana; Maria","obs":"diz \"oi\""},{"nome":"Bia","obs":""}]""");
        var path = Path.Combine(Path.GetTempPath(), $"datafiles_{Guid.NewGuid():N}{ext}");
        try
        {
            TabularFile.Save(t, path);
            var back = TabularFile.Load(path);
            Assert.Equal(2, back.Rows.Count);
            Assert.Equal("Ana; Maria", back.Rows[0]["nome"]);
            Assert.Equal("diz \"oi\"", back.Rows[0]["obs"]);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Gerador_de_senha_cumpre_os_minimos()
    {
        for (var i = 0; i < 50; i++)
        {
            var p = PasswordGenerator.Generate(16);
            Assert.Equal(16, p.Length);
            Assert.True(p.Count(char.IsUpper) >= 2 && p.Count(char.IsLower) >= 2 && p.Count(char.IsDigit) >= 2);
            Assert.True(p.Count(c => !char.IsLetterOrDigit(c)) >= 2);
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => PasswordGenerator.Generate(7));
    }

    [Fact]
    public void Json_com_chaves_que_diferem_so_na_caixa_nao_perde_valor()
    {
        var t = Table("""[{"Id":"1","id":"2","":"x"}]""");
        Assert.Equal(3, t.Columns.Count);
        Assert.Equal(["1", "2", "x"], t.Rows[0].ItemArray.Select(v => (string)v!));
    }

    [Fact]
    public void Csv_em_ansi_com_aspas_e_campos_extras()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ansi_{Guid.NewGuid():N}.csv");
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        File.WriteAllText(path, "nome;\"cidade, UF\";\"rua, nº\"\nJoão;\" São Paulo \";x;extra\n", System.Text.Encoding.GetEncoding(1252));
        try
        {
            var t = TabularFile.Load(path);
            Assert.Equal("João", t.Rows[0]["nome"]);
            Assert.Equal(" São Paulo ", t.Rows[0]["cidade, UF"]);
            Assert.Equal(4, t.Columns.Count); // a coluna extra não some
            Assert.Equal("extra", t.Rows[0][3]);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData("a;b;c", ";")]
    [InlineData("a,b,c", ",")]
    [InlineData("a\tb\tc", "\t")]
    [InlineData("nome;\"cidade, UF\";\"rua, nº\"", ";")]
    public void Delimitador_ignora_texto_entre_aspas(string header, string expected) =>
        Assert.Equal(expected, TabularFile.DetectDelimiter(header));

    [Fact]
    public void Comparar_lista_linhas_sem_chave()
    {
        var a = Table("""[{"id":"","v":"y"}]""");
        var b = Table("""[{"id":"","v":"z"}]""");
        var rows = DataTools.Compare(a, b, "id").Rows.Cast<DataRow>().Select(r => (string)r["Situação"]).ToList();
        Assert.Equal(["Sem chave em A", "Sem chave em B"], rows);
    }

    [Fact]
    public void Duplicados_de_um_arquivo_que_ja_tem_qtd()
    {
        var t = Table("""[{"_qtd":"2","email":"a"},{"_qtd":"2","email":"a"}]""");
        Assert.Equal(2, DataTools.FindDuplicates(t, "email").Rows.Count);
    }

    [Fact]
    public void Grade_mostra_colunas_com_ponto_e_parenteses()
    {
        string? text = null;
        var th = new Thread(() =>
        {
            var t = Table("""[{"end":{"cidade":"SP"},"Nome (2)":"x"}]""");
            var cell = new System.Windows.Controls.TextBlock { DataContext = t.DefaultView[0] };
            cell.SetBinding(System.Windows.Controls.TextBlock.TextProperty, new System.Windows.Data.Binding
            {
                Path = new System.Windows.PropertyPath("[" + D365Assistant.Views.Tools.Components.ToolsUiFactory.IndexerArg("end.cidade") + "]"),
            });
            text = cell.Text;
        });
        th.SetApartmentState(ApartmentState.STA);
        th.Start();
        th.Join();
        Assert.Equal("SP", text);
    }
}
