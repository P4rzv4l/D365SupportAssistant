// =============================================================================
//  App/Views/VaultDialogs.xaml.cs — Diálogos modais do Cofre
//  Alterações:
//    • Layouts com dois campos por linha (Grid 2 colunas) onde faz sentido
//    • Botão "Copiar senha" inline nos diálogos de credencial e ambiente
//    • Estilos carregados do ResourceDictionary VaultDialogs.xaml
// =============================================================================

using D365Assistant.Core.Models.Vault;
using D365Assistant.ViewModels;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace D365Assistant.Views;

// ── Helpers compartilhados ────────────────────────────────────────────────────
internal static class DH
{
    // ResourceDictionary definido inline — sem dependência de URI/arquivo externo
    private static ResourceDictionary? _res;
    public static ResourceDictionary Res => _res ??= BuildRes();

    private static ResourceDictionary BuildRes()
    {
        // Mesma paleta das telas (AppTheme): fundo grafite, texto creme, azul suave.
        var bg = B("#2C2C2A");      // superfície do diálogo
        var input = B("#262624");   // campos um tom abaixo, como os ComboBox globais
        var border = B("#3B3B38");
        var textPri = B("#ECEBE6");
        var textSec = B("#A6A49C");
        var amber = B("#D29922");

        // Estilos implícitos do App.xaml (cantos arredondados, ComboBox escuro)
        Style? Global(Type t) => Application.Current?.TryFindResource(t) as Style;

        Style Window() => new Style(typeof(Window))
        {
            Setters =
            {
                new Setter(System.Windows.Window.BackgroundProperty, bg),
                new Setter(System.Windows.Window.FontFamilyProperty, new FontFamily("Segoe UI")),
                new Setter(System.Windows.Window.ResizeModeProperty, ResizeMode.NoResize),
                // Altura pelo conteúdo: nada de botões cortados
                new Setter(System.Windows.Window.SizeToContentProperty, SizeToContent.Height),
            }
        };

        Style DlgTitle() => new Style(typeof(TextBlock))
        {
            Setters =
            {
                new Setter(TextBlock.FontSizeProperty,   16.0),
                new Setter(TextBlock.FontWeightProperty, FontWeights.SemiBold),
                new Setter(TextBlock.ForegroundProperty, textPri),
                new Setter(TextBlock.MarginProperty,     new Thickness(0, 0, 0, 14)),
            }
        };

        Style FieldLabel() => new Style(typeof(TextBlock))
        {
            Setters =
            {
                new Setter(TextBlock.FontSizeProperty,   12.0),
                new Setter(TextBlock.ForegroundProperty, textSec),
                new Setter(TextBlock.MarginProperty,     new Thickness(2, 0, 0, 5)),
            }
        };

        Style DlgField() => new Style(typeof(TextBox), Global(typeof(TextBox)))
        {
            Setters =
            {
                new Setter(TextBox.BackgroundProperty,      input),
                new Setter(TextBox.ForegroundProperty,      textPri),
                new Setter(TextBox.BorderBrushProperty,     border),
                new Setter(TextBox.BorderThicknessProperty, new Thickness(1)),
                new Setter(TextBox.FontSizeProperty,        13.0),
                new Setter(TextBox.PaddingProperty,         new Thickness(12, 8, 12, 8)),
                new Setter(TextBox.MarginProperty,          new Thickness(0, 0, 0, 14)),
                new Setter(TextBox.CaretBrushProperty,      textPri),
            }
        };

        Style DlgPassword() => new Style(typeof(PasswordBox), Global(typeof(PasswordBox)))
        {
            Setters =
            {
                new Setter(PasswordBox.BackgroundProperty,      input),
                new Setter(PasswordBox.ForegroundProperty,      textPri),
                new Setter(PasswordBox.BorderBrushProperty,     border),
                new Setter(PasswordBox.BorderThicknessProperty, new Thickness(1)),
                new Setter(PasswordBox.FontSizeProperty,        13.0),
                new Setter(PasswordBox.PaddingProperty,         new Thickness(12, 8, 12, 8)),
                new Setter(PasswordBox.MarginProperty,          new Thickness(0, 0, 0, 14)),
                new Setter(PasswordBox.CaretBrushProperty,      textPri),
            }
        };

        Style DlgCombo() => new Style(typeof(ComboBox), Global(typeof(ComboBox)))
        {
            Setters =
            {
                new Setter(ComboBox.FontSizeProperty,  13.0),
                new Setter(ComboBox.PaddingProperty,   new Thickness(12, 8, 12, 8)),
                new Setter(ComboBox.MarginProperty,    new Thickness(0, 0, 0, 14)),
            }
        };

        // Botões em pílula: azul para a ação, grafite para cancelar (o global já é arredondado)
        Style DlgBtn() => new Style(typeof(Button), Global(typeof(Button)))
        {
            Setters =
            {
                new Setter(Button.BackgroundProperty,      B("#4F7FE5")),
                new Setter(Button.ForegroundProperty,      Brushes.White),
                new Setter(Button.FontSizeProperty,        13.0),
                new Setter(Button.FontWeightProperty,      FontWeights.SemiBold),
                new Setter(Button.PaddingProperty,         new Thickness(18, 8, 18, 8)),
                new Setter(Button.MinWidthProperty,        96.0),
                new Setter(Button.CursorProperty,          Cursors.Hand),
            }
        };

        Style DlgBtnCancel() => new Style(typeof(Button), DlgBtn())
        {
            Setters =
            {
                new Setter(Button.BackgroundProperty, B("#383835")),
                new Setter(Button.ForegroundProperty, textPri),
                new Setter(Button.FontWeightProperty, FontWeights.Normal),
            }
        };

        Style DlgSep() => new Style(typeof(Border))
        {
            Setters =
            {
                new Setter(Border.HeightProperty,     1.0),
                new Setter(Border.BackgroundProperty, border),
                new Setter(Border.MarginProperty,     new Thickness(0, 0, 0, 18)),
            }
        };

        Style DlgWarning() => new Style(typeof(TextBlock))
        {
            Setters =
            {
                new Setter(TextBlock.FontSizeProperty,    12.0),
                new Setter(TextBlock.ForegroundProperty,  amber),
                new Setter(TextBlock.MarginProperty,      new Thickness(0, 0, 0, 14)),
                new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap),
            }
        };

