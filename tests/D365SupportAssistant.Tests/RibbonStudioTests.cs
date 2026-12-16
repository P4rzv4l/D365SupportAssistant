using D365Assistant.Core.Services.Settings;
using D365Assistant.Core.Services.Tools;
using D365Assistant.Core.Services.Tools.Ribbon;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Xunit;

namespace D365SupportAssistant.Tests;

public class RibbonStudioTests
{
    internal const string Full = """
        <RibbonDefinitions><RibbonDefinition><UI><Ribbon><Tabs Id="Mscrm.Tabs">
          <Tab Id="Mscrm.HomepageGrid.stk_documento.MainTab" Title="Documentos" Sequence="10"><Groups Id="g">
            <Group Id="Mscrm.HomepageGrid.stk_documento.MainTab.Export" Title="Exportar" Sequence="20"><Controls Id="Mscrm.HomepageGrid.stk_documento.MainTab.Export.Controls">
              <Button Id="Mscrm.HomepageGrid.stk_documento.Import" Command="Mscrm.Import" LabelText="$Resources:x" Sequence="21" TemplateAlias="o2" />
            </Controls></Group>
            <Group Id="Mscrm.HomepageGrid.stk_documento.MainTab.Management" Title="Gerenciar" Sequence="10"><Controls Id="Mscrm.HomepageGrid.stk_documento.MainTab.Management.Controls">
              <Button Id="Mscrm.HomepageGrid.stk_documento.NewRecord" Command="Mscrm.New" LabelText="$Resources:y" Sequence="10" TemplateAlias="o1" />
              <Button Id="Mscrm.HomepageGrid.stk_documento.Edit" Command="Mscrm.Edit" LabelText="Editar" Sequence="11" TemplateAlias="o1" />
              <Button Id="stk.Baixar.Button" Command="stk.Baixar.Command" LabelText="Baixar" Sequence="60" TemplateAlias="o1" />
            </Controls></Group>
          </Groups></Tab>
          <Tab Id="Mscrm.Form.stk_documento.MainTab" Title="Documento" Sequence="10"><Groups Id="f" /></Tab>
        </Tabs></Ribbon></UI>
        <CommandDefinitions>
          <CommandDefinition Id="Mscrm.New"><EnableRules /><DisplayRules><DisplayRule Id="Mscrm.CanCreate" /></DisplayRules><Actions><JavaScriptFunction FunctionName="novo" Library="$webresource:main.js" /></Actions></CommandDefinition>
          <CommandDefinition Id="Mscrm.Edit"><EnableRules><EnableRule Id="Mscrm.One" /></EnableRules><DisplayRules /><Actions /></CommandDefinition>
        </CommandDefinitions>
        <RuleDefinitions><TabDisplayRules /><DisplayRules><DisplayRule Id="Mscrm.CanCreate"><EntityPrivilegeRule PrivilegeType="Create" /></DisplayRule></DisplayRules>
          <EnableRules><EnableRule Id="Mscrm.One"><SelectionCountRule AppliesTo="SelectedEntity" Minimum="1" Maximum="1" /></EnableRule></EnableRules></RuleDefinitions>
        </RibbonDefinition></RibbonDefinitions>
        """;

    internal const string Diff = """
        <RibbonDiffXml>
          <CustomActions><CustomAction Id="stk.Baixar.Button.CustomAction" Location="Mscrm.HomepageGrid.stk_documento.MainTab.Management.Controls._children" Sequence="60">
            <CommandUIDefinition><Button Id="stk.Baixar.Button" Command="stk.Baixar.Command" LabelText="$LocLabels:stk.Baixar.Button.LabelText" Alt="$LocLabels:stk.Baixar.Button.LabelText" Sequence="60" TemplateAlias="o1" /></CommandUIDefinition></CustomAction></CustomActions>
          <Templates><RibbonTemplates Id="Mscrm.Templates" /></Templates>
          <CommandDefinitions><CommandDefinition Id="stk.Baixar.Command"><EnableRules><EnableRule Id="stk.Js" /></EnableRules><DisplayRules /><Actions><JavaScriptFunction FunctionName="STK.baixar" Library="$webresource:stk_doc.js"><CrmParameter Value="SelectedControl" /></JavaScriptFunction></Actions></CommandDefinition></CommandDefinitions>
          <RuleDefinitions><TabDisplayRules /><DisplayRules /><EnableRules><EnableRule Id="stk.Js"><CustomRule FunctionName="STK.ativos" Library="$webresource:stk_doc.js" /></EnableRule></EnableRules></RuleDefinitions>
          <LocLabels><LocLabel Id="stk.Baixar.Button.LabelText"><Titles><Title description="Download" languagecode="1033" /><Title description="Baixar" languagecode="1046" /></Titles></LocLabel></LocLabels>
        </RibbonDiffXml>
        """;

