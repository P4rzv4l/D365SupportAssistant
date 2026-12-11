// =============================================================================
//  MainWindow.xaml.cs — Code-behind da janela principal
// =============================================================================

using D365Assistant.Core.Services;
using D365Assistant.ViewModels;
using D365Assistant.Views;
using D365Assistant.Views.Dialogs;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace D365Assistant;

public partial class MainWindow : Window, INotifyPropertyChanged
{
    private readonly MainViewModel _vm;
    private readonly DashboardViewModel _dashVm;
    private readonly AlertsViewModel _alertsVm;
    private readonly TrackerViewModel _trackerVm;
    private readonly TrackerHistoryViewModel _trackerHistoryVm;
    private readonly AIViewModel _aiVm;
    private readonly WebResourcesViewModel _webResourcesVm;
    private readonly TodoViewModel _todoVm;
    private readonly NotesViewModel _notesVm;
    private readonly IDataverseService _dataverse;
    private readonly VaultViewModel _vaultVm;  // ← instância única compartilhada

    private string _userName = "Carregando...";
    public string UserName
    {
        get => _userName;
        set { _userName = value; OnPropertyChanged(); }
    }

    private Button? _activeNavBtn;
    private readonly Dictionary<string, Page> _pages = [];

    public MainWindow(
        MainViewModel vm,
        DashboardViewModel dashVm,
        AlertsViewModel alertsVm,
        TrackerViewModel trackerVm,
        TrackerHistoryViewModel trackerHistoryVm,
        AIViewModel aiVm,
        WebResourcesViewModel webResourcesVm,
        TodoViewModel todoVm,
        NotesViewModel notesVm,
        IDataverseService dataverse)
    {
        InitializeComponent();
        VersionText.Text = $"Grimório v{D365Assistant.Views.EasterEgg.Grimoire.Version}";

        DataContext = this;
        _vm = vm;
        _dashVm = dashVm;
        _alertsVm = alertsVm;
        _trackerVm = trackerVm;
        _trackerHistoryVm = trackerHistoryVm;
        _aiVm = aiVm;
        _webResourcesVm = webResourcesVm;
        _todoVm = todoVm;
        _notesVm = notesVm;
        _dataverse = dataverse;

        _vm.DataRefreshed += OnDataRefreshed;
        _vm.MonitorError += OnMonitorError;

        // Auth interna (tenant fixo do appsettings)
        var auth = App.Services.GetRequiredService<IAuthService>();
        auth.DeviceCodeRequired += OnDeviceCodeRequired;

        // Auth externa (qualquer ambiente de cliente)
        var externalAuth = App.Services.GetRequiredService<IExternalAuthService>();
        externalAuth.DeviceCodeRequired += OnExternalDeviceCodeRequired;

        // Vault — instância única compartilhada entre as telas Vault e Tools
        _vaultVm = App.Services.GetRequiredService<VaultViewModel>();
        _vaultVm.RequestUnlockDialog += isSetup => OnVaultUnlockRequested(isSetup);

        // Sem monitoramento o grupo Suporte fica esmaecido (continua clicável).
        if (!_vm.IsMonitoringEnabled)
            SupportGroup.Opacity = 0.5;

        // Modo toolbox (sem CRM): abre direto nas Ferramentas, sem login nem polling.
        if (_vm.IsMonitoringEnabled)
            NavigateTo("Dashboard", BtnDashboard);
        else
            NavigateTo("Tool:Dependencies", BtnDependencies);

        Loaded += async (_, _) =>
        {
            await _vm.StartMonitoringAsync();
            if (_vm.IsMonitoringEnabled)
                await LoadUserAsync();
            else
                UserName = Environment.UserName;
        };

        var uiTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1),
        };
        uiTimer.Tick += (_, _) => UpdateTopBar();
        uiTimer.Start();
    }

    // ── Navegação ─────────────────────────────────────────────────────────────
    // Trilha do cabeçalho por destino: (grupo, título da página).
    private static readonly Dictionary<string, (string Group, string Title)> Breadcrumbs = new()
    {
        ["Tool:Dependencies"] = ("Análise", "Busca de dependências"),
        ["Tool:UserAccess"] = ("Análise", "Comparar permissões"),
        ["Tool:Inventory"] = ("Análise", "Inventário do ambiente"),
        ["Tool:Sla"] = ("Análise", "SLA"),
        ["Tool:ConsentTopics"] = ("Análise", "Tópicos de consentimento"),
        ["Tool:Duplicates"] = ("Dados", "Duplicados"),
        ["Tool:CompareFiles"] = ("Dados", "Comparar arquivos"),
        ["Tool:Converter"] = ("Dados", "Conversor"),
        ["Tool:Metadata"] = ("Dados", "Metadados"),
        ["Tool:FetchXml"] = ("Dados", "FetchXML"),
        ["Tool:Charts"] = ("Dados", "Gráficos rápidos"),
        ["Tool:ImportData"] = ("Dados", "Importar dados"),
        ["Tool:BulkUpdate"] = ("Ferramentas", "Edição em massa"),
        ["Tool:WebResources"] = ("Ferramentas", "Web resources"),
        ["Tool:Flows"] = ("Ferramentas", "Fluxos"),
        ["Tool:FormPreview"] = ("Ferramentas", "Pré-visualizar formulário"),
        ["Tool:Ribbon"] = ("Ferramentas", "Ribbon e comandos"),
        ["Tool:BulkViews"] = ("Ferramentas", "Views em massa"),
        ["Vault"] = ("Ferramentas", "Cofre"),
        ["Tool:SolutionCompare"] = ("Soluções e ALM", "Comparar soluções"),
        ["Tool:SolutionTransfer"] = ("Soluções e ALM", "Exportar / importar"),
        ["Tool:SolutionDependencies"] = ("Soluções e ALM", "Dependências da solução"),
        ["Tool:EnvVars"] = ("Soluções e ALM", "Variáveis e conexões"),
        ["Tool:SolutionChecker"] = ("Soluções e ALM", "Saúde da solução"),
        ["Tool:ConfigCopy"] = ("Soluções e ALM", "Copiar configuração"),
        ["Tool:Templates"] = ("Soluções e ALM", "Modelos de email e Word"),
        ["Tool:UserBulk"] = ("Análise", "Usuários em lote"),
        ["Tool:FlowRuns"] = ("Diagnóstico", "Falhas de fluxos"),
        ["Tool:PluginTraces"] = ("Diagnóstico", "Plugin Trace Log"),
        ["Tool:SystemJobs"] = ("Diagnóstico", "System jobs"),
        ["Tool:Audit"] = ("Diagnóstico", "Auditoria de registro"),
        ["Tool:CodeGen"] = ("Produtividade", "Gerar código"),
        ["Tool:AiAssistant"] = ("Produtividade", "Assistente de IA"),
        ["Tool:History"] = ("Produtividade", "Histórico e favoritos"),
        ["Todo"] = ("Produtividade", "Tarefas"),
        ["Notes"] = ("Produtividade", "Notas"),
        ["Dashboard"] = ("Suporte", "Chamados"),
        ["Tracker"] = ("Suporte", "Tracker"),
        ["TrackerHistory"] = ("Suporte", "Histórico do tracker"),
        ["Alerts"] = ("Suporte", "Alertas"),
        ["AI"] = ("Suporte", "IA (Gemini)"),
        ["Settings"] = ("", "Configurações"),
    };

    private void NavBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag)
        {
            NavigateTo(tag, btn);
            if (tag == "Dashboard") CountSecretClick();
        }
    }

    // 🤫 10 cliques seguidos em "Chamados" (até 1,5 s entre um e outro) abrem as cartas do suporte.
    private int _secretClicks;
    private DateTime _lastSecretClick;

    private void CountSecretClick()
    {
        var now = DateTime.Now;
        _secretClicks = (now - _lastSecretClick).TotalSeconds <= 1.5 ? _secretClicks + 1 : 1;
        _lastSecretClick = now;
        if (_secretClicks < 10) return;
        _secretClicks = 0;
        D365Assistant.Views.EasterEgg.Grimoire.Reveal();
    }

    // 🤫 Clicar no livro mostra 5 runas embaralhadas; tocá-las na ordem G R I M O (o nome do livro) lança o feitiço.
    private static readonly string[] RuneOrder = ["ᚷ", "ᚱ", "ᛁ", "ᛗ", "ᛟ"];
    private int _runeStep;

    private void Book_Click(object sender, MouseButtonEventArgs e)
    {
        if (RuneRow.Children.Count == 0)
            foreach (var r in new[] { "ᛗ", "ᚱ", "ᛟ", "ᚷ", "ᛁ" })
            {
                var rune = new TextBlock { Text = r, FontFamily = new FontFamily("Segoe UI Symbol"), FontSize = 15, Margin = new Thickness(0, 0, 9, 0), Cursor = Cursors.Hand };
                rune.MouseLeftButtonUp += Rune_Click;
                RuneRow.Children.Add(rune);
            }
        _runeStep = 0;
        DimRunes();
        RuneRow.Visibility = RuneRow.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Rune_Click(object sender, MouseButtonEventArgs e)
    {
        var rune = (TextBlock)sender;
        if (rune.Text != RuneOrder[_runeStep]) { _runeStep = 0; DimRunes(); return; }
        rune.Foreground = new SolidColorBrush(D365Assistant.Views.Theme.AppTheme.Accent);
        rune.Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = D365Assistant.Views.Theme.AppTheme.Accent, ShadowDepth = 0, BlurRadius = 12 };
        if (++_runeStep < RuneOrder.Length) return;
        _runeStep = 0;
        RuneRow.Visibility = Visibility.Collapsed;
        D365Assistant.Views.EasterEgg.Grimoire.Reveal(spell: true);
    }

    private void DimRunes()
    {
        foreach (TextBlock r in RuneRow.Children) { r.Foreground = new SolidColorBrush(D365Assistant.Views.Theme.AppTheme.TextMuted); r.Effect = null; }
    }

    private void NavigateTo(string target, Button? btn)
    {
        // "Tool:Chave" abre a página de ferramentas já na ferramenta pedida.
        var pageName = target.StartsWith("Tool:") ? "Tools" : target;

        if (!_pages.TryGetValue(pageName, out var page))
        {
            page = pageName switch
            {
                "Dashboard" => new DashboardView(_dashVm, _trackerVm, this),
                "Tracker" => new TrackerView(_trackerVm, _trackerHistoryVm),
                "Notes" => new NotesView(_notesVm),
                "TrackerHistory" => new TrackerHistoryView(_trackerHistoryVm),
                "Alerts" => new AlertsView(_alertsVm),
                "AI" => new AIView(_aiVm),
                "Tools" => new ToolsView(
                                       _webResourcesVm,
                                       App.Services.GetRequiredService<System.Net.Http.HttpClient>(),
                                       App.Services.GetRequiredService<IExternalAuthService>(),
                                       _vaultVm,
                                       App.Services.GetRequiredService<VaultService>(),
                                       App.Services.GetRequiredService<FlowsViewModel>(),
                                       App.Services.GetRequiredService<DependencySearchViewModel>(),
                                       App.Services.GetRequiredService<SlaViewModel>(),
                                       App.Services.GetRequiredService<UserAccessViewModel>(),
                                       App.Services.GetRequiredService<D365Assistant.Views.Tools.Sections.ConsentTopicsPanelBuilder>(),
                                       App.Services.GetRequiredService<D365Assistant.Views.Tools.Sections.BulkUpdatePanelBuilder>()),
                "Todo" => new TodoView(_todoVm),
                "Vault" => new VaultView(_vaultVm),
                "Settings" => new SettingsView(App.Services.GetRequiredService<SettingsViewModel>()),
                _ => new DashboardView(_dashVm, _trackerVm, this),
            };
            _pages[pageName] = page;
        }

        if (page is ToolsView tools && target.StartsWith("Tool:"))
            tools.ShowTool(target["Tool:".Length..]);

        MainFrame.Navigate(page);

        var crumb = Breadcrumbs.TryGetValue(target, out var c) ? c : (Group: "", Title: page.Title ?? "");
        BreadcrumbGroup.Text = string.IsNullOrEmpty(crumb.Group) ? "" : crumb.Group + " /  ";
        BreadcrumbPage.Text = crumb.Title;

        if (_activeNavBtn != null)
            _activeNavBtn.Style = (Style)FindResource("SidebarBtn");

        if (btn != null)
        {
            btn.Style = (Style)FindResource("SidebarBtnActive");
            _activeNavBtn = btn;
        }
    }

    // ── TopBar ────────────────────────────────────────────────────────────────

    private void UpdateTopBar()
    {
        ClockText.Text = _vm.ClockText;
        NextCycleText.Text = _vm.NextCycleText;
        StatusText.Text = _vm.StatusText;
        StatusBarText.Text = _vm.StatusBarText;

        try
        {
            var color = (Color)ColorConverter.ConvertFromString(_vm.StatusDotColor);
            StatusDot.Fill = new SolidColorBrush(color);
        }
        catch { }

        if (_vm.AlertBadgeCount > 0)
        {
            AlertBadge.Visibility = Visibility.Visible;
            AlertBadgeCount.Text = _vm.AlertBadgeCount > 99 ? "99+" : _vm.AlertBadgeCount.ToString();
        }
        else
        {
            AlertBadge.Visibility = Visibility.Collapsed;
        }

        if (_trackerVm.IsRunning && !string.IsNullOrEmpty(_trackerVm.ActiveTicket))
        {
            TimerStatusPanel.Visibility = Visibility.Visible;
            TimerTicketText.Text = _trackerVm.ActiveTicket;
            TimerElapsedText.Text = _trackerVm.TimerDisplay;
        }
        else
        {
            TimerStatusPanel.Visibility = Visibility.Collapsed;
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    // ── Device Flow — auth interna (tenant fixo) ──────────────────────────────

    private void OnDeviceCodeRequired(object? sender, DeviceCodeEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo(e.VerificationUrl)
                { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warning("Não foi possível abrir o browser: {Error}", ex.Message);
        }

        Dispatcher.Invoke(() =>
        {
            MessageBox.Show(
                $"Login necessário com sua conta Microsoft.\n\n" +
                $"O browser foi aberto automaticamente.\n\n" +
                $"Digite este código na página:\n\n" +
                $"          {e.UserCode}\n\n" +
                $"(URL: {e.VerificationUrl})",
                "Autenticação — Grimório",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        });
    }

    // ── Device Flow — auth externa (ambientes de cliente) ─────────────────────

    private void OnExternalDeviceCodeRequired(object? sender, DeviceCodeEventArgs e)
    {
        Dispatcher.Invoke(() =>
        {
            var dialog = new ExternalAuthDialog(e.UserCode, e.VerificationUrl, e.Message);
            dialog.Owner = this;
            dialog.ShowDialog();
        });
    }

    // ── Vault — desbloqueio sob demanda (ex: ao abrir Comparador de Ambientes) ─

    private void OnVaultUnlockRequested(bool isSetup)
    {
        Dispatcher.Invoke(() =>
        {
            var dialog = new VaultUnlockDialog(this, isSetup);
            if (dialog.ShowDialog() == true && dialog.Password != null)
                _vaultVm.PerformUnlock(dialog.Password, isSetup);
        });
    }

    // ── Eventos do Orchestrator ───────────────────────────────────────────────

    private void OnDataRefreshed(object? sender, CycleCompletedEventArgs e)
    {
        _dashVm.UpdateData(e.Snapshots, e.Snapshots.Count(s =>
            (DateTime.UtcNow - s.FirstSeenAt.ToUniversalTime()).TotalHours < 24));
        _notesVm.UpdateIncidents(e.Snapshots);
        if (e.Alerts.Count > 0)
            _alertsVm.AddAlerts(e.Alerts);
    }

    private void OnMonitorError(object? sender, string error)
    {
        if (error.Contains("401") || error.Contains("AADSTS") ||
            error.Contains("Unauthorized") || error.Contains("token"))
        {
            MessageBox.Show(
                $"Erro de autenticação com o Dynamics 365:\n\n{error}\n\n" +
                "Verifique:\n" +
                "• Configurações no appsettings.json\n" +
                "• Delete o cache de token em Configurações",
                "Erro de Autenticação",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    // ── Acesso público para as Views ──────────────────────────────────────────

    public void QuickStartTimer(string ticketId, string title)
    {
        _trackerVm.TicketInput = ticketId;
        _trackerVm.StartCommand.Execute(null);
        NavigateTo("Tracker", BtnTracker);
    }

    public void OpenAIForTicket(string ticketId)
    {
        _aiVm.TicketInput = ticketId;
        NavigateTo("AI", BtnAI);
        _aiVm.AnalyzeCommand.Execute(null);
    }

    // ── Fechar ────────────────────────────────────────────────────────────────

    private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
    {
        _vm.StopMonitoring();
        Log.Information("D365 Assistant encerrado.");
    }

    private async Task LoadUserAsync()
    {
        try
        {
            var who = await _dataverse.WhoAmIAsync();
            var fullName = await _dataverse.GetUserFullNameAsync(who.UserId);
            UserName = string.IsNullOrEmpty(fullName) ? "Usuário" : fullName;
        }
        catch (Exception ex)
        {
            Log.Warning("Erro ao carregar usuário: {Error}", ex.Message);
            UserName = "Usuário";
        }
    }

    // ── Paleta de comandos (Ctrl+K) ──────────────────────────────────────────

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.K && System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control)
        {
            OpenPalette();
            e.Handled = true;
        }
    }

    private void OpenPalette_Click(object sender, RoutedEventArgs e) => OpenPalette();

    private void OpenPalette()
    {
        var cfg = App.Services.GetRequiredService<D365Assistant.Core.Models.Config.AppSettings>();
        new CommandPalette(this, SidebarTools(),
            App.Services.GetRequiredService<D365Assistant.Core.Services.Tools.BulkUpdateService>(),
            cfg.Dataverse.IsConfigured ? cfg.Dataverse.Url : "").Show();
    }

    /// <summary>Abre a tela da sidebar com essa Tag (para quem não tem o botão em mãos, ex.: histórico).</summary>
    public void Go(string tag)
    {
        Button? Find(DependencyObject node) => node is Button { Tag: string t } b && t == tag ? b
            : LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>().Select(Find).FirstOrDefault(x => x is not null);
        NavigateTo(tag, Find(NavList));
    }

    /// <summary>Cada botão da sidebar (Tag = destino) vira um item, com o grupo de onde ele está.</summary>
    private List<PaletteItem> SidebarTools()
    {
        var items = new List<PaletteItem>();
        var navGroup = FindResource("NavGroup");
        var navIcon = FindResource("NavIcon");
        var group = "";
        void Walk(DependencyObject node)
        {
            if (node is TextBlock tb && tb.Style == navGroup) { group = tb.Text; return; }
            if (node is Button { Tag: string tag } btn && btn.Content is Panel p)
            {
                var texts = p.Children.OfType<TextBlock>().ToList();
                var title = texts.FirstOrDefault(t => t.Style != navIcon)?.Text ?? tag;
                var glyph = texts.FirstOrDefault(t => t.Style == navIcon)?.Text ?? "";
                var g = group.Length == 0 ? "" : char.ToUpper(group[0]) + group[1..].ToLowerInvariant();
                items.Add(new PaletteItem(glyph, title, g, () => NavigateTo(tag, btn)));
                return;
            }
            foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>()) Walk(child);
        }
        Walk(NavList);
        group = "";
        Walk(BtnSettings);
        return items;
    }

    // A sidebar é a única navegação: sem histórico, o "voltar" do mouse/Alt+← não
    // troca a tela sem atualizar a sidebar e a trilha.
    private void MainFrame_Navigated(object sender, System.Windows.Navigation.NavigationEventArgs e)
    {
        while (MainFrame.CanGoBack) MainFrame.RemoveBackEntry();
    }
}