        var rd = new ResourceDictionary();
        rd["DlgWindow"] = Window();
        rd["DlgTitle"] = DlgTitle();
        rd["FieldLabel"] = FieldLabel();
        rd["DlgField"] = DlgField();
        rd["DlgPassword"] = DlgPassword();
        rd["DlgCombo"] = DlgCombo();
        rd["DlgBtn"] = DlgBtn();
        rd["DlgBtnCancel"] = DlgBtnCancel();
        rd["DlgSep"] = DlgSep();
        rd["DlgWarning"] = DlgWarning();
        return rd;
    }

    public static SolidColorBrush B(string hex)
        => new((Color)ColorConverter.ConvertFromString(hex));

    // Aplica o estilo do dicionário a um elemento
    public static T Styled<T>(T elem, string key) where T : FrameworkElement
    {
        if (Res.Contains(key))
            elem.Style = (Style)Res[key];
        return elem;
    }

    public static TextBlock Title(string text)
        => Styled(new TextBlock { Text = text }, "DlgTitle");

    public static TextBlock FieldLabel(string text)
        => Styled(new TextBlock { Text = text }, "FieldLabel");

    public static Border Sep()
        => Styled(new Border(), "DlgSep");

    public static TextBlock Warning(string text)
        => Styled(new TextBlock { Text = text }, "DlgWarning");

    public static TextBox Field(string value = "")
        => Styled(new TextBox { Text = value, CaretBrush = B("#7AA2F7") }, "DlgField");

    public static PasswordBox PwdBox()
        => Styled(new PasswordBox(), "DlgPassword");

    public static ComboBox Combo(IEnumerable<string> items, string selected = "")
    {
        var cb = Styled(new ComboBox
        {
            IsEditable = true,
            Text = selected,
            ItemsSource = items,
        }, "DlgCombo");
        return cb;
    }

    public static Button Btn(string label, bool cancel = false)
        => Styled(new Button { Content = label, Cursor = Cursors.Hand },
                  cancel ? "DlgBtnCancel" : "DlgBtn");

    // Linha de dois campos lado a lado (proporção configurável)
    public static Grid TwoCol(
        string lbl1, UIElement f1,
        string lbl2, UIElement f2,
        double w1 = double.NaN, double w2 = double.NaN)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition
        { Width = double.IsNaN(w1) ? new GridLength(1, GridUnitType.Star) : new GridLength(w1) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        g.ColumnDefinitions.Add(new ColumnDefinition
        { Width = double.IsNaN(w2) ? new GridLength(1, GridUnitType.Star) : new GridLength(w2) });

        var sp1 = new StackPanel();
        sp1.Children.Add(FieldLabel(lbl1));
        sp1.Children.Add(f1);
        Grid.SetColumn(sp1, 0);
        g.Children.Add(sp1);

        var sp2 = new StackPanel();
        sp2.Children.Add(FieldLabel(lbl2));
        sp2.Children.Add(f2);
        Grid.SetColumn(sp2, 2);
        g.Children.Add(sp2);

        return g;
    }

    // Campo + botão de copiar, inline (para senha dentro do diálogo)
    public static (PasswordBox PwdBox, UIElement Row) PwdWithCopy()
    {
        var pb = PwdBox();
        var feedback = new TextBlock
        {
            Text = "",
            FontSize = 10,
            Foreground = B("#3FB950"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0),
        };

        var copyBtn = new Button
        {
            Content = "📋",
            Background = Brushes.Transparent,
            Foreground = B("#A6A49C"),
            BorderThickness = new Thickness(0),
            FontSize = 13,
            Padding = new Thickness(4, 0, 4, 0),
            Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Copiar senha",
        };
        copyBtn.Click += (_, _) =>
        {
            if (pb.Password.Length > 0)
            {
                Clipboard.SetText(pb.Password);
                feedback.Text = "✓ Copiado";
                var t = new System.Windows.Threading.DispatcherTimer
                { Interval = TimeSpan.FromSeconds(2) };
                t.Tick += (_, _) => { feedback.Text = ""; t.Stop(); };
                t.Start();
            }
        };

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        pb.Margin = new Thickness(0, 0, 0, 12);
        Grid.SetColumn(pb, 0);
        row.Children.Add(pb);

        var genBtn = new Button
        {
            Content = "🎲",
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            FontSize = 13,
            Padding = new Thickness(4, 0, 4, 0),
            Cursor = Cursors.Hand,
            ToolTip = "Gerar senha forte (16 caracteres)",
        };
        genBtn.Click += (_, _) => pb.Password = D365Assistant.Core.Services.Tools.PasswordGenerator.Generate();
        var btnWrap = new Border { Margin = new Thickness(6, 0, 0, 12), VerticalAlignment = VerticalAlignment.Center };
        btnWrap.Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { genBtn, copyBtn } };
        Grid.SetColumn(btnWrap, 1);
        row.Children.Add(btnWrap);

        var fbWrap = new Border { Margin = new Thickness(0, 0, 0, 12), VerticalAlignment = VerticalAlignment.Center };
        fbWrap.Child = feedback;
        Grid.SetColumn(fbWrap, 2);
        row.Children.Add(fbWrap);

        return (pb, row);
    }

    public static StackPanel BtnRow(params Button[] btns)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 8, 0, 0),
        };
        foreach (var b in btns)
        {
            b.Margin = new Thickness(6, 0, 0, 0);
            row.Children.Add(b);
        }
        return row;
    }
}

