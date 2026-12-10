// =============================================================================
//  AppMessageBox.cs — MessageBox no layout do app (grafite, texto creme, pílulas)
//  Fica no namespace raiz D365Assistant de propósito: dentro dele, "MessageBox"
//  resolve para esta classe antes do System.Windows.MessageBox, então todas as
//  chamadas existentes ganham o visual novo sem mudar nenhuma linha.
// =============================================================================

using D365Assistant.Views;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace D365Assistant;

internal static class MessageBox
{
    public static MessageBoxResult Show(string text)
        => Show(null, text, "Grimório", MessageBoxButton.OK, MessageBoxImage.None);

    public static MessageBoxResult Show(string text, string caption)
        => Show(null, text, caption, MessageBoxButton.OK, MessageBoxImage.None);

    public static MessageBoxResult Show(string text, string caption, MessageBoxButton buttons)
        => Show(null, text, caption, buttons, MessageBoxImage.None);

    public static MessageBoxResult Show(string text, string caption, MessageBoxButton buttons, MessageBoxImage icon)
        => Show(null, text, caption, buttons, icon);

    public static MessageBoxResult Show(Window? owner, string text, string caption, MessageBoxButton buttons, MessageBoxImage icon)
    {
        // Fora da thread de UI (ex.: erro fatal em outra thread) não dá para criar janela WPF.
        var app = Application.Current;
        if (app is null || !app.Dispatcher.CheckAccess())
            return System.Windows.MessageBox.Show(text, caption, buttons, icon);

        owner ??= app.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
                  ?? (app.MainWindow is { IsVisible: true } main ? main : null);

        var (glyph, color) = icon switch
        {
            MessageBoxImage.Error => ("", "#F85149"),
            MessageBoxImage.Warning => ("", "#D29922"),
            MessageBoxImage.Question => ("", "#7AA2F7"),
            MessageBoxImage.Information => ("", "#7AA2F7"),
            _ => ("", ""),
        };

        var dlg = new Window
        {
            Title = caption,
            Width = 460,
            Owner = owner,
            ShowInTaskbar = owner is null,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            Style = (Style)DH.Res["DlgWindow"],
        };

        var stack = new StackPanel { Margin = new Thickness(28, 24, 28, 24) };

        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        if (glyph.Length > 0)
            head.Children.Add(new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 18,
                Foreground = DH.B(color),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0),
            });
        var title = DH.Title(caption);
        title.Margin = new Thickness(0);
        title.TextWrapping = TextWrapping.Wrap;
        head.Children.Add(title);
        stack.Children.Add(head);

        stack.Children.Add(new TextBox
        {
            // TextBox só leitura: o texto pode ser selecionado e copiado (útil em erros)
            Text = text,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = DH.B("#ECEBE6"),
            FontSize = 13,
            MaxHeight = 420,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(0, 0, 0, 20),
        });

        var result = buttons switch
        {
            MessageBoxButton.OK => MessageBoxResult.OK,
            MessageBoxButton.YesNo => MessageBoxResult.No,
            _ => MessageBoxResult.Cancel,
        };

        Button Make(string label, MessageBoxResult r, bool primary)
        {
            var b = DH.Btn(label, cancel: !primary);
            b.IsDefault = primary;
            b.Click += (_, _) => { result = r; dlg.Close(); };
            return b;
        }

        var row = buttons switch
        {
            MessageBoxButton.OKCancel => DH.BtnRow(Make("Cancelar", MessageBoxResult.Cancel, false), Make("OK", MessageBoxResult.OK, true)),
            MessageBoxButton.YesNo => DH.BtnRow(Make("Não", MessageBoxResult.No, false), Make("Sim", MessageBoxResult.Yes, true)),
            MessageBoxButton.YesNoCancel => DH.BtnRow(Make("Cancelar", MessageBoxResult.Cancel, false),
                                                      Make("Não", MessageBoxResult.No, false), Make("Sim", MessageBoxResult.Yes, true)),
            _ => DH.BtnRow(Make("OK", MessageBoxResult.OK, true)),
        };
        stack.Children.Add(row);

        // Esc fecha com o mesmo resultado do X (como o MessageBox do Windows)
        dlg.KeyDown += (_, e) => { if (e.Key == Key.Escape) dlg.Close(); };
        dlg.Content = stack;
        dlg.ShowDialog();
        return result;
    }
}