    private static RibbonDraft Draft() => new("stk_documento", Full, Diff);
    private static RibbonNode Group(RibbonDraft d, string title) => d.Tree(RibbonPlace.Grid).Single().Children.Single(g => g.Label == title);
    private static List<string> Ids(RibbonDraft d, string group) => Group(d, group).Children.Select(c => c.Id.Split('.')[^1] == "Button" ? c.Id.Split('.')[^2] : c.Id.Split('.')[^1]).ToList();

    [Fact]
    public void Tree_OrdersGroupsAndMarksOwnButtonsOnce()
    {
        var tab = Draft().Tree(RibbonPlace.Grid).Single();
        Assert.Equal(["Gerenciar", "Exportar"], tab.Children.Select(g => g.Label));
        var buttons = tab.Children[0].Children;
        Assert.Equal(["New Record", "Editar", "Download"], buttons.Select(b => b.Label)); // $Resources cai no Id
        Assert.Equal([false, false, true], buttons.Select(b => b.Mine));
        Assert.Single(Draft().Tree(RibbonPlace.Form));
        Assert.Empty(Draft().Tree(RibbonPlace.SubGrid));
        Assert.Equal(0, Draft().UnplacedCount());
    }

    [Fact]
    public void AddButton_CreatesActionCommandAndLabel_AndUndoRestores()
    {
        var d = Draft();
        Assert.Empty(d.Changes());
        var id = d.AddButton(RibbonPlace.Grid, Group(d, "Exportar"), "Enviar documentação", "stk");
        Assert.Equal("stk.stk_documento.HomepageGrid.EnviarDocumentacao.Button", id);
        var b = Group(d, "Exportar").Children.Last();
        Assert.Equal(("Enviar documentação", 31, true), (b.Label, b.Sequence, b.Mine));
        Assert.True(d.IsMyCommand(b.Command));
        Assert.Equal("o2", (string?)b.Xml.Attribute("TemplateAlias"));
        Assert.Equal(3, d.Changes().Count); // botão, comando e texto

        d.Undo();
        Assert.Empty(d.Changes());
        d.Redo();
        Assert.Equal(3, d.Changes().Count);
        Assert.EndsWith("EnviarDocumentacao2.Button", d.AddButton(RibbonPlace.Grid, Group(d, "Exportar"), "Enviar documentação", "stk"));
    }

    [Fact]
    public void NewSections_FollowSchemaOrder()
    {
        var d = new RibbonDraft("stk_documento", Full, "<RibbonDiffXml />");
        var id = d.AddButton(RibbonPlace.Grid, Group(d, "Gerenciar"), "Teste", "stk");
        var command = Group(d, "Gerenciar").Children.Single(b => b.Id == id).Command;
        d.CreateRule(command, RuleKind.Enable, "stk.Um", XElement.Parse("""<SelectionCountRule AppliesTo="SelectedEntity" Minimum="1" />"""));
        Assert.Equal(["CustomActions", "CommandDefinitions", "RuleDefinitions", "LocLabels"], d.Diff.Elements().Select(e => e.Name.LocalName));
        Assert.Equal(["TabDisplayRules", "DisplayRules", "EnableRules"], d.Diff.Element("RuleDefinitions")!.Elements().Select(e => e.Name.LocalName));
        Assert.Equal(["EnableRules", "DisplayRules", "Actions"], d.FindCommand(command)!.Elements().Select(e => e.Name.LocalName));
    }