// =============================================================================
//  Unlock / Setup
// =============================================================================

public class VaultUnlockDialog : Window
{
    public string? Password { get; private set; }

    private readonly PasswordBox _pwdBox;
    private readonly PasswordBox? _pwd2Box;

    public VaultUnlockDialog(Window owner, bool isSetup)
    {
        Owner = owner;
        Style = (Style)DH.Res["DlgWindow"];
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Title = isSetup ? "Configurar Cofre" : "Desbloquear Cofre";
        Width = 420;

        var stack = new StackPanel { Margin = new Thickness(32, 28, 32, 28) };
        stack.Children.Add(DH.Title(isSetup ? "🔐  Criar senha mestre" : "🔒  Desbloquear Cofre"));
        stack.Children.Add(DH.Sep());

        stack.Children.Add(DH.FieldLabel("Senha mestre"));
        _pwdBox = DH.PwdBox();
        stack.Children.Add(_pwdBox);

        if (isSetup)
        {
            stack.Children.Add(DH.FieldLabel("Confirmar senha"));
            _pwd2Box = DH.PwdBox();
            stack.Children.Add(_pwd2Box);
            stack.Children.Add(DH.Warning("⚠  Anote bem a senha — não há recuperação possível."));
        }

        var okBtn = DH.Btn(isSetup ? "Criar" : "Desbloquear");
        var cancelBtn = DH.Btn("Cancelar", cancel: true);

        okBtn.Click += (_, _) =>
        {
            if (isSetup && _pwdBox.Password != _pwd2Box!.Password)
            {
                MessageBox.Show("As senhas não coincidem.", "Cofre",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            // Mínimo só na criação: senhas antigas mais curtas continuam desbloqueando.
            if (isSetup && _pwdBox.Password.Length < 8)
            {
                MessageBox.Show("Mínimo de 8 caracteres.", "Cofre",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            Password = _pwdBox.Password;
            DialogResult = true;
        };
        cancelBtn.Click += (_, _) => DialogResult = false;

        _pwdBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
                okBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };

        stack.Children.Add(DH.BtnRow(cancelBtn, okBtn));
        Content = stack;
    }
}

// =============================================================================
//  Cliente
// =============================================================================

public class VaultClientDialog : Window
{
    public record ClientResult(string Name, string CrmUrl, string Notes, string Color);
    public ClientResult? Result { get; private set; }

    private readonly TextBox _nameBox, _urlBox, _notesBox;
    private string _selectedColor;

    public VaultClientDialog(Window owner, VaultClient? existing)
    {
        Owner = owner;
        Style = (Style)DH.Res["DlgWindow"];
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Title = existing is null ? "Novo Cliente" : "Editar Cliente";
        Width = 480;

        _selectedColor = existing?.Color ?? "#7AA2F7";

        var stack = new StackPanel { Margin = new Thickness(32, 28, 32, 28) };
        stack.Children.Add(DH.Title(existing is null ? "➕  Novo cliente" : "✏  Editar cliente"));
        stack.Children.Add(DH.Sep());

        // Nome (linha única — campo obrigatório em destaque)
        stack.Children.Add(DH.FieldLabel("Nome *"));
        _nameBox = DH.Field(existing?.Name ?? "");
        stack.Children.Add(_nameBox);

        // URL + Seletor de cor lado a lado
        _urlBox = DH.Field(existing?.CrmUrl ?? "");
        _notesBox = DH.Field(existing?.Notes ?? "");

        stack.Children.Add(DH.TwoCol("URL do CRM", _urlBox, "Observações", _notesBox));

        // Seletor de cor
        var colorRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 0, 0, 18),
        };
        colorRow.Children.Add(new TextBlock
        {
            Text = "Cor do cliente:",
            FontSize = 11,
            Foreground = DH.B("#A6A49C"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0),
        });

        foreach (var hex in VaultViewModel.ClientColors)
        {
            var h = hex;
            var dot = new Border
            {
                Width = 22,
                Height = 22,
                Background = DH.B(h),
                CornerRadius = new CornerRadius(5),
                Margin = new Thickness(0, 0, 5, 0),
                Cursor = Cursors.Hand,
                BorderThickness = new Thickness(h == _selectedColor ? 2 : 0),
                BorderBrush = Brushes.White,
            };
            dot.MouseLeftButtonUp += (_, _) =>
            {
                _selectedColor = h;
                foreach (var child in colorRow.Children.OfType<Border>())
                {
                    var bg = ((SolidColorBrush)child.Background).Color.ToString();
                    child.BorderThickness = new Thickness(
                        string.Equals(bg,
                            ((SolidColorBrush)DH.B(h)).Color.ToString(),
                            StringComparison.OrdinalIgnoreCase) ? 2 : 0);
                }
            };
            colorRow.Children.Add(dot);
        }
        stack.Children.Add(colorRow);

        var okBtn = DH.Btn("Salvar");
        var cancelBtn = DH.Btn("Cancelar", cancel: true);

        okBtn.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(_nameBox.Text))
            {
                MessageBox.Show("Nome obrigatório.", "Cliente");
                return;
            }
            Result = new(_nameBox.Text.Trim(), _urlBox.Text.Trim(),
                         _notesBox.Text.Trim(), _selectedColor);
            DialogResult = true;
        };
        cancelBtn.Click += (_, _) => DialogResult = false;

