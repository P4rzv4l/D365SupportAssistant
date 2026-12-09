// =============================================================================
//  SettingsView.cs
// =============================================================================

using D365Assistant.Views.Theme;
using D365Assistant.Core.Models;
using D365Assistant.Core.Models.Alerts;
using D365Assistant.Core.Models.Incident;
using D365Assistant.ViewModels;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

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

        var outerScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(20),
        };
        var stack = new StackPanel();


        // ── Modo de uso: toolbox x monitor de chamados ────────────────────────
        stack.Children.Add(SectionTitle("🧰  Modo de uso"));
        var modeCard = MakeCard();
        var modeStack = new StackPanel { Margin = new Thickness(16, 12, 16, 12) };
        var monitorCb = new CheckBox
        {
            Content = "Monitorar chamados do CRM (Dashboard, Alertas e notificações)",
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.Text),
            Cursor = Cursors.Hand,
        };
        monitorCb.SetBinding(CheckBox.IsCheckedProperty, new System.Windows.Data.Binding(nameof(_vm.MonitoringEnabled))
        {
            Source = _vm,
            Mode = System.Windows.Data.BindingMode.TwoWay,
        });
        modeStack.Children.Add(monitorCb);
        modeStack.Children.Add(new TextBlock
        {
            Text = "Desligado: o app abre como toolbox, sem login no CRM nem busca de chamados. " +
                   "Ferramentas, Cofre, Todo, Notas e Tracker funcionam normalmente.\n" +
                   "Ligado: preencha Azure AD e Dataverse abaixo.",
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Foreground = AppTheme.Brush(AppTheme.TextSub),
            Margin = new Thickness(22, 6, 0, 0),
        });
        modeCard.Child = modeStack;
        stack.Children.Add(modeCard);

        // Seções
        var sections = new[]
        {
            ("🔐  Azure AD / Autenticação", new[]
            {
                ("Tenant ID", nameof(_vm.TenantId)),
                ("Client ID", nameof(_vm.ClientId)),
            }),
            ("🌐  Dataverse", new[]
            {
                ("URL do ambiente", nameof(_vm.DataverseUrl)),
                ("Versão da API",   nameof(_vm.ApiVersion)),
                ("User ID monitorado", nameof(_vm.UserId)),
            }),
            ("⏰  Monitoramento", new[]
            {
                ("Intervalo (minutos)",    nameof(_vm.PollInterval)),
                ("Alerta SLA (horas)",     nameof(_vm.SlaWarning)),
                ("Chamado parado (horas)", nameof(_vm.StaleHours)),
            }),
            ("🔔  Notificações Teams", new[]
            {
                ("Webhook URL", nameof(_vm.TeamsWebhook)),
            }),
            ("🤖  Inteligência Artificial", new[]
            {
                ("Gemini API Key", nameof(_vm.GeminiApiKey)),
                ("Modelo",         nameof(_vm.GeminiModel)),
            }),
        };

        foreach (var (title, fields) in sections)
        {
            stack.Children.Add(SectionTitle(title));
            var card = MakeCard();
            var cardStack = new StackPanel { Margin = new Thickness(16, 12, 16, 12) };

            foreach (var (label, propName) in fields)
            {
                var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                row.Children.Add(new TextBlock
                {
                    Text = label,
                    FontSize = 12,
                    Foreground = AppTheme.Brush(AppTheme.TextSub),
                    VerticalAlignment = VerticalAlignment.Center,
                });

                var isPassword = propName.Contains("Key") || propName.Contains("Webhook");
                Control input;
                if (isPassword)
                {
                    var pb = new PasswordBox
                    {
                        Background = AppTheme.Brush(AppTheme.Bg),
                        Foreground = AppTheme.Brush(AppTheme.Text),
                        BorderBrush = AppTheme.Brush(AppTheme.Border),
                        BorderThickness = new Thickness(1, 1, 1, 1),
                        Padding = new Thickness(10, 7, 10, 7),
                    };
                    // PasswordBox não tem binding nativo — carrega via código
                    pb.Loaded += (_, _) =>
                    {
                        var prop = _vm.GetType().GetProperty(propName);
                        pb.Password = prop?.GetValue(_vm)?.ToString() ?? "";
                        pb.PasswordChanged += (_, _) =>
                            prop?.SetValue(_vm, pb.Password);
                    };
                    input = pb;
                }
                else
                {
                    var tb = new TextBox
                    {
                        Background = AppTheme.Brush(AppTheme.Bg),
                        Foreground = AppTheme.Brush(AppTheme.Text),
                        BorderBrush = AppTheme.Brush(AppTheme.Border),
                        BorderThickness = new Thickness(1, 1, 1, 1),
                        FontFamily = new FontFamily("Consolas"),
                        FontSize = 12,
                        Padding = new Thickness(10, 7, 10, 7),
                    };
                    tb.SetBinding(TextBox.TextProperty, new System.Windows.Data.Binding(propName)
                    {
                        Source = _vm,
                        Mode = System.Windows.Data.BindingMode.TwoWay,
                        UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged,
                    });
                    input = tb;
                }

                Grid.SetColumn(input, 1);
                row.Children.Add(input);
                cardStack.Children.Add(row);
            }
            card.Child = cardStack;
            stack.Children.Add(card);
        }

        // Botões
        // ── Seção: Horário de Alertas ─────────────────────────────────────────
        stack.Children.Add(SectionTitle("🕐  Horário de Alertas"));
        var schedCard = MakeCard();
        var schedStack = new StackPanel { Margin = new Thickness(16, 14, 16, 14) };
        schedCard.Child = schedStack;

        // Dias da semana
        schedStack.Children.Add(new TextBlock
        {
            Text = "Dias permitidos para envio de alertas",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = AppTheme.Brush(AppTheme.TextSub),
            Margin = new Thickness(0, 0, 0, 8),
        });

        var daysRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 14) };
        void DayToggle(string label, string prop)
        {
            var cb = new CheckBox
            {
                Content = label,
                FontSize = 12,
                Foreground = AppTheme.Brush(AppTheme.Text),
                Margin = new Thickness(0, 0, 16, 6),
                Cursor = Cursors.Hand,
            };
            cb.SetBinding(CheckBox.IsCheckedProperty, new System.Windows.Data.Binding(prop)
            {
                Source = _vm,
                Mode = System.Windows.Data.BindingMode.TwoWay,
            });
            daysRow.Children.Add(cb);
        }
        DayToggle("Dom", nameof(_vm.SchedSun));
        DayToggle("Seg", nameof(_vm.SchedMon));
        DayToggle("Ter", nameof(_vm.SchedTue));
        DayToggle("Qua", nameof(_vm.SchedWed));
        DayToggle("Qui", nameof(_vm.SchedThu));
        DayToggle("Sex", nameof(_vm.SchedFri));
        DayToggle("Sáb", nameof(_vm.SchedSat));
        schedStack.Children.Add(daysRow);

        // Horário início/fim
        schedStack.Children.Add(new TextBlock
        {
            Text = "Horário de envio",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = AppTheme.Brush(AppTheme.TextSub),
            Margin = new Thickness(0, 0, 0, 8),
        });

        var timeRow = new StackPanel { Orientation = Orientation.Horizontal };
        TextBox TimeInput(string prop)
        {
            var tb = new TextBox
            {
                Width = 80,
                Background = AppTheme.Brush(AppTheme.Bg),
                Foreground = AppTheme.Brush(AppTheme.Text),
                BorderBrush = AppTheme.Brush(AppTheme.Border),
                BorderThickness = new Thickness(1),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 13,
                Padding = new Thickness(10, 7, 10, 7),
                TextAlignment = TextAlignment.Center,
            };
            tb.SetBinding(TextBox.TextProperty, new System.Windows.Data.Binding(prop)
            {
                Source = _vm,
                Mode = System.Windows.Data.BindingMode.TwoWay,
                UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.LostFocus,
            });
            return tb;
        }
        timeRow.Children.Add(new TextBlock
        {
            Text = "De",
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.TextSub),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        });
        timeRow.Children.Add(TimeInput(nameof(_vm.ScheduleStartTime)));
        timeRow.Children.Add(new TextBlock
        {
            Text = "até",
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.TextSub),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 8, 0),
        });
        timeRow.Children.Add(TimeInput(nameof(_vm.ScheduleEndTime)));
        timeRow.Children.Add(new TextBlock
        {
            Text = "(formato HH:mm, ex: 08:00)",
            FontSize = 10,
            Foreground = AppTheme.Brush(AppTheme.TextMuted),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
        });
        schedStack.Children.Add(timeRow);
        stack.Children.Add(schedCard);

        var btnRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 20, 0, 0),
        };

        var saveBtn = new Button
        {
            Content = "💾  Salvar configurações",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Background = AppTheme.Brush(AppTheme.Purple),
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            Padding = new Thickness(20, 10, 20, 10),
            Margin = new Thickness(0, 0, 10, 0),
            Command = _vm.SaveCommand,
        };
        btnRow.Children.Add(saveBtn);

        // Registra callback de sucesso — exibe diálogo de reinício
        _vm.OnSaveSuccess = () => ShowRestartDialog();

        var tokenBtn = new Button
        {
            Content = "🗑  Excluir cache de token",
            FontSize = 12,
            Background = new SolidColorBrush(Color.FromRgb(0x2D, 0x0A, 0x0A)),
            Foreground = AppTheme.Brush(AppTheme.Red),
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            Padding = new Thickness(16, 10, 16, 10),
            Command = _vm.DeleteTokenCacheCommand,
        };
        btnRow.Children.Add(tokenBtn);
        stack.Children.Add(btnRow);

        // Status salvar
        var saveStatus = new TextBlock
        {
            FontSize = 12,
            Margin = new Thickness(0, 8, 0, 0),
        };
        saveStatus.SetBinding(TextBlock.TextProperty,
            new System.Windows.Data.Binding("SaveStatus") { Source = _vm });
        stack.Children.Add(saveStatus);

        outerScroll.Content = stack;
        Content = outerScroll;
    }

    private void ShowRestartDialog()
    {
        // Janela de diálogo customizada
        var dlg = new Window
        {
            Title = "Configurações salvas",
            Width = 420,
            Height = 220,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Window.GetWindow(this),
            ResizeMode = ResizeMode.NoResize,
            WindowStyle = WindowStyle.ToolWindow,
            Background = AppTheme.Brush(AppTheme.Surface),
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

        var btnLater = new Button
        {
            Content = "Reiniciar depois",
            FontSize = 12,
            Background = AppTheme.Brush(AppTheme.Surface2),
            Foreground = AppTheme.Brush(AppTheme.TextSub),
            BorderBrush = AppTheme.Brush(AppTheme.Border),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            Padding = new Thickness(16, 8, 16, 8),
            Margin = new Thickness(0, 0, 10, 0),
        };
        btnLater.Click += (_, _) => dlg.Close();

        var btnNow = new Button
        {
            Content = "🔄  Reiniciar agora",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Background = AppTheme.Brush(AppTheme.Purple),
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            Padding = new Thickness(16, 8, 16, 8),
        };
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

    private static TextBlock TitleText(string text) => new()
    {
        Text = text,
        FontSize = 22,
        FontWeight = FontWeights.Bold,
        Foreground = AppTheme.Brush(AppTheme.Text),
        Margin = new Thickness(0, 0, 0, 16),
    };

    private static TextBlock SectionTitle(string text) => new()
    {
        Text = text,
        FontSize = 14,
        FontWeight = FontWeights.SemiBold,
        Foreground = AppTheme.Brush(AppTheme.Text),
        Margin = new Thickness(0, 16, 0, 6),
    };

    private static Border MakeCard() => new()
    {
        Background = AppTheme.Brush(AppTheme.Surface),
        BorderBrush = AppTheme.Brush(AppTheme.Border),
        BorderThickness = new Thickness(1, 1, 1, 1),
        CornerRadius = new CornerRadius(8),
    };
}