    [Fact]
    public void Delete_RemovesOrphanCommandAndLabel_ButKeepsSharedCommand()
    {
        var d = Draft();
        d.Delete("stk.Baixar.Button");
        Assert.DoesNotContain("stk.Baixar", d.DiffXml);

        d = Draft();
        var copy = d.Duplicate(RibbonPlace.Grid, Group(d, "Gerenciar").Children.Last(), "stk");
        Assert.Equal("Baixar", d.GetText(copy, "LabelText", 1046));
        d.Delete("stk.Baixar.Button");
        Assert.True(d.IsMyCommand("stk.Baixar.Command"));
        Assert.Equal("Download", d.GetText(copy, "LabelText", 1033));
    }

    [Fact]
    public void Texts_AreEditedPerLanguage()
    {
        var d = Draft();
        Assert.Equal([1033, 1046], d.Languages("stk.Baixar.Button"));
        d.SetText("stk.Baixar.Button", "LabelText", 1046, "Baixar arquivo");
        Assert.Equal("Download", d.GetText("stk.Baixar.Button", "LabelText", 1033));
        Assert.Equal("Baixar arquivo", d.GetText("stk.Baixar.Button", "LabelText", 1046));
        // Tradução sem texto base: o base é criado junto.
        d.SetText("stk.Baixar.Button", "ToolTipDescription", 1046, "Baixa o documento");
        Assert.Equal("Baixa o documento", d.GetText("stk.Baixar.Button", "ToolTipDescription", 1033));
        Assert.Throws<InvalidOperationException>(() => d.SetText("stk.Baixar.Button", "LabelText", 1033, " "));
        var before = d.Changes().Count;
        d.SetText("stk.Baixar.Button", "LabelText", 1033, "Download"); // igual: não vira mudança
        Assert.Equal(before, d.Changes().Count);
    }

    [Fact]
    public void Move_ReordersWithinAndAcrossGroups()
    {
        var d = Draft();
        Assert.True(d.Move("stk.Baixar.Button", Group(d, "Gerenciar"), "Mscrm.HomepageGrid.stk_documento.NewRecord"));
        Assert.Equal(["Baixar", "NewRecord", "Edit"], Ids(d, "Gerenciar"));

        // 10 e 11 são padrão e estão colados: não há posição exata entre eles.
        Assert.False(d.Move("stk.Baixar.Button", Group(d, "Gerenciar"), "Mscrm.HomepageGrid.stk_documento.Edit"));

        Assert.True(d.Move("stk.Baixar.Button", Group(d, "Exportar"), null));
        Assert.Equal(["Import", "Baixar"], Ids(d, "Exportar"));
        Assert.Equal("o2", (string?)Group(d, "Exportar").Children.Last().Xml.Attribute("TemplateAlias"));
        Assert.Throws<InvalidOperationException>(() => d.Move("Mscrm.HomepageGrid.stk_documento.Edit", Group(d, "Exportar"), null));
    }

    [Fact]
    public void Hide_MarksStandardButton_AndUnhideRestores()
    {
        var d = Draft();
        d.Hide("Mscrm.HomepageGrid.stk_documento.Edit", "stk");
        Assert.True(Group(d, "Gerenciar").Children.Single(b => b.Label == "Editar").Hidden);
        Assert.Single(d.HiddenIds(RibbonPlace.Grid));
        Assert.Empty(d.HiddenIds(RibbonPlace.Form));
        d.Unhide("Mscrm.HomepageGrid.stk_documento.Edit");
        Assert.Empty(d.Changes());
    }

    [Fact]
    public void Commands_StandardIsReadOnlyUntilCopied()
    {
        var d = Draft();
        d.SetCommand("stk.Baixar.Button", "Mscrm.Edit");
        Assert.Throws<InvalidOperationException>(() => d.AddRule("Mscrm.Edit", RuleKind.Display, "Mscrm.CanCreate"));
        var own = d.OwnCommand("stk.Baixar.Button", "stk");
        Assert.Equal(["Mscrm.One"], d.CommandRules(own, RuleKind.Enable)); // trouxe as regras
        d.AddRule(own, RuleKind.Display, "Mscrm.CanCreate");
        d.RemoveRule(own, RuleKind.Enable, "Mscrm.One");
        Assert.Equal(["Mscrm.CanCreate"], d.CommandRules(own, RuleKind.Display));
        Assert.Empty(d.CommandRules(own, RuleKind.Enable));
    }

