// =============================================================================
//  SettingsView.cs — Tela "Configurações".
//  Coluna central com uma seção por assunto (ícone, título, explicação e
//  campos com rótulo em cima), interruptor do modo de uso, dias como chips e
//  barra fixa embaixo para salvar.
// =============================================================================

using D365Assistant.ViewModels;
using D365Assistant.Views.Theme;
using D365Assistant.Views.Tools.Components;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using static D365Assistant.Views.Tools.Components.ModernUi;

namespace D365Assistant.Views;

public partial class SettingsView : Page
{
    private readonly SettingsViewModel _vm;

    public SettingsView(SettingsViewModel vm)
    {
        _vm = vm;
        DataContext = _vm;
        Title = "Configurações";
        Background = AppTheme.Brush(AppTheme.Bg);

        var stack = new StackPanel { MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(32, 8, 32, 24) };

        // ── Modo de uso ───────────────────────────────────────────────────────
        var toggle = new ToggleButton { Template = SwitchTemplate, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center };
        toggle.SetBinding(ToggleButton.IsCheckedProperty, new Binding(nameof(_vm.MonitoringEnabled)) { Source = _vm, Mode = BindingMode.TwoWay });
        var modeText = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = "Monitorar chamados do CRM", FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = AppTheme.Brush(AppTheme.Text) },
                Desc("Desligado, o app abre como caixa de ferramentas, sem login no CRM nem busca de chamados. Ligado, mostra Dashboard, Alertas e notificações; preencha Azure AD e Dataverse abaixo."),
            },
        };
        var modeRow = new DockPanel();
        DockPanel.SetDock(toggle, Dock.Right);
        modeRow.Children.Add(toggle);
        modeRow.Children.Add(modeText);
        stack.Children.Add(Section("", "Modo de uso", null, modeRow));

        // ── Campos ────────────────────────────────────────────────────────────
        stack.Children.Add(Section("", "Azure AD", "Aplicativo registrado no Entra ID usado para entrar no CRM.",
            Fields(("Tenant ID", nameof(_vm.TenantId)), ("Client ID", nameof(_vm.ClientId)))));
        stack.Children.Add(Section("", "Dataverse", "Ambiente padrão das telas e do monitoramento.",
            Fields(("URL do ambiente", nameof(_vm.DataverseUrl)), ("Versão da API", nameof(_vm.ApiVersion)), ("User ID monitorado", nameof(_vm.UserId)))));
        stack.Children.Add(Section("", "Monitoramento", "Com que frequência buscar chamados e quando avisar.",
            Fields(("Intervalo (minutos)", nameof(_vm.PollInterval)), ("Alerta de SLA (horas)", nameof(_vm.SlaWarning)), ("Chamado parado (horas)", nameof(_vm.StaleHours)))));
        stack.Children.Add(Section("", "Notificações do Teams", "Webhook do canal que recebe os alertas. Fica oculto por ser um segredo.",
            Fields(("Webhook URL", nameof(_vm.TeamsWebhook)))));
        stack.Children.Add(Section("", "Inteligência artificial", "Chave e modelo do Gemini usados na tela de IA.",
            Fields(("Gemini API Key", nameof(_vm.GeminiApiKey)), ("Modelo", nameof(_vm.GeminiModel)))));

        // ── Horário de alertas ────────────────────────────────────────────────
        var days = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        foreach (var (label, prop) in new[]
        {
            ("Dom", nameof(_vm.SchedSun)), ("Seg", nameof(_vm.SchedMon)), ("Ter", nameof(_vm.SchedTue)), ("Qua", nameof(_vm.SchedWed)),
            ("Qui", nameof(_vm.SchedThu)), ("Sex", nameof(_vm.SchedFri)), ("Sáb", nameof(_vm.SchedSat)),
        })
        {
            var chip = Chip(label);
            chip.MinWidth = 52;
            chip.SetBinding(ToggleButton.IsCheckedProperty, new Binding(prop) { Source = _vm, Mode = BindingMode.TwoWay });
            days.Children.Add(chip);
        }
        var hours = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { TimeInput(nameof(_vm.ScheduleStartTime)), Muted("até", 12, 10), TimeInput(nameof(_vm.ScheduleEndTime)), Muted("formato HH:mm, ex.: 08:00", 11, 14) },
        };
        stack.Children.Add(Section("", "Horário de alertas", "Dias e horário em que os alertas podem ser enviados.",
            new StackPanel { Children = { Field("Dias", days, 0), Field("Horário", hours, 0) } }));

        // ── Barra de salvar ───────────────────────────────────────────────────
        var save = Primary("Salvar configurações");
        save.Command = _vm.SaveCommand;
        var token = Secondary("Excluir cache de token", "");
        token.Foreground = AppTheme.Brush(AppTheme.Red);
        token.Command = _vm.DeleteTokenCacheCommand;
        var saveStatus = Status();
        saveStatus.SetBinding(TextBlock.TextProperty, new Binding("SaveStatus") { Source = _vm });
        var bar = new DockPanel { Margin = new Thickness(32, 12, 32, 4), MaxWidth = 820 };
        var buttons = Row(8, token, save);
        DockPanel.SetDock(buttons, Dock.Right);
        bar.Children.Add(buttons);
        bar.Children.Add(saveStatus);
        var barHost = new Border { BorderBrush = AppTheme.Brush(AppTheme.Border), BorderThickness = new Thickness(0, 1, 0, 0), Child = bar };

        _vm.OnSaveSuccess = () => ShowRestartDialog();

        var root = new DockPanel();
        DockPanel.SetDock(barHost, Dock.Bottom);
        root.Children.Add(barHost);
        root.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = stack });
        Content = root;
    }

    // ── Peças ─────────────────────────────────────────────────────────────────

    /// <summary>Seção: ícone + título + explicação em cima, conteúdo num painel arredondado.</summary>
    private static UIElement Section(string glyph, string title, string? desc, UIElement content)
    {
        var icon = Icon(glyph, 15, AppTheme.Accent);
        icon.Margin = new Thickness(0, 0, 10, 0);
        var head = new StackPanel { Margin = new Thickness(4, 22, 0, 10) };
        head.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = AppTheme.Brush(AppTheme.Text) } } });
        if (desc is not null)
        {
            var d = Desc(desc);
            d.Margin = new Thickness(25, 4, 0, 0);
            head.Children.Add(d);
        }
        return new StackPanel { Children = { head, Panel(content, 20) } };
    }

    /// <summary>Campos em duas colunas, rótulo em cima. Chaves e webhook viram campo de senha.</summary>
    private UIElement Fields(params (string Label, string Prop)[] fields)
    {
        var grid = new UniformGrid { Columns = fields.Length == 1 ? 1 : 2 };
        foreach (var (label, prop) in fields)
        {
            Control input;
            if (prop.Contains("Key") || prop.Contains("Webhook"))
            {
                var pb = new PasswordBox
                {
                    Background = AppTheme.Brush(AppTheme.Surface2),
                    Foreground = AppTheme.Brush(AppTheme.Text),
                    BorderBrush = AppTheme.Brush(AppTheme.Border),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(12, 8, 12, 8),
                    Template = PasswordTemplate,
                };
                // PasswordBox não tem binding nativo — carrega via código
                pb.Loaded += (_, _) =>
                {
                    var p = _vm.GetType().GetProperty(prop);
                    pb.Password = p?.GetValue(_vm)?.ToString() ?? "";
                    pb.PasswordChanged += (_, _) => p?.SetValue(_vm, pb.Password);
                };
                input = pb;
            }
            else
            {
                var tb = ToolsUiFactory.InputBox();
                tb.SetBinding(TextBox.TextProperty, new Binding(prop) { Source = _vm, Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
                input = tb;
            }
            var f = Field(label, input, 0);
            f.Margin = new Thickness(0, 0, 12, 12);
            grid.Children.Add(f);
        }
        return new Border { Margin = new Thickness(0, 0, -12, -12), Child = grid };
    }

    private TextBox TimeInput(string prop)
    {
        var tb = ToolsUiFactory.InputBox();
        tb.Width = 90;
        tb.TextAlignment = TextAlignment.Center;
        tb.SetBinding(TextBox.TextProperty, new Binding(prop) { Source = _vm, Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus });
        return tb;
    }

    private static TextBlock Desc(string text) => new()
    {
        Text = text,
        FontSize = 12,
        Foreground = AppTheme.Brush(AppTheme.TextSub),
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 4, 0, 0),
    };

    private static TextBlock Muted(string text, double size, double margin) => new()
    {
        Text = text,
        FontSize = size,
        Foreground = AppTheme.Brush(AppTheme.TextMuted),
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(margin, 0, margin, 0),
    };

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
                    <Setter TargetName="Knob" Property="Fill" Value="White"/>
                </Trigger>
            </ControlTemplate.Triggers>
        </ControlTemplate>
        """);

    private static readonly ControlTemplate PasswordTemplate = Xaml<ControlTemplate>($"""
        <ControlTemplate TargetType="PasswordBox" {Ns}>
            <Border x:Name="Bd" Background="{"{"}TemplateBinding Background{"}"}" BorderBrush="{"{"}TemplateBinding BorderBrush{"}"}" BorderThickness="1" CornerRadius="10" Padding="{"{"}TemplateBinding Padding{"}"}">
                <ScrollViewer x:Name="PART_ContentHost" Focusable="False"/>
            </Border>
            <ControlTemplate.Triggers>
                <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Bd" Property="BorderBrush" Value="{Hex(AppTheme.Accent)}"/></Trigger>
            </ControlTemplate.Triggers>
        </ControlTemplate>
        """);

    private void ShowRestartDialog()
    {
        // Janela de diálogo customizada
        var dlg = new Window
        {
            Title = "Configurações salvas",
            Width = 420,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Window.GetWindow(this),
            ResizeMode = ResizeMode.NoResize,
            WindowStyle = WindowStyle.ToolWindow,
            Background = AppTheme.Brush(AppTheme.Surface),
            SizeToContent = SizeToContent.Height,
        };

        var root = new StackPanel { Margin = new Thickness(28, 24, 28, 24) };

        root.Children.Add(new TextBlock
        {
            Text = "✓  Configurações salvas com sucesso!",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = AppTheme.Brush(AppTheme.Green),
            Margin = new Thickness(0, 0, 0, 8),
        });

        root.Children.Add(new TextBlock
        {
            Text = "As alterações serão aplicadas após reiniciar o aplicativo.\nDeseja reiniciar agora?",
            FontSize = 13,
            Foreground = AppTheme.Brush(AppTheme.TextSub),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 24),
        });

        var btnRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
        };

        bool restart = false;

        var btnLater = Secondary("Reiniciar depois");
        btnLater.Margin = new Thickness(0, 0, 10, 0);
        btnLater.Click += (_, _) => dlg.Close();

        var btnNow = Primary("Reiniciar agora");
        btnNow.Click += (_, _) => { restart = true; dlg.Close(); };

        btnRow.Children.Add(btnLater);
        btnRow.Children.Add(btnNow);
        root.Children.Add(btnRow);

        dlg.Content = root;
        dlg.ShowDialog();

        if (restart)
        {
            // Reinicia o processo do app e encerra o atual
            var exePath = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName;
            if (!string.IsNullOrEmpty(exePath))
                System.Diagnostics.Process.Start(exePath);
            System.Windows.Application.Current.Shutdown();
        }
    }

}
