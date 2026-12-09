// =============================================================================
//  FormPreviewPanel.cs — Tela "Pré-visualizar formulário" (antigo Validador de
//  Formulario Site do uteis). Cola o link ou o código do formulário do Journeys
//  e abre no navegador por um endereço localhost.
// =============================================================================

using D365Assistant.Core.Services.Tools;
using Serilog;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using static D365Assistant.Views.Tools.Components.ModernUi;

namespace D365Assistant.Views.Tools.Sections;

public static class FormPreviewPanel
{
    private static readonly FormPreviewServer Server = new();

    public static UIElement Build()
    {
        var input = Borderless(null, "Link do formulário (https://assets-...mkt.dynamics.com/...) ou código de incorporação", 15);
        input.AcceptsReturn = true;
        input.TextWrapping = TextWrapping.Wrap;
        input.MaxHeight = 160;
        input.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;

        var status = Status(text: "Abre o formulário numa página local, como no site, para conferir campos e envio.");
        var go = Primary("Abrir no navegador");
        go.VerticalAlignment = VerticalAlignment.Top;
        go.Click += (_, _) =>
        {
            try
            {
                var address = Server.Publish(FormPreview.BuildHtml(input.Text));
                Process.Start(new ProcessStartInfo(address) { UseShellExecute = true });
                status.Text = $"✓ Aberto em {address}. Mudou o formulário? Clique de novo e recarregue a página.";
            }
            catch (ArgumentException ex) { status.Text = $"✗ {ex.Message}"; }
            catch (Exception ex) { Log.Warning(ex, "[FormPreview] Falha"); status.Text = $"✗ {ex.Message}"; }
        };

        var tips = new StackPanel { Margin = new Thickness(6, 4, 0, 0) };
        foreach (var t in new[]
        {
            "Link: no Journeys, abra o formulário, Publicar e copie o link do formulário independente.",
            "Código de incorporação: cole o bloco <div data-form-id ...> com o <script>; ele entra na página como está.",
            "O formulário envia de verdade: use dados de teste.",
        })
        {
            var h = Hint("•  " + t, 12.5);
            h.TextWrapping = TextWrapping.Wrap;
            h.Margin = new Thickness(0, 0, 0, 6);
            tips.Children.Add(h);
        }

        var body = new DockPanel();
        var header = Header(status);
        DockPanel.SetDock(header, Dock.Top);
        body.Children.Add(header);
        body.Children.Add(new Grid
        {
            Children =
            {
                EmptyState("", "O formulário abre no seu navegador padrão."),
            },
        });
        DockPanel.SetDock(tips, Dock.Top);
        body.Children.Insert(1, tips);

        return Page(null, body, CommandBar("", input, go));
    }
}