        stack.Children.Add(DH.BtnRow(cancelBtn, okBtn));
        Content = stack;
    }
}

// =============================================================================
//  Credencial
// =============================================================================

public class VaultCredentialDialog : Window
{
    public record CredResult(
        string Label, string Username, string Password,
        string Extra, string Notes);

    public CredResult? Result { get; private set; }

    private readonly ComboBox _labelBox;
    private readonly TextBox _userBox, _extraBox, _notesBox;
    private readonly PasswordBox _pwdBox;

    public VaultCredentialDialog(Window owner, VaultCredential? existing)
    {
        Owner = owner;
        Style = (Style)DH.Res["DlgWindow"];
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Title = existing is null ? "Nova Credencial" : "Editar Credencial";
        Width = 500;

        var stack = new StackPanel { Margin = new Thickness(32, 28, 32, 28) };
        stack.Children.Add(DH.Title(existing is null ? "🔑  Nova credencial" : "✏  Editar credencial"));
        stack.Children.Add(DH.Sep());

        // Rótulo
        stack.Children.Add(DH.FieldLabel("Tipo / Rótulo *"));
        _labelBox = DH.Combo(VaultViewModel.LabelPresets, existing?.Label ?? "");
        stack.Children.Add(_labelBox);

        // Usuário (linha inteira)
        stack.Children.Add(DH.FieldLabel("Usuário"));
        _userBox = DH.Field(existing?.Username ?? "");
        stack.Children.Add(_userBox);

        // Senha com botão de copiar
        stack.Children.Add(DH.FieldLabel("Senha"));
        var (pb, pwdRow) = DH.PwdWithCopy();
        _pwdBox = pb;
        if (existing is not null) _pwdBox.Password = existing.Password;
        stack.Children.Add(pwdRow);

        // Extra + Notas lado a lado
        _extraBox = DH.Field(existing?.Extra ?? "");
        _notesBox = DH.Field(existing?.Notes ?? "");
        stack.Children.Add(DH.TwoCol("Extra", _extraBox, "Notas", _notesBox));

        var okBtn = DH.Btn("Salvar");
        var cancelBtn = DH.Btn("Cancelar", cancel: true);

        okBtn.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(_labelBox.Text))
            {
                MessageBox.Show("Rótulo obrigatório.");
                return;
            }
            Result = new(
                _labelBox.Text.Trim(), _userBox.Text,
                _pwdBox.Password, _extraBox.Text, _notesBox.Text);
            DialogResult = true;
        };
        cancelBtn.Click += (_, _) => DialogResult = false;

        stack.Children.Add(DH.BtnRow(cancelBtn, okBtn));
        Content = stack;
    }
}

