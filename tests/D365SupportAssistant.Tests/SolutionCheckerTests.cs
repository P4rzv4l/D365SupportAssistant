using D365Assistant.Core.Services.Tools;
using System.IO.Compression;
using System.Text;

namespace D365SupportAssistant.Tests;

public class SolutionCheckerTests
{
    private const string Sarif = """
        {"version":"2.1.0","runs":[{
          "tool":{"driver":{"name":"PowerApps Checker","rules":[
            {"id":"il-use-strict-mode","shortDescription":{"text":"Use strict mode"},"helpUri":"https://aka.ms/x","properties":{"severity":"Medium"}}]}},
          "results":[
            {"ruleId":"il-use-strict-mode","level":"warning","message":{"text":"Add 'use strict'"},
             "locations":[{"physicalLocation":{"artifactLocation":{"uri":"WebResources%2Fnew_main.js"},"region":{"startLine":12}}}]},
            {"ruleId":"meta-x","level":"error","message":{"text":"Boom"},"properties":{"severity":"Critical","module":"Account form"}}
          ]}]}
        """;

    [Fact]
    public void ParseSarif_ReadsSeverityRuleLocationAndHelp()
    {
        var issues = SolutionCheckerService.ParseSarif(Sarif);
        Assert.Equal(2, issues.Count);
        Assert.Equal(new CheckerIssue("Medium", "Use strict mode (il-use-strict-mode)", "WebResources/new_main.js", "linha 12", "Add 'use strict'", "https://aka.ms/x"), issues[0]);
        Assert.Equal(("Critical", "meta-x", "Account form"), (issues[1].Severity, issues[1].Rule, issues[1].Component));
    }

    [Fact]
    public void ReadReportZip_ParsesSarifInside()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        using (var w = new StreamWriter(zip.CreateEntry("report.sarif").Open(), Encoding.UTF8))
            w.Write(Sarif);
        Assert.Equal(2, SolutionCheckerService.ReadReportZip(ms.ToArray()).Count);
    }

    [Fact]
    public void TenantOf_ReadsTidFromJwt()
    {
        static string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var token = $"{B64("{\"alg\":\"none\"}")}.{B64("{\"tid\":\"abc-123\",\"x\":\"??>\"}")}.sig";
        Assert.Equal("abc-123", SolutionCheckerService.TenantOf("Bearer " + token));
    }

    [Theory]
    [InlineData("https://org.crm2.dynamics.com", "southamerica")]
    [InlineData("https://org.crm.dynamics.com/", "unitedstates")]
    [InlineData("https://org.crm4.dynamics.com", "europe")]
    public void GeographyFor_MapsRegion(string url, string geo) => Assert.Equal(geo, SolutionCheckerService.GeographyFor(url));
}
