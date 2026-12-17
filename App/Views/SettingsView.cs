// =============================================================================
//  SettingsView.cs — Tela "Configurações".
//  Menu de assuntos à esquerda, um assunto por vez à direita e a barra de salvar
//  fixa embaixo. Cada conexão tem um botão de teste com a resposta ao lado; o
//  que só interessa a quem administra fica em "Opções avançadas".
// =============================================================================

using D365Assistant.Core.Models.Config;
using D365Assistant.Core.Services.Ai;
using D365Assistant.Core.Services.Settings;
using D365Assistant.ViewModels;
using D365Assistant.Views.Dialogs;
using D365Assistant.Views.Theme;
using D365Assistant.Views.Tools.Components;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using static D365Assistant.Views.Tools.Components.ModernUi;

namespace D365Assistant.Views;

public partial class SettingsView : Page
{
    private static readonly (SettingsSection Id, string Glyph, string Title)[] Sections =
    [
        (SettingsSection.Usage, "", "Uso do app"),
        (SettingsSection.Environment, "", "Ambiente"),
        (SettingsSection.Ai, "", "Inteligência artificial"),
        (SettingsSection.Alerts, "", "Avisos e Teams"),
        (SettingsSection.Accounts, "", "Contas e dados"),
    ];

    private const string FlowHelp = "https://support.microsoft.com/office/create-incoming-webhooks-with-workflows-for-microsoft-teams-8ae491c7-0394-4861-ba59-055e33f75498";

    private readonly SettingsViewModel _vm;
    private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly Dictionary<SettingsSection, UIElement> _content = [];
    private readonly Dictionary<SettingsSection, ToggleButton> _nav = [];
    private readonly List<Action> _errorUpdates = [];

    public SettingsView(SettingsViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        Title = "Configurações";
        Background = AppTheme.Brush(AppTheme.Bg);

        _content[SettingsSection.Usage] = UsageSection();
        _content[SettingsSection.Environment] = EnvironmentSection();
        _content[SettingsSection.Ai] = AiSection();
        _content[SettingsSection.Alerts] = AlertsSection();
        _content[SettingsSection.Accounts] = AccountsSection();

        var nav = new StackPanel { Width = 216, Margin = new Thickness(32, 20, 0, 0) };
        foreach (var (id, glyph, title) in Sections)
        {
            var icon = Icon(glyph, 15, AppTheme.TextSub);
            icon.Width = 26;
            var item = new ToggleButton
            {
                Template = NavTemplate,
                Cursor = Cursors.Hand,
                Margin = new Thickness(0, 0, 0, 4),
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children = { icon, new TextBlock { Text = title, FontSize = 13, Foreground = AppTheme.Brush(AppTheme.Text), VerticalAlignment = VerticalAlignment.Center } },
                },
            };
            AutomationProperties.SetName(item, title);
            item.Click += (_, _) => Show(id);
            _nav[id] = item;
            nav.Children.Add(item);
        }

        var root = new DockPanel();
        var bar = SaveBar();
        DockPanel.SetDock(bar, Dock.Bottom);
        DockPanel.SetDock(nav, Dock.Left);
        root.Children.Add(bar);
        root.Children.Add(nav);
        root.Children.Add(_scroll);
        Content = root;

        vm.ErrorsChanged += () => _errorUpdates.ForEach(u => u());
        vm.ShowSection += Show;
        vm.RestartNeeded += AskRestart;
        // Sem bloquear o login: ele continua esperando enquanto a pessoa digita o código.
        vm.DeviceCodeRequired += e => Dispatcher.BeginInvoke(() =>
        {
            Open(e.VerificationUrl);
            new ExternalAuthDialog(e.UserCode, e.VerificationUrl, e.Message) { Owner = Window.GetWindow(this) }.Show();
        });
        Loaded += (_, _) => vm.ShowLastTeamsError(); // a página fica em cache e um aviso pode ter falhado depois

