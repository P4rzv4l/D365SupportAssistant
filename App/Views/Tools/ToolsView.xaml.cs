// =============================================================================
//  ToolsView.xaml.cs — Página que hospeda as ferramentas
//  Cada ferramenta tem sua entrada na sidebar (layout "Sidebar agrupada");
//  a MainWindow chama ShowTool(chave) para exibir a ferramenta escolhida.
// =============================================================================

using D365Assistant.ViewModels;
using D365Assistant.Views.Tools.Sections;
using D365Assistant.Views.Theme;
using D365Assistant.Views.Flows.Sections;
using D365Assistant.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;

namespace D365Assistant.Views;

public partial class ToolsView : Page
{
    // Chave (a mesma usada na Tag "Tool:Chave" da sidebar) → painel da ferramenta.
    private readonly Dictionary<string, Border> _tools = [];
    private readonly Grid _panels = new();

    public ToolsView(
        WebResourcesViewModel vm,
        HttpClient http,
        IExternalAuthService auth,
        VaultViewModel vault,
        VaultService vaultService,
        FlowsViewModel flowsVm,
        DependencySearchViewModel dependencyVm,
        SlaViewModel slaVm,
        UserAccessViewModel userAccessVm,
        ConsentTopicsPanelBuilder topicsPanel,
        BulkUpdatePanelBuilder bulkPanel)
    {
        DataContext = vm;
        Title = "Ferramentas";
        Background = AppTheme.Brush(AppTheme.Bg);

        AddTool("WebResources", new WebResourcesPanelBuilder(vm, http, auth, vault, vaultService).Build());
        AddTool("Dependencies", new DependencySearchPanelBuilder(dependencyVm).Build());
        AddTool("Flows", new FlowsPanelBuilder(flowsVm).Build());
        AddTool("Sla", new SlaPanelBuilder(slaVm).Build());
        AddTool("UserAccess", new UserAccessPanelBuilder(userAccessVm).Build());
        AddTool("Inventory", App.Services.GetRequiredService<InventoryPanelBuilder>().Build());
        AddTool("ConsentTopics", topicsPanel.Build());
        AddTool("BulkUpdate", bulkPanel.Build());
        AddTool("Duplicates", DuplicatesPanel.Build());
        AddTool("CompareFiles", CompareFilesPanel.Build());
        AddTool("Converter", ConverterPanel.Build());
        AddTool("FormPreview", FormPreviewPanel.Build());
        AddTool("CodeGen", ProductivityPanels.CodeGen(App.Services.GetRequiredService<CodeGenViewModel>()));
        AddTool("AiAssistant", ProductivityPanels.AiAssistant(App.Services.GetRequiredService<AiAssistantViewModel>()));
        AddTool("History", HistoryPanel.Build());

        var explorer = new D365Assistant.Core.Services.Tools.DataExplorerService(http, auth);
        var bulk = App.Services.GetRequiredService<D365Assistant.Core.Services.Tools.BulkUpdateService>();
        var dv = App.Services.GetRequiredService<D365Assistant.Core.Models.Config.AppSettings>().Dataverse;
        var url = dv.IsConfigured ? dv.Url.TrimEnd('/') : "";
        AddTool("Metadata", MetadataPanel.Build(explorer, bulk, url));
        AddTool("FetchXml", FetchXmlPanel.Build(explorer, bulk, url));
        AddTool("Charts", ChartsPanel.Build(explorer, url));
        AddTool("ImportData", ImportDataPanel.Build(explorer, bulk, url));

        var diag = App.Services.GetRequiredService<DiagnosticsPanels>();
        AddTool("FlowRuns", diag.FlowRuns());
        AddTool("PluginTraces", diag.PluginTraces());
        AddTool("SystemJobs", diag.SystemJobs());
        AddTool("Audit", diag.Audit());

        var alm = new AlmUi(new D365Assistant.Core.Services.Tools.SolutionAlmService(http, auth), vault, vaultService);
        AddTool("SolutionCompare", alm.ComparePanel());
        AddTool("SolutionTransfer", alm.TransferPanel());
        AddTool("SolutionDependencies", alm.DependenciesPanel());
        AddTool("EnvVars", alm.EnvVarsPanel());
        AddTool("SolutionChecker", SolutionCheckerPanel.Build(alm, new D365Assistant.Core.Services.Tools.SolutionCheckerService(http, auth, alm.Svc)));

        var customization = new D365Assistant.Core.Services.Tools.CustomizationService(http, auth, alm.Svc);
        var custom = new CustomizationPanels(customization, alm);
        AddTool("BulkViews", custom.ViewsPanel());
        AddTool("Ribbon", new D365Assistant.Views.Tools.Sections.Ribbon.RibbonStudioPanel(customization, alm, http, auth).Root);

        var admin = new AdminUi(alm, new D365Assistant.Core.Services.Tools.ConfigCopyService(http, auth),
            new D365Assistant.Core.Services.Tools.UserBulkService(http, auth), new D365Assistant.Core.Services.Tools.TemplateService(http, auth));
        AddTool("ConfigCopy", admin.ConfigCopyPanel());
        AddTool("Templates", admin.TemplatesPanel());
        AddTool("UserBulk", admin.UsersPanel());

        Content = new Border { Margin = new Thickness(32, 12, 32, 24), Child = _panels };
    }

    private void AddTool(string key, UIElement content)
    {
        var panel = new Border { Visibility = Visibility.Collapsed, Child = content };
        _panels.Children.Add(panel);
        _tools[key] = panel;
    }

    public void ShowTool(string key)
    {
        foreach (var (k, panel) in _tools)
            panel.Visibility = k == key ? Visibility.Visible : Visibility.Collapsed;
    }
}