    [Fact]
    public void Action_ComplexOneIsNotOverwritten()
    {
        var d = Draft();
        Assert.Equal(("STK.baixar", "stk_doc.js"), (d.GetAction("stk.Baixar.Command")!.Function, d.GetAction("stk.Baixar.Command")!.Target));
        d.SetJavaScript("stk.Baixar.Command", "STK.novo", "stk_doc.js", ["PrimaryControl", " "]);
        Assert.Equal(["PrimaryControl"], d.GetAction("stk.Baixar.Command")!.Parameters);

        d.ReplaceXml(Diff.Replace("""<CrmParameter Value="SelectedControl" />""", """<StringParameter Value="x" />"""));
        Assert.False(d.GetAction("stk.Baixar.Command")!.Simple);
        var before = d.DiffXml;
        Assert.Throws<InvalidOperationException>(() => d.SetJavaScript("stk.Baixar.Command", "a", "b", []));
        Assert.Equal(before, d.DiffXml);
    }

    [Fact]
    public void Same_IgnoresFormattingButNotContent()
    {
        Assert.True(RibbonDraft.Same(Diff, XElement.Parse(Diff).ToString(SaveOptions.DisableFormatting)));
        Assert.True(RibbonDraft.Same("<RibbonDiffXml />", "<RibbonDiffXml><CustomActions /><Templates><RibbonTemplates Id=\"Mscrm.Templates\" /></Templates></RibbonDiffXml>"));
        Assert.False(RibbonDraft.Same(Diff, Diff.Replace("Sequence=\"60\"", "Sequence=\"61\"")));
        Assert.Throws<InvalidOperationException>(() => RibbonDraft.ParseDiff("<Outro />"));
    }

    [Fact]
    public void SetText_DoesNotChangeOtherUsesOfTheSameLabel()
    {
        // O mesmo texto no rótulo, no Alt e no título da dica.
        var d = new RibbonDraft("stk_documento", Full, Diff.Replace(" Alt=", " ToolTipTitle=\"$LocLabels:stk.Baixar.Button.LabelText\" Alt="));
        d.SetText("stk.Baixar.Button", "ToolTipTitle", 1033, "Dica longa");
        Assert.Equal("Download", d.GetText("stk.Baixar.Button", "LabelText", 1033));
        Assert.Equal("Dica longa", d.GetText("stk.Baixar.Button", "ToolTipTitle", 1033));
        Assert.Equal("Baixar", d.GetText("stk.Baixar.Button", "ToolTipTitle", 1046)); // as traduções vão junto

        d.SetText("stk.Baixar.Button", "LabelText", 1033, "Get");
        Assert.Equal(("Get", "Dica longa"), (d.GetText("stk.Baixar.Button", "Alt", 1033), d.GetText("stk.Baixar.Button", "ToolTipTitle", 1033)));
        Assert.Equal(2, d.Diff.Element("LocLabels")!.Elements().Count());
    }

    [Fact]
    public void SetText_TranslatingCopyOfStandardButtonDoesNotPublishResourceKey()
    {
        var d = Draft();
        var copy = d.Duplicate(RibbonPlace.Grid, Group(d, "Gerenciar").Children[0], "stk"); // LabelText="$Resources:y"
        d.SetText(copy, "LabelText", 1046, "Novo");
        Assert.Equal("Novo", d.GetText(copy, "LabelText", 1033));
    }

    [Fact]
    public void PublishedCommandAndRule_AreGoneOnceRemovedFromDraft()
    {
        // O ribbon completo do ambiente ainda traz o que a equipe já publicou.
        var full = Full.Replace("<CommandDefinition Id=\"Mscrm.New\">", "<CommandDefinition Id=\"stk.Baixar.Command\" /><CommandDefinition Id=\"Mscrm.New\">")
            .Replace("<EnableRule Id=\"Mscrm.One\"><S", "<EnableRule Id=\"stk.Js\" /><EnableRule Id=\"Mscrm.One\"><S");
        var d = new RibbonDraft("stk_documento", full, Diff);
        var other = d.AddButton(RibbonPlace.Grid, Group(d, "Exportar"), "Outro", "stk");
        d.ReplaceXml(d.DiffXml.Replace("Id=\"stk.Js\"", "Id=\"stk.Outra\""));
        Assert.Null(d.FindRule(RuleKind.Enable, "stk.Js"));
        Assert.DoesNotContain(d.Rules(RuleKind.Enable), r => r.Id == "stk.Js");

        d.Delete("stk.Baixar.Button");
        Assert.DoesNotContain(d.Commands(), c => c.Id == "stk.Baixar.Command");
        Assert.Throws<InvalidOperationException>(() => d.SetCommand(other, "stk.Baixar.Command"));
        d.Undo();
        Assert.NotNull(d.FindCommand("stk.Baixar.Command"));
    }