// =============================================================================
//  Link / Ambiente
// =============================================================================

public class VaultLinkDialog : Window
{
    public record LinkResult(string EnvName, string Url, string Username, string Password, string Notes);
    public LinkResult? Result { get; private set; }

    private readonly ComboBox _envBox;
    private readonly TextBox _urlBox, _userBox, _notesBox;
    private readonly PasswordBox _pwdBox;

    public VaultLinkDialog(Window owner, VaultLink? existing)
    {
        Owner = owner;
        Style = (Style)DH.Res["DlgWindow"];
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Title = existing is null ? "Novo Ambiente" : "Editar Ambiente";
        Width = 480;

        var stack = new StackPanel { Margin = new Thickness(32, 28, 32, 28) };
        stack.Children.Add(DH.Title(existing is null ? "🌐  Novo ambiente" : "✏  Editar ambiente"));
        stack.Children.Add(DH.Sep());

        // Ambiente + URL lado a lado
        _envBox = DH.Combo(VaultViewModel.EnvPresets, existing?.EnvName ?? "PRD");
        _urlBox = DH.Field(existing?.Url ?? "https://");
        stack.Children.Add(DH.TwoCol("Ambiente *", _envBox, "URL *", _urlBox, 130));

        // Usuário + Senha lado a lado
        _userBox = DH.Field(existing?.Username ?? "");
        var (pb, pwdRow) = DH.PwdWithCopy();
        _pwdBox = pb;
        if (existing is not null) _pwdBox.Password = existing.Password;

        // Usuário
        stack.Children.Add(DH.FieldLabel("Usuário"));
        stack.Children.Add(_userBox);

        // Senha com copiar
        stack.Children.Add(DH.FieldLabel("Senha"));
        stack.Children.Add(pwdRow);

        // Notas
        stack.Children.Add(DH.FieldLabel("Notas"));
        _notesBox = DH.Field(existing?.Notes ?? "");
        stack.Children.Add(_notesBox);

        var okBtn = DH.Btn("Salvar");
        var cancelBtn = DH.Btn("Cancelar", cancel: true);

        okBtn.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(_envBox.Text) || string.IsNullOrWhiteSpace(_urlBox.Text))
            {
                MessageBox.Show("Ambiente e URL são obrigatórios.");
                return;
            }
            Result = new(_envBox.Text.Trim(), _urlBox.Text.Trim(),
                         _userBox.Text, _pwdBox.Password, _notesBox.Text);
            DialogResult = true;
        };
        cancelBtn.Click += (_, _) => DialogResult = false;

        stack.Children.Add(DH.BtnRow(cancelBtn, okBtn));
        Content = stack;
    }
}
// =============================================================================
//  Conexão (aba Conexões do cliente) — como o gerenciador do XrmToolBox
// =============================================================================