        Show(SettingsSection.Usage);
    }

    private void Show(SettingsSection id)
    {
        foreach (var (key, item) in _nav) item.IsChecked = key == id;
        _scroll.Content = _content[id];
        _scroll.ScrollToTop();
    }

    // ── Uso do app ────────────────────────────────────────────────────────────

    private UIElement UsageSection()
    {
        var monitoring = Switch("Monitorar chamados do CRM",
            "Ligado, mostra Dashboard e Alertas e busca os seus chamados. Desligado, o app abre direto nas ferramentas, sem pedir login.",
            nameof(_vm.MonitoringEnabled));

        var numbers = Columns(
            Labeled("Buscar chamados a cada (minutos)", Text(nameof(_vm.PollInterval)), nameof(_vm.PollInterval)),
            Labeled("Avisar quando faltar para o SLA (horas)", Text(nameof(_vm.SlaWarning)), nameof(_vm.SlaWarning)),
            Labeled("Avisar chamado parado há (horas)", Text(nameof(_vm.StaleHours)), nameof(_vm.StaleHours)));
        var go = LinkButton("Configurar o ambiente", () => Show(SettingsSection.Environment));

        return SectionPage("Uso do app", "Escolha como o Grimório trabalha. As ferramentas funcionam nos dois modos.",
            Panel(monitoring),
            When(() => _vm.MonitoringEnabled, Panel(Stack(Title("Prazos"), Spaced(numbers, 8), go)), nameof(_vm.MonitoringEnabled)));
    }

    // ── Ambiente ──────────────────────────────────────────────────────────────

    private UIElement EnvironmentSection()
    {
        var url = Text(nameof(_vm.DataverseUrl), "https://empresa.crm2.dynamics.com");
        url.LostFocus += (_, _) => _vm.DataverseUrl = SettingsRules.NormalizeEnvironment(_vm.DataverseUrl);

        var device = Switch("Entrar digitando um código",
            "Use se o login pelo navegador não abrir, por exemplo em acesso remoto. Muitas empresas bloqueiam este tipo de login.", nameof(_vm.UseDeviceCode));

        return SectionPage("Ambiente do Dynamics 365",
            "É o ambiente padrão das ferramentas e onde os chamados são buscados. Nas ferramentas você ainda pode usar qualquer outro.",
            Panel(Stack(
                Labeled("Endereço do ambiente", url, nameof(_vm.DataverseUrl), "Abra o Dynamics no navegador, copie o endereço e cole aqui inteiro. Exemplo: https://empresa.crm2.dynamics.com"),
                Labeled("Seu usuário no ambiente (ID)", Text(nameof(_vm.UserId)), nameof(_vm.UserId), "Preenchido sozinho quando você entra. Só é usado para buscar os seus chamados."),
                Test("Entrar e testar", _vm.TestEnvironmentCommand, _vm.TestEnvironmentCancelCommand, nameof(_vm.EnvironmentNotice),
                    Command("Trocar de conta", _vm.SwitchAccountCommand)))),
            Advanced(Stack(
                Columns(
                    Labeled("Tenant ID", Text(nameof(_vm.TenantId)), nameof(_vm.TenantId), "Vazio usa a organização da sua conta. Preencha se você entra como convidado."),
                    Labeled("App ID (Client ID)", Text(nameof(_vm.ClientId)), nameof(_vm.ClientId), "Vazio usa o aplicativo padrão da Microsoft."),
                    Labeled("Versão da API", Text(nameof(_vm.ApiVersion)), nameof(_vm.ApiVersion))),
                device), nameof(_vm.TenantId), nameof(_vm.ClientId), nameof(_vm.ApiVersion)));
    }

    // ── Inteligência artificial ───────────────────────────────────────────────

    private UIElement AiSection()
    {
        var providers = Choice(AiProviders.All.Select(p => (p.Id, p.Name)), () => _vm.AiProvider, v => _vm.AiProvider = v, nameof(_vm.AiProvider));
        var hint = Hint("", 12);
        hint.Margin = new Thickness(2, 0, 0, 16);
        Live(() => hint.Text = AiProviders.Get(_vm.AiProvider).Hint, nameof(_vm.AiProvider));

        var preset = new ComboBox { ItemsSource = AiProviders.Presets, DisplayMemberPath = nameof(AiPreset.Name), FontSize = 13, MinHeight = 36 };
        preset.SelectionChanged += (_, _) => { if (preset.SelectedItem is AiPreset p) _vm.AiBaseUrl = p.BaseUrl; };
        bool IsCustom() => _vm.AiProvider == AiProviders.Custom;
        var custom = When(IsCustom, Columns(
            Labeled("Serviço", preset, null, "Escolha para preencher o endereço, ou digite o seu ao lado."),
            Labeled("Endereço", Text(nameof(_vm.AiBaseUrl)), nameof(_vm.AiBaseUrl))), nameof(_vm.AiProvider));

        var getKey = LinkButton("Criar ou ver minha chave", () => Open(AiProviders.Get(_vm.AiProvider).KeyUrl));

        var model = new ComboBox { IsEditable = true, ItemsSource = _vm.AiModels, FontSize = 13, MinHeight = 36, IsTextSearchEnabled = false };
        model.SetBinding(ComboBox.TextProperty, new Binding(nameof(_vm.AiModel)) { Source = _vm, Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });

        return SectionPage("Inteligência artificial",
            "Usada na Análise com IA e no Assistente de IA. Escolha o provedor, cole a chave e conecte. Cada provedor guarda a sua própria chave.",
            Panel(Stack(
                providers, hint, custom,
                Labeled("Chave da API", Secret(nameof(_vm.AiKey)), nameof(_vm.AiKey), "Fica criptografada neste computador, só para o seu usuário do Windows."),
                When(() => !IsCustom(), getKey, nameof(_vm.AiProvider)),
                Labeled("Modelo", model, nameof(_vm.AiModel), "Ao conectar, a lista mostra os modelos que a sua chave pode usar."),
                Test("Conectar", _vm.ConnectAiCommand, _vm.ConnectAiCancelCommand, nameof(_vm.AiNotice)))),
            Panel(Switch("Analisar sozinho os alertas mais críticos",
                "A cada busca, envia até 3 chamados para a IA. Só funciona com o monitoramento ligado.", nameof(_vm.AiAutoAnalyze))),
            Note("O texto que você analisa, inclusive dados de chamados e clientes, é enviado ao provedor escolhido. Confira se a sua empresa permite."));
    }

    // ── Avisos e Teams ────────────────────────────────────────────────────────

    private UIElement AlertsSection()
    {
        var windows = Stack(
            Switch("Mostrar avisos no Windows", "Aparecem no canto da tela quando há um alerta novo.", nameof(_vm.DesktopEnabled)),
            Spaced(Test("Enviar teste", _vm.TestDesktopCommand, null, nameof(_vm.DesktopNotice)), 14));

        var target = Choice(
            [(SettingsViewModel.TeamsOff, "Não enviar"), (NotifyConfig.ToWebhook, "Canal ou chat"), (NotifyConfig.ToPerson, "Uma pessoa"), (NotifyConfig.ToMe, "Para mim")],
            () => _vm.TeamsTarget, v => _vm.TeamsTarget = v, nameof(_vm.TeamsTarget));

        var webhook = Stack(
            Steps("No Teams, abra Fluxos de trabalho (Workflows), pelo menu (...) do canal ou do chat.",
                "Procure \"webhook\" e escolha \"Enviar alertas de webhook para um canal\" ou \"para um chat\". Os modelos de pessoas específicas não servem, pois exigem login.",
                "Salve, copie a URL do webhook e cole aqui."),
            Labeled("Link do fluxo", Secret(nameof(_vm.TeamsWebhook)), nameof(_vm.TeamsWebhook), "Quem tem este link consegue postar no canal, por isso ele fica criptografado."),
            LinkButton("Ver o passo a passo da Microsoft", () => Open(FlowHelp)));

        var person = Stack(
            Hint("A mensagem sai da sua conta, como se você tivesse escrito para a pessoa.", 12),
            Spaced(Labeled("E-mail de quem recebe", Text(nameof(_vm.TeamsRecipient), "maria@empresa.com"), nameof(_vm.TeamsRecipient)), 12, 12));
        var me = Spaced(Hint("A mensagem vai para a sua conversa com você mesmo. O Teams não costuma notificar mensagem sua; para ser avisado na hora, deixe os avisos do Windows ligados.", 12), 0, 12);
        bool Graph() => _vm.TeamsTarget is NotifyConfig.ToPerson or NotifyConfig.ToMe;
        var consent = Spaced(Hint("No primeiro teste o navegador pede o seu login e a permissão para enviar mensagens. Algumas empresas exigem aprovação do TI; nesse caso, ou em nuvens de governo e da China, use \"Canal ou chat\".", 12), 0, 14);

        var teams = Stack(
            Title("Microsoft Teams"), Spaced(Hint("Escolha para onde os alertas vão.", 12), 0, 12), target,
            When(() => _vm.TeamsTarget == NotifyConfig.ToWebhook, webhook, nameof(_vm.TeamsTarget)),
            When(() => _vm.TeamsTarget == NotifyConfig.ToPerson, person, nameof(_vm.TeamsTarget)),
            When(() => _vm.TeamsTarget == NotifyConfig.ToMe, me, nameof(_vm.TeamsTarget)),
            When(Graph, consent, nameof(_vm.TeamsTarget)),
            When(() => _vm.TeamsTarget != SettingsViewModel.TeamsOff,
                Test("Enviar teste", _vm.TestTeamsCommand, _vm.TestTeamsCancelCommand, nameof(_vm.TeamsNotice),
                    When(Graph, Command("Trocar de conta", _vm.SignOutTeamsCommand), nameof(_vm.TeamsTarget))),
                nameof(_vm.TeamsTarget)));

        var advanced = Advanced(Columns(
            Labeled("App ID do Teams", Text(nameof(_vm.TeamsClientId)), nameof(_vm.TeamsClientId), "Vazio usa o aplicativo da Microsoft. Preencha se o TI registrou um para vocês."),
            Labeled("Tenant ID do Teams", Text(nameof(_vm.TeamsTenantId)), nameof(_vm.TeamsTenantId), "Necessário só se o aplicativo aceitar uma única organização.")),
            nameof(_vm.TeamsClientId), nameof(_vm.TeamsTenantId));

        var days = new WrapPanel();
        foreach (var (label, name, prop) in new[]
        {
            ("Dom", "Domingo", nameof(_vm.SchedSun)), ("Seg", "Segunda", nameof(_vm.SchedMon)), ("Ter", "Terça", nameof(_vm.SchedTue)), ("Qua", "Quarta", nameof(_vm.SchedWed)),
            ("Qui", "Quinta", nameof(_vm.SchedThu)), ("Sex", "Sexta", nameof(_vm.SchedFri)), ("Sáb", "Sábado", nameof(_vm.SchedSat)),
        })
        {
            var chip = Chip(label);
            chip.MinWidth = 52;
            AutomationProperties.SetName(chip, name);
            chip.SetBinding(ToggleButton.IsCheckedProperty, new Binding(prop) { Source = _vm, Mode = BindingMode.TwoWay });
            days.Children.Add(chip);
        }
        var (start, end) = (Text(nameof(_vm.ScheduleStartTime)), Text(nameof(_vm.ScheduleEndTime)));
        (start.Width, end.Width) = (90, 90);
        AutomationProperties.SetName(start, "Início");
        AutomationProperties.SetName(end, "Fim");
        var until = Hint("até", 12);
        until.Margin = new Thickness(10, 0, 10, 0);

        return SectionPage("Avisos e Teams", "Os alertas vêm do monitoramento de chamados. Aqui você escolhe onde e quando recebê-los.",
            Panel(windows), Panel(teams), When(Graph, advanced, nameof(_vm.TeamsTarget)),
            Panel(Stack(
                Title("Quando avisar"),
                Spaced(Labeled("Dias", days, nameof(_vm.SchedMon)), 8),
                Spaced(Labeled("Horário", new StackPanel { Orientation = Orientation.Horizontal, Children = { start, until, end } }, nameof(_vm.ScheduleStartTime),
                    "Se o fim for antes do início, vale o turno que vira a noite: 22:00 até 06:00."), 12))));
    }

    // ── Contas e dados ────────────────────────────────────────────────────────

    private UIElement AccountsSection()
    {
        var signOut = Command("Sair de todas as contas", _vm.SignOutAllCommand, AppTheme.Btn.Danger);
        signOut.HorizontalAlignment = HorizontalAlignment.Left;
        var folder = AppTheme.Button("Abrir a pasta de dados");
        folder.HorizontalAlignment = HorizontalAlignment.Left;
        folder.Click += (_, _) => Open(AppPaths.DataDir);

        return SectionPage("Contas e dados", "O que o Grimório guarda fica só neste computador, na sua pasta de usuário do Windows.",
            Panel(Stack(
                Title("Contas conectadas"),
                Spaced(Hint("Remove os logins salvos do ambiente, das ferramentas e do Teams. Suas chaves de IA e o Cofre não mudam.", 12), 0, 14),
                signOut, Spaced(NoticeText(nameof(_vm.AccountsNotice)), 10))),
            Panel(Stack(
                Title("Arquivos"),
                Spaced(Hint("Configurações, banco local e registros de erro (pasta logs).", 12), 0, 14),
                folder)));
    }

    // ── Barra de salvar ───────────────────────────────────────────────────────

    private UIElement SaveBar()
    {
        var save = Primary("Salvar");
        save.Command = _vm.SaveCommand;
        save.MinWidth = 120;
        var pending = When(() => _vm.SaveNotice.Kind == NoticeKind.None && _vm.IsDirty, Hint("Há alterações não salvas.", 12.5), nameof(_vm.SaveNotice), nameof(_vm.IsDirty));
        pending.VerticalAlignment = VerticalAlignment.Center;
        var row = new DockPanel { Margin = new Thickness(32, 12, 32, 12) };
        DockPanel.SetDock(save, Dock.Right);
        row.Children.Add(save);
        row.Children.Add(new Grid { Children = { pending, NoticeText(nameof(_vm.SaveNotice)) } });
        return new Border { BorderBrush = AppTheme.Brush(AppTheme.Border), BorderThickness = new Thickness(0, 1, 0, 0), Child = row };
    }

    private void AskRestart()
    {
        if (MessageBox.Show("Configurações salvas.\n\nO ambiente e o monitoramento só mudam depois de reiniciar o app. Reiniciar agora?",
                "Reiniciar o Grimório", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try
        {
            Process.Start(Environment.ProcessPath!);
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Não foi possível reiniciar sozinho: {ex.Message}\n\nFeche e abra o Grimório.", "Reiniciar o Grimório", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ── Peças ─────────────────────────────────────────────────────────────────

    private static UIElement SectionPage(string title, string desc, params FrameworkElement[] panels)
    {
        var page = Stack(Title(title, 20), Spaced(Hint(desc, 12.5), 2, 18));
        foreach (var p in panels) page.Children.Add(Spaced(p, 0, 14));
        page.MaxWidth = 820;
        page.Margin = new Thickness(28, 20, 32, 12);
        // Numa grade a largura máxima encosta à esquerda; solta no ScrollViewer ela centralizaria.
        var grid = new Grid { Children = { page } };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = 880 });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        return grid;
    }

    private static StackPanel Stack(params UIElement[] items)
    {
        var s = new StackPanel();
        foreach (var i in items) s.Children.Add(i);
        return s;
    }

    private static T Spaced<T>(T element, double top, double bottom = 0) where T : FrameworkElement
    {
        element.Margin = new Thickness(element.Margin.Left, top, element.Margin.Right, bottom);
        return element;
    }

    private static UniformGrid Columns(params FrameworkElement[] items)
    {
        var g = new UniformGrid { Columns = 2, Margin = new Thickness(0, 0, -14, 0) };
        foreach (var i in items)
        {
            i.Margin = new Thickness(0, i.Margin.Top, 14, i.Margin.Bottom);
            g.Children.Add(i);
        }
        return g;
    }

    /// <summary>Rótulo, campo, explicação e, quando houver, o erro no lugar da explicação.</summary>
    private FrameworkElement Labeled(string label, FrameworkElement input, string? property, string? help = null)
    {
        AutomationProperties.SetName(input, label);
        var note = Hint("", 11.5);
        note.Margin = new Thickness(2, 6, 0, 0);
        void Update()
        {
            var error = property is null ? null : _vm.ErrorFor(property);
            note.Text = error ?? help ?? "";
            note.Foreground = AppTheme.Brush(error is null ? AppTheme.TextMuted : AppTheme.Red);
            note.Visibility = note.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (input is TextBox or PasswordBox) ((Control)input).BorderBrush = AppTheme.Brush(error is null ? AppTheme.Border : AppTheme.Red);
            AutomationProperties.SetHelpText(input, note.Text);
        }
        _errorUpdates.Add(Update);
        Update();
        var field = Field(label, input);
        field.Children.Add(note);
        return field;
    }

    private TextBox Text(string property, string? example = null)
    {
        var tb = ToolsUiFactory.InputBox();
        tb.SetBinding(TextBox.TextProperty, new Binding(property) { Source = _vm, Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        if (example is not null) tb.ToolTip = $"Exemplo: {example}";
        return tb;
    }

    /// <summary>Campo de segredo. PasswordBox não tem binding: sincroniza nos dois sentidos por código.</summary>
    private PasswordBox Secret(string property)
    {
        var info = typeof(SettingsViewModel).GetProperty(property)!;
        var box = new PasswordBox
        {
            Background = AppTheme.Brush(AppTheme.Surface2),
            Foreground = AppTheme.Brush(AppTheme.Text),
            CaretBrush = AppTheme.Brush(AppTheme.Text),
            BorderBrush = AppTheme.Brush(AppTheme.Border),
            Padding = new Thickness(12, 8, 12, 8),
            FontSize = 13,
            Template = PasswordTemplate,
        };
        Live(() =>
        {
            var value = (string)info.GetValue(_vm)!;
            if (box.Password != value) box.Password = value;
        }, property);
        box.PasswordChanged += (_, _) => info.SetValue(_vm, box.Password);
        return box;
    }

    private FrameworkElement Switch(string title, string desc, string property)
    {
        var toggle = new ToggleButton { Template = SwitchTemplate, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(20, 0, 0, 0) };
        toggle.SetBinding(ToggleButton.IsCheckedProperty, new Binding(property) { Source = _vm, Mode = BindingMode.TwoWay });
        AutomationProperties.SetName(toggle, title);
        AutomationProperties.SetHelpText(toggle, desc);
        var row = new DockPanel();
        DockPanel.SetDock(toggle, Dock.Right);
        row.Children.Add(toggle);
        row.Children.Add(Stack(
            new TextBlock { Text = title, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = AppTheme.Brush(AppTheme.Text) },
            Spaced(Hint(desc, 12), 4)));
        return row;
    }

    /// <summary>Escolha única em chips, ligada a uma propriedade de texto do ViewModel.</summary>
    private WrapPanel Choice(IEnumerable<(string Id, string Label)> options, Func<string> get, Action<string> set, string property)
    {
        var list = options.ToList();
        var panel = ChipGroup(list.Select(o => o.Label).ToList(), -1, i => set(list[i].Id));
        panel.Margin = new Thickness(0, 0, 0, 10);
        Live(() =>
        {
            for (var i = 0; i < list.Count; i++) ((ToggleButton)panel.Children[i]).IsChecked = list[i].Id == get();
        }, property);
        return panel;
    }

    private static Button Command(string text, ICommand command, AppTheme.Btn kind = AppTheme.Btn.Secondary)
    {
        var b = AppTheme.Button(text, kind);
        b.Command = command;
        return b;
    }

    private static Button LinkButton(string text, Action onClick)
    {
        var b = AppTheme.Button(text, AppTheme.Btn.Ghost, small: true);
        b.HorizontalAlignment = HorizontalAlignment.Left;
        b.Foreground = AppTheme.Brush(AppTheme.Accent);
        b.Margin = new Thickness(0, -6, 0, 12);
        b.Click += (_, _) => onClick();
        return b;
    }

    /// <summary>Botão de teste (com Cancelar enquanto roda), ações extras e o resultado embaixo.</summary>
    private FrameworkElement Test(string text, ICommand run, ICommand? cancel, string notice, params UIElement[] extra)
    {
        var buttons = new List<UIElement> { Command(text, run) };
        if (cancel is not null)
        {
            var stop = Command("Cancelar", cancel, AppTheme.Btn.Ghost);
            stop.SetBinding(VisibilityProperty, new Binding(nameof(IsEnabled)) { Source = stop, Converter = new BoolToCollapsed(false) });
            buttons.Add(stop);
        }
        buttons.AddRange(extra);
        return Stack(Row(8, [.. buttons]), Spaced(NoticeText(notice), 10));
    }

    private TextBlock NoticeText(string property)
    {
        var info = typeof(SettingsViewModel).GetProperty(property)!;
        var t = new TextBlock { FontSize = 12.5, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetLiveSetting(t, AutomationLiveSetting.Polite); // leitor de tela anuncia o resultado
        Live(() =>
        {
            var n = (Notice)info.GetValue(_vm)!;
            t.Text = n.Kind switch { NoticeKind.Ok => "✓  ", NoticeKind.Error => "✗  ", NoticeKind.Warning => "!  ", _ => "" } + n.Text;
            t.Foreground = AppTheme.Brush(n.Kind switch
            {
                NoticeKind.Ok => AppTheme.Green,
                NoticeKind.Error => AppTheme.Red,
                NoticeKind.Warning => AppTheme.Yellow,
                _ => AppTheme.TextSub,
            });
            t.Visibility = n.Kind == NoticeKind.None ? Visibility.Collapsed : Visibility.Visible;
        }, property);
        return t;
    }

    private static FrameworkElement Steps(params string[] steps)
    {
        var s = new StackPanel { Margin = new Thickness(2, 0, 0, 14) };
        for (var i = 0; i < steps.Length; i++) s.Children.Add(Spaced(Hint($"{i + 1}. {steps[i]}", 12), 0, 4));
        return s;
    }

    private static FrameworkElement Note(string text)
    {
        var icon = Icon("", 14, AppTheme.TextMuted);
        icon.Margin = new Thickness(4, 2, 10, 0);
        icon.VerticalAlignment = VerticalAlignment.Top;
        var row = new DockPanel();
        row.Children.Add(icon);
        row.Children.Add(Hint(text, 12));
        return row;
    }

    /// <summary>Bloco recolhido. Abre sozinho quando um dos campos de dentro está com erro.</summary>
    private FrameworkElement Advanced(UIElement content, params string[] fields)
    {
        var panel = Panel(content);
        panel.Margin = new Thickness(0, 8, 0, 0);
        var toggle = AppTheme.Button("", AppTheme.Btn.Ghost, small: true);
        toggle.HorizontalAlignment = HorizontalAlignment.Left;
        toggle.Foreground = AppTheme.Brush(AppTheme.Accent);
        void Set(bool open)
        {
            panel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            toggle.Content = open ? "Ocultar opções avançadas" : "Opções avançadas";
        }
        Set(false);
        toggle.Click += (_, _) => Set(panel.Visibility != Visibility.Visible);
        _errorUpdates.Add(() => { if (fields.Any(p => _vm.ErrorFor(p) is not null)) Set(true); });
        return Stack(toggle, panel);
    }

    /// <summary>Mostra o elemento só enquanto a condição valer; reavalia quando as propriedades mudam.</summary>
    private FrameworkElement When(Func<bool> condition, FrameworkElement element, params string[] properties)
    {
        var host = new ContentControl { Content = element, Focusable = false };
        Live(() => host.Visibility = condition() ? Visibility.Visible : Visibility.Collapsed, properties);
        return host;
    }

    /// <summary>Executa agora e a cada mudança das propriedades. Página e ViewModel vivem juntos: não há o que desinscrever.</summary>
    private void Live(Action update, params string[] properties)
    {
        update();
        _vm.PropertyChanged += (_, e) => { if (properties.Contains(e.PropertyName)) update(); };
    }

    private static void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show($"Não foi possível abrir {target}\n\n{ex.Message}", "Grimório", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    // ── Modelos visuais ───────────────────────────────────────────────────────

    private static readonly ControlTemplate NavTemplate = Xaml<ControlTemplate>($"""
        <ControlTemplate TargetType="ToggleButton" {Ns}>
            <Border x:Name="Bd" CornerRadius="10" Padding="12,9" Background="Transparent" BorderThickness="1" BorderBrush="Transparent"><ContentPresenter/></Border>
            <ControlTemplate.Triggers>
                <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Bd" Property="Background" Value="{Hex(AppTheme.RowHover)}"/></Trigger>
                <Trigger Property="IsChecked" Value="True"><Setter TargetName="Bd" Property="Background" Value="{Hex(AppTheme.RowSelected)}"/></Trigger>
                <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Bd" Property="BorderBrush" Value="{Hex(AppTheme.Accent)}"/></Trigger>
            </ControlTemplate.Triggers>
        </ControlTemplate>
        """);

    private static readonly ControlTemplate SwitchTemplate = Xaml<ControlTemplate>($"""
        <ControlTemplate TargetType="ToggleButton" {Ns}>
            <Border x:Name="Track" Width="42" Height="24" CornerRadius="12" Background="{Hex(AppTheme.Surface3)}" BorderBrush="{Hex(AppTheme.Border2)}" BorderThickness="1">
                <Ellipse x:Name="Knob" Width="16" Height="16" Fill="{Hex(AppTheme.TextSub)}" HorizontalAlignment="Left" Margin="3,0,0,0"/>
            </Border>
            <ControlTemplate.Triggers>
                <Trigger Property="IsChecked" Value="True">
                    <Setter TargetName="Track" Property="Background" Value="{Hex(AppTheme.Primary)}"/>
                    <Setter TargetName="Track" Property="BorderBrush" Value="{Hex(AppTheme.Primary)}"/>
                    <Setter TargetName="Knob" Property="HorizontalAlignment" Value="Right"/>
                    <Setter TargetName="Knob" Property="Margin" Value="0,0,3,0"/>
                    <Setter TargetName="Knob" Property="Fill" Value="{Hex(AppTheme.Text)}"/>
                </Trigger>
                <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Track" Property="BorderBrush" Value="{Hex(AppTheme.Text)}"/></Trigger>
            </ControlTemplate.Triggers>
        </ControlTemplate>
        """);

    private static readonly ControlTemplate PasswordTemplate = Xaml<ControlTemplate>($"""
        <ControlTemplate TargetType="PasswordBox" {Ns}>
            <Border x:Name="Bd" Background="{"{"}TemplateBinding Background{"}"}" BorderBrush="{"{"}TemplateBinding BorderBrush{"}"}" BorderThickness="1" CornerRadius="10">
                <ScrollViewer x:Name="PART_ContentHost" Focusable="False"/>
            </Border>
            <ControlTemplate.Triggers>
                <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Bd" Property="BorderBrush" Value="{Hex(AppTheme.Accent)}"/></Trigger>
            </ControlTemplate.Triggers>
        </ControlTemplate>
        """);
}