    [Fact]
    public void HiddenWithoutPlaceInId_IsListedEverywhere()
    {
        var d = Draft();
        d.Hide("contoso.Enviar.Button", "stk");
        Assert.All(Enum.GetValues<RibbonPlace>(), p => Assert.Equal(["contoso.Enviar.Button"], d.HiddenIds(p)));
    }

    [Fact]
    public void Delete_KeepsCommandThatFillsAnotherMenu()
    {
        var d = new RibbonDraft("stk_documento", Full, Diff.Replace("</CustomActions>",
            """<CustomAction Id="m" Location="Mscrm.HomepageGrid.stk_documento.MainTab.Export.Controls._children"><CommandUIDefinition><FlyoutAnchor Id="stk.Menu" Command="Mscrm.Edit" PopulateQueryCommand="stk.Baixar.Command" /></CommandUIDefinition></CustomAction></CustomActions>"""));
        d.Delete("stk.Baixar.Button");
        Assert.True(d.IsMyCommand("stk.Baixar.Command"));
    }

    [Fact]
    public void Action_WithLibraryPathIsNotSimple() =>
        Assert.False(new RibbonDraft("stk_documento", Full, Diff.Replace("$webresource:stk_doc.js\"><Crm", "/_static/x.js\"><Crm")).GetAction("stk.Baixar.Command")!.Simple);

    // ── Simulação ─────────────────────────────────────────────────────────────

    [Fact]
    public void Simulator_HiddenGroupHidesItsButtons()
    {
        var d = Draft();
        d.Hide("Mscrm.HomepageGrid.stk_documento.MainTab.Management", "stk");
        var tab = d.Tree(RibbonPlace.Grid).Single();
        var group = tab.Children.Single(g => g.Label == "Gerenciar");
        Assert.Equal(Verdict.No, RibbonSimulator.Evaluate(d, [tab, group, group.Children[0]], new(RibbonPlace.Grid, 1, "stk_documento")).Verdict);
    }

    private static Verdict Simulate(string steps, RibbonPlace place = RibbonPlace.Grid, int selected = 1)
    {
        var full = $"""<R><CommandDefinitions><CommandDefinition Id="c"><EnableRules><EnableRule Id="r" /></EnableRules></CommandDefinition></CommandDefinitions><RuleDefinitions><EnableRules><EnableRule Id="r">{steps}</EnableRule></EnableRules></RuleDefinitions></R>""";
        return RibbonSimulator.Evaluate(new RibbonDraft("account", full, "<RibbonDiffXml />"), "c", new(place, selected, "account")).Verdict;
    }

    [Theory]
    [InlineData("""<SelectionCountRule AppliesTo="SelectedEntity" Minimum="1" Maximum="1" />""", 1, Verdict.Yes)]
    [InlineData("""<SelectionCountRule AppliesTo="SelectedEntity" Minimum="1" Maximum="1" />""", 0, Verdict.No)]
    [InlineData("""<SelectionCountRule AppliesTo="SelectedEntity" Minimum="1" Maximum="1" />""", 2, Verdict.No)]
    [InlineData("""<SelectionCountRule AppliesTo="SelectedEntity" Minimum="1" />""", 2, Verdict.Yes)]
    [InlineData("""<SelectionCountRule AppliesTo="SelectedEntity" Minimum="5" />""", 2, Verdict.Unknown)]
    [InlineData("""<SelectionCountRule AppliesTo="SelectedEntity" Minimum="1" Maximum="10" />""", 2, Verdict.Unknown)]
    [InlineData("""<CustomRule FunctionName="f" Library="$webresource:x.js" />""", 1, Verdict.Unknown)]
    [InlineData("""<CommandClientTypeRule Type="Modern" InvertResult="true" />""", 1, Verdict.No)]
    [InlineData("""<CustomRule FunctionName="f" Library="x" /><CrmClientTypeRule Type="Outlook" />""", 1, Verdict.No)]
    [InlineData("""<OrRule><Or><CrmClientTypeRule Type="Outlook" /></Or><Or><CrmClientTypeRule Type="Web" /></Or></OrRule>""", 1, Verdict.Yes)]
    [InlineData("""<EntityRule EntityName="contact" AppliesTo="SelectedEntity" />""", 1, Verdict.No)]
    [InlineData("""<RegraQueNaoExiste />""", 1, Verdict.Unknown)]
    [InlineData("", 1, Verdict.Yes)]
    public void Simulator_DecidesOnlyWhatXmlTells(string steps, int selected, Verdict expected) =>
        Assert.Equal(expected, Simulate(steps, selected: selected));