public class VaultConnectionDialog : Window
{
    public VaultConnection? Result { get; private set; }

    public VaultConnectionDialog(Window owner, VaultConnection? existing, int clientId)
    {
        Owner = owner;
        Style = (Style)DH.Res["DlgWindow"];
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Title = existing is null ? "Nova conexão" : "Editar conexão";
        Width = 540;
        SizeToContent = SizeToContent.Height;

        var c = existing ?? new VaultConnection { ClientId = clientId };
        var stack = new StackPanel { Margin = new Thickness(32, 28, 32, 28) };
        stack.Children.Add(DH.Title(existing is null ? "🔌  Nova conexão" : "✏  Editar conexão"));
        stack.Children.Add(DH.Sep());

        var nameBox = DH.Field(c.Name);
        var envBox = DH.Combo(["DEV", "PRD"], c.EnvName);
        envBox.IsEditable = false;
        envBox.SelectedItem = c.EnvName == "PRD" ? "PRD" : "DEV";
        stack.Children.Add(DH.TwoCol("Nome *", nameBox, "Ambiente", envBox, double.NaN, 110));

        stack.Children.Add(DH.FieldLabel("URL do ambiente *"));
        var urlBox = DH.Field(string.IsNullOrEmpty(c.Url) ? "https://" : c.Url);
        stack.Children.Add(urlBox);

        stack.Children.Add(DH.FieldLabel("Tipo de autenticação"));
        var typeBox = DH.Combo(ConnectionAuth.All.Select(ConnectionAuth.Label), ConnectionAuth.Label(c.AuthType));
        typeBox.IsEditable = false;
        typeBox.SelectedIndex = Math.Max(0, Array.IndexOf(ConnectionAuth.All, c.AuthType));
        typeBox.Margin = new Thickness(0, 0, 0, 12);
        stack.Children.Add(typeBox);

        var hint = DH.Warning("");
        hint.TextWrapping = TextWrapping.Wrap;
        hint.Margin = new Thickness(0, 0, 0, 12);
        stack.Children.Add(hint);

        var appIdBox = DH.Field(c.AppId);
        var tenantBox = DH.Field(c.TenantId);
        var appRow = DH.TwoCol("App ID (Client ID)", appIdBox, "Tenant ID (opcional)", tenantBox);
        stack.Children.Add(appRow);

        var redirectBox = DH.Field(c.RedirectUri);
        var userBox = DH.Field(c.Username);
        var userRow = DH.TwoCol("Redirect URI", redirectBox, "Usuário (opcional)", userBox);
        stack.Children.Add(userRow);

        var secretLabel = DH.FieldLabel("");
        var secretBox = DH.PwdBox();
        secretBox.Password = c.Secret;
        secretBox.Margin = new Thickness(0, 0, 0, 12);
        var secretPanel = new StackPanel { Children = { secretLabel, secretBox } };
        stack.Children.Add(secretPanel);

        stack.Children.Add(DH.FieldLabel("Notas"));
        var notesBox = DH.Field(c.Notes);
        stack.Children.Add(notesBox);

        string Type() => ConnectionAuth.All[Math.Max(0, typeBox.SelectedIndex)];
        void Show(UIElement e, bool v) => e.Visibility = v ? Visibility.Visible : Visibility.Collapsed;

        void Apply()
        {
            var t = Type();
            Show(appRow, t != ConnectionAuth.ConnectionString);
            Show(userRow, t is ConnectionAuth.OAuth or ConnectionAuth.DeviceCode);
            Show(redirectBox.Parent as UIElement ?? redirectBox, t == ConnectionAuth.OAuth);
            Show(secretPanel, t is ConnectionAuth.ClientSecret or ConnectionAuth.Certificate or ConnectionAuth.ConnectionString);
            secretLabel.Text = t switch
            {
                ConnectionAuth.ClientSecret => "Client secret *",
                ConnectionAuth.Certificate => "Thumbprint do certificado * (repositório Pessoal do Windows)",
                _ => "Connection string *",
            };
            hint.Text = t switch
            {
                ConnectionAuth.OAuth => "Abre o navegador para você entrar, como no XrmToolBox. Com o App ID da Microsoft não precisa registrar app no tenant.",
                ConnectionAuth.DeviceCode => "Mostra um código para digitar em microsoft.com/devicelogin. Muitas empresas bloqueiam esse fluxo.",
                ConnectionAuth.ClientSecret => "App registration com Application User no ambiente. Informe o App ID do app, não o da Microsoft.",
                ConnectionAuth.Certificate => "App registration com certificado instalado neste computador.",
                _ => "Formato do XrmToolBox / ServiceClient. Ex.: AuthType=ClientSecret;Url=https://org.crm.dynamics.com;ClientId=...;ClientSecret=...",
            };
        }
        typeBox.SelectionChanged += (_, _) =>
        {
            // App ID da Microsoft não serve para client secret / certificado
            if (Type() is ConnectionAuth.ClientSecret or ConnectionAuth.Certificate && appIdBox.Text == ConnectionAuth.MicrosoftAppId)
                appIdBox.Text = "";
            if (Type() is ConnectionAuth.OAuth or ConnectionAuth.DeviceCode && string.IsNullOrWhiteSpace(appIdBox.Text))
                appIdBox.Text = ConnectionAuth.MicrosoftAppId;
            Apply();
        };
        Apply();

        var okBtn = DH.Btn("Salvar");
        var cancelBtn = DH.Btn("Cancelar", cancel: true);
        okBtn.Click += (_, _) =>
        {
            var t = Type();
            var r = c with
            {
                Name = nameBox.Text.Trim(),
                EnvName = envBox.SelectedItem as string ?? "DEV",
                Url = urlBox.Text.Trim().TrimEnd('/'),
                AuthType = t,
                AppId = appIdBox.Text.Trim(),
                TenantId = tenantBox.Text.Trim(),
                RedirectUri = string.IsNullOrWhiteSpace(redirectBox.Text) ? ConnectionAuth.DefaultRedirectUri : redirectBox.Text.Trim(),
                Username = userBox.Text.Trim(),
                Secret = t is ConnectionAuth.OAuth or ConnectionAuth.DeviceCode ? "" : secretBox.Password.Trim(),
                Notes = notesBox.Text,
            };
            if (t == ConnectionAuth.ConnectionString && (r.Url.Length == 0 || r.Url == "https:"))
            {
                try { r = r with { Url = ConnectionAuth.FromConnectionString(r).Url.TrimEnd('/') }; }
                catch (ArgumentException) { MessageBox.Show("Connection string inválida.", "Conexão"); return; }
            }

            string? erro = null;
            if (r.Name.Length == 0) erro = "Dê um nome à conexão.";
            else if (!Uri.TryCreate(r.Url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps) erro = "Informe a URL https:// do ambiente.";
            else if (t != ConnectionAuth.OAuth && t != ConnectionAuth.DeviceCode && r.Secret.Length == 0) erro = secretLabel.Text.TrimEnd(' ', '*') + " é obrigatório.";
            else if (t is ConnectionAuth.ClientSecret or ConnectionAuth.Certificate && r.AppId.Length == 0) erro = "Informe o App ID do app registration.";
            if (erro is not null) { MessageBox.Show(erro, "Conexão"); return; }

            if (r.AppId.Length == 0) r = r with { AppId = ConnectionAuth.MicrosoftAppId };
            Result = r;
            DialogResult = true;
        };
        cancelBtn.Click += (_, _) => DialogResult = false;

        stack.Children.Add(DH.BtnRow(cancelBtn, okBtn));
        Content = stack;
    }
}

// =============================================================================
//  Snippet / nota (aba Snippets do cliente)
// =============================================================================

public class VaultSnippetDialog : Window
{
    public VaultSnippet? Result { get; private set; }

