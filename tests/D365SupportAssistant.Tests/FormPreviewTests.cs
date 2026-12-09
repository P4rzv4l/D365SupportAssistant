using System.Net.Http;
using D365Assistant.Core.Services.Tools;

namespace D365SupportAssistant.Tests;

public class FormPreviewTests
{
    [Fact]
    public void Link_vira_iframe()
    {
        var html = FormPreview.BuildHtml("  https://assets-sam.mkt.dynamics.com/x/digitalassets/standaloneforms/y  ");
        Assert.Contains("<iframe src=\"https://assets-sam.mkt.dynamics.com/x/digitalassets/standaloneforms/y\"", html);
    }

    [Fact]
    public void Codigo_de_incorporacao_entra_como_esta()
    {
        const string snippet = "<div data-form-id='1'></div><script src='https://x/loader.js'></script>";
        Assert.Contains(snippet, FormPreview.BuildHtml(snippet));
    }

    [Theory]
    [InlineData("")]
    [InlineData("http://inseguro.com/form")]
    [InlineData("javascript:alert(1)")]
    [InlineData("texto qualquer")]
    public void Entrada_invalida_e_recusada(string input)
        => Assert.Throws<ArgumentException>(() => FormPreview.BuildHtml(input));

    [Fact]
    public void Link_com_aspas_nao_quebra_o_atributo()
    {
        var html = FormPreview.BuildHtml("https://a.com/f?x=\"><script>");
        Assert.DoesNotContain("\"><script>", html);
    }

    [Fact]
    public async Task Servidor_entrega_a_pagina()
    {
        using var server = new FormPreviewServer();
        var address = server.Publish("<p>ola</p>");
        using var http = new HttpClient();
        Assert.Equal("<p>ola</p>", await http.GetStringAsync(address));

        server.Publish("<p>nova</p>");
        Assert.Equal("<p>nova</p>", await http.GetStringAsync(address));
    }
}