    [Fact]
    public void Simulator_ExplainsTheJavaScriptRule()
    {
        var r = RibbonSimulator.Evaluate(Draft(), "stk.Baixar.Command", new(RibbonPlace.Grid, 1, "stk_documento"));
        Assert.Equal(Verdict.Unknown, r.Verdict);
        Assert.Equal("stk_doc.js", r.Rules.Single().Library);
        Assert.Contains("STK.ativos()", r.Rules.Single().Reason);
    }

    // ── Publicação ────────────────────────────────────────────────────────────

    /// <summary>Dataverse de mentira que guarda o ribbon: a importação muda o que a próxima exportação devolve.</summary>
    private sealed class RibbonServer(string diff) : HttpMessageHandler
    {
        public string Diff = diff;
        public int Imports, IgnoredImports;
        public Func<string, string>? AfterImport;
        public bool Published;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.ToString();
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            HttpResponseMessage Json(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            var id = Guid.NewGuid();

            if (request.Method == HttpMethod.Delete || url.EndsWith("/AddSolutionComponent")) return new(HttpStatusCode.NoContent);
            if (url.EndsWith("/PublishXml")) { Published = true; return new(HttpStatusCode.NoContent); }
            if (request.Method == HttpMethod.Post && url.EndsWith("/solutions"))
            {
                var created = new HttpResponseMessage(HttpStatusCode.NoContent);
                created.Headers.TryAddWithoutValidation("OData-EntityId", $"https://x/solutions({id})");
                return created;
            }
            if (url.EndsWith("/ExportSolutionAsync")) return Json($$"""{"AsyncOperationId":"{{id}}","ExportJobId":"{{id}}"}""");
            if (url.EndsWith("/DownloadSolutionExportData")) return Json($$"""{"ExportSolutionFile":"{{Convert.ToBase64String(SolutionZip(Diff))}}"}""");
            if (url.EndsWith("/ImportSolutionAsync"))
            {
                if (++Imports > IgnoredImports)
                    Diff = CustomizationService.ReadRibbonDiff(Convert.FromBase64String(JsonDocument.Parse(body).RootElement.GetProperty("CustomizationFile").GetString()!));
                Diff = AfterImport?.Invoke(Diff) ?? Diff;
                return Json($$"""{"AsyncOperationId":"{{id}}"}""");
            }
            if (url.Contains("asyncoperations")) return Json("""{"statecode":3,"statuscode":30}""");
            if (url.Contains("RetrieveEntityRibbon")) return Json($$"""{"CompressedEntityXml":"{{Convert.ToBase64String(Zip("RibbonXml.xml", Full))}}"}""");
            if (url.Contains("RetrieveProvisionedLanguages")) return Json("""{"RetrieveProvisionedLanguages":[1033,1046]}""");
            if (url.Contains("organizations")) return Json("""{"value":[{"languagecode":1033}]}""");
            if (url.Contains("EntityDefinitions")) return Json($$"""{"MetadataId":"{{id}}"}""");
            if (url.Contains("publishers")) return Json($$"""{"value":[{"publisherid":"{{id}}"}]}""");
            return Json("""{"value":[]}""");
        }

        private static byte[] SolutionZip(string diff) => Zip(
            "customizations.xml", $"<ImportExportXml><Entities><Entity><Name>stk_documento</Name>{diff}</Entity></Entities></ImportExportXml>",
            "solution.xml", "<ImportExportXml><SolutionManifest><UniqueName>Temp</UniqueName></SolutionManifest></ImportExportXml>");