    public VaultSnippetDialog(Window owner, VaultSnippet? existing, int clientId)
    {
        Owner = owner;
        Style = (Style)DH.Res["DlgWindow"];
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Title = existing is null ? "Novo snippet" : "Editar snippet";
        Width = 640;

        var stack = new StackPanel { Margin = new Thickness(32, 28, 32, 28) };
        stack.Children.Add(DH.Title(existing is null ? "Novo snippet ou nota" : "Editar snippet"));
        stack.Children.Add(DH.Sep());

        var env = DH.Combo(["Geral", .. VaultViewModel.EnvPresets], existing?.EnvName ?? "Geral");
        var kind = DH.Combo(VaultSnippet.Kinds, existing?.Kind ?? "Nota");
        stack.Children.Add(DH.TwoCol("Ambiente", env, "Tipo", kind, 200));

        stack.Children.Add(DH.FieldLabel("Título *"));
        var title = DH.Field(existing?.Title ?? "");
        stack.Children.Add(title);

        stack.Children.Add(DH.FieldLabel("Conteúdo"));
        var content = DH.Field(existing?.Content ?? "");
        content.AcceptsReturn = true;
        content.AcceptsTab = true;
        content.Height = 260;
        content.TextWrapping = TextWrapping.NoWrap;
        content.VerticalContentAlignment = VerticalAlignment.Top;
        content.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        content.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        content.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        stack.Children.Add(content);

        var ok = DH.Btn("Salvar");
        var cancel = DH.Btn("Cancelar", cancel: true);
        ok.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(title.Text)) { MessageBox.Show("Dê um título ao snippet."); return; }
            Result = new VaultSnippet
            {
                Id = existing?.Id ?? 0,
                ClientId = clientId,
                EnvName = string.IsNullOrWhiteSpace(env.Text) ? "Geral" : env.Text.Trim(),
                Kind = string.IsNullOrWhiteSpace(kind.Text) ? "Nota" : kind.Text.Trim(),
                Title = title.Text.Trim(),
                Content = content.Text,
            };
            DialogResult = true;
        };
        cancel.Click += (_, _) => DialogResult = false;
        stack.Children.Add(DH.BtnRow(cancel, ok));
        Content = stack;
    }
}
