using D365Assistant.Core.Services.Tools;
using System.IO;
using System.IO.Compression;
using System.Text;
using Xunit;

namespace D365SupportAssistant.Tests;

public class CustomizationServiceTests
{
    private const string Layout = """<grid name="resultset" object="1" jump="name" select="1" icon="1" preview="1"><row name="result" id="accountid"><cell name="name" width="300" /></row></grid>""";
    private const string Fetch = """<fetch version="1.0" mapping="logical"><entity name="account"><attribute name="name" /><order attribute="name" descending="false" /><attribute name="accountid" /></entity></fetch>""";

    [Fact]
    public void AddColumn_PutsCellAndAttribute()
    {
        var r = CustomizationService.AddColumn(Layout, Fetch, "telephone1", 120)!.Value;
        Assert.Contains("""<cell name="telephone1" width="120" />""", r.Layout);
        Assert.Contains("""<attribute name="telephone1" />""", r.Fetch);
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(r.Fetch, "telephone1").Count);
    }

    [Fact]
    public void AddColumn_ReturnsNullWhenAlreadyInGrid() =>
        Assert.Null(CustomizationService.AddColumn(Layout, Fetch, "Name", 100));

    [Fact]
    public void AddColumn_DoesNotDuplicateFetchAttribute()
    {
        var r = CustomizationService.AddColumn(Layout, Fetch, "accountid", 100)!.Value;
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(r.Fetch, "\"accountid\"").Count);
    }

    private static byte[] Zip(string customizations)
    {
        using var ms = new MemoryStream();
        using (var a = new ZipArchive(ms, ZipArchiveMode.Create, true))
        using (var w = new StreamWriter(a.CreateEntry("customizations.xml").Open(), Encoding.UTF8))
            w.Write(customizations);
        return ms.ToArray();
    }

    [Fact]
    public void RibbonDiff_RoundTrip()
    {
        var zip = Zip("""<ImportExportXml><Entities><Entity><Name>Account</Name><EntityInfo><entity Name="account" /></EntityInfo><RibbonDiffXml><CustomActions /></RibbonDiffXml></Entity></Entities></ImportExportXml>""");
        Assert.Contains("CustomActions", CustomizationService.ReadRibbonDiff(zip));
        var changed = CustomizationService.ReplaceRibbonDiff(zip, "<RibbonDiffXml><RuleDefinitions /></RibbonDiffXml>");
        var diff = CustomizationService.ReadRibbonDiff(changed);
        Assert.Contains("RuleDefinitions", diff);
        Assert.DoesNotContain("CustomActions", diff);
        Assert.Throws<System.Xml.XmlException>(() => CustomizationService.ReplaceRibbonDiff(zip, "<RibbonDiffXml>"));
    }

    [Fact]
    public void ParseCommands_MarksCustomAndListsRules()
    {
        var full = """<RibbonDefinitions><CommandDefinitions><CommandDefinition Id="Mscrm.Save"><EnableRules><EnableRule Id="Mscrm.CanSave" /></EnableRules><DisplayRules /><Actions /></CommandDefinition></CommandDefinitions></RibbonDefinitions>""";
        var diff = """<RibbonDiffXml><CommandDefinitions><CommandDefinition Id="new.Cmd"><EnableRules><EnableRule Id="new.Rule" /></EnableRules><DisplayRules><DisplayRule Id="new.Show" /></DisplayRules><Actions><JavaScriptFunction FunctionName="go" Library="$webresource:x.js" /></Actions></CommandDefinition></CommandDefinitions></RibbonDiffXml>""";
        var cmds = CustomizationService.ParseCommands(full, diff);
        Assert.Equal(2, cmds.Count);
        Assert.True(cmds[0].Custom);
        Assert.Equal("new.Rule", cmds[0].EnableRules);
        Assert.Equal("new.Show", cmds[0].DisplayRules);
        Assert.Equal("go", cmds[0].Actions);
        Assert.Equal("Mscrm.CanSave", cmds[1].EnableRules);
    }
}