        private static byte[] Zip(params string[] namesAndTexts)
        {
            using var ms = new MemoryStream();
            using (var a = new ZipArchive(ms, ZipArchiveMode.Create, true))
                for (var i = 0; i < namesAndTexts.Length; i += 2)
                    using (var w = new StreamWriter(a.CreateEntry(namesAndTexts[i]).Open())) w.Write(namesAndTexts[i + 1]);
            return ms.ToArray();
        }
    }

    private static async Task WithServer(Func<RibbonServer, CustomizationService, string, Task> test)
    {
        var host = $"teste-{Guid.NewGuid():N}.local";
        var server = new RibbonServer(Diff);
        var http = new HttpClient(server);
        var svc = new CustomizationService(http, new FakeAuth(), new SolutionAlmService(http, new FakeAuth()) { PollInterval = TimeSpan.Zero });
        try { await test(server, svc, "https://" + host); }
        finally
        {
            var backups = Path.Combine(AppPaths.DataDir, CustomizationService.RibbonArea, host);
            if (Directory.Exists(backups)) Directory.Delete(backups, true);
        }
    }

    [Fact]
    public Task Save_BacksUpPublishesAndVerifies() => WithServer(async (server, svc, url) =>
    {
        var doc = await svc.LoadRibbonAsync(url, " STK_Documento ");
        Assert.Equal(("stk_documento", 1033), (doc.Table, doc.BaseLanguage));
        Assert.Equal([1033, 1046], doc.Languages);
        var draft = new RibbonDraft(doc.Table, doc.FullXml, doc.DiffXml);
        draft.SetText("stk.Baixar.Button", "LabelText", 1046, "Novo texto");

        var result = await svc.SaveRibbonAsync(url, doc, draft.DiffXml, overwrite: false);

        Assert.True(result.Verified);
        Assert.True(server.Published);
        Assert.Equal(1, server.Imports);
        Assert.Contains("Novo texto", server.Diff);
        var backup = File.ReadAllText(CustomizationService.ListVersions(url, doc.Table, CustomizationService.RibbonArea).Single().File);
        Assert.True(RibbonDraft.Same(Diff, backup)); // o backup é o de antes
    });

    [Fact]
    public Task Save_StopsWhenSomeoneElsePublished() => WithServer(async (server, svc, url) =>
    {
        var doc = await svc.LoadRibbonAsync(url, "stk_documento");
        server.Diff = Diff.Replace("\"Baixar\"", "\"Do colega\"");
        await Assert.ThrowsAsync<RibbonConflictException>(() => svc.SaveRibbonAsync(url, doc, doc.DiffXml, overwrite: false));
        Assert.Equal(0, server.Imports);

        // Sobrescrever é possível, e o trabalho do colega fica no backup.
        await svc.SaveRibbonAsync(url, doc, doc.DiffXml, overwrite: true);
        Assert.Equal(1, server.Imports);
        Assert.Contains("Do colega", File.ReadAllText(CustomizationService.ListVersions(url, doc.Table, CustomizationService.RibbonArea).Single().File));
    });

    [Fact]
    public Task Save_DoesNotReimportOverSomeoneWhoPublishedMeanwhile() => WithServer(async (server, svc, url) =>
    {
        var doc = await svc.LoadRibbonAsync(url, "stk_documento");
        server.AfterImport = diff => diff.Replace("\"Baixar\"", "\"Do colega\"");
        var result = await svc.SaveRibbonAsync(url, doc, Diff.Replace("\"Download\"", "\"Meu\""), overwrite: false);
        Assert.False(result.Verified);
        Assert.Equal(1, server.Imports);
        Assert.Contains("Do colega", server.Diff);
    });

    [Theory]
    [InlineData(1, true)]
    [InlineData(9, false)]
    public Task Save_RetriesOnceWhenImportDidNotStick(int ignored, bool verified) => WithServer(async (server, svc, url) =>
    {
        var doc = await svc.LoadRibbonAsync(url, "stk_documento");
        server.IgnoredImports = ignored;
        var result = await svc.SaveRibbonAsync(url, doc, "<RibbonDiffXml />", overwrite: false);
        Assert.Equal(verified, result.Verified);
        Assert.Equal(2, server.Imports);
    });
}
