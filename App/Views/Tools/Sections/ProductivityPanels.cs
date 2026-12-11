// =============================================================================
//  ProductivityPanels.cs — Telas "Gerar código" (early-bound C# / TypeScript) e
//  "Assistente de IA" (explica FetchXML, erro de plugin, fluxo).
// =============================================================================

using D365Assistant.ViewModels;
using D365Assistant.Views.Theme;
using D365Assistant.Views.Tools.Components;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static D365Assistant.Views.Tools.Components.ModernUi;

namespace D365Assistant.Views.Tools.Sections;

public static class ProductivityPanels
{
    public static UIElement CodeGen(CodeGenViewModel vm)
    {
        void Run() { if (vm.GenerateCommand.CanExecute(null)) vm.GenerateCommand.Execute(null); }
        var fields = new StackPanel
        {
            Children =
            {
                Borderless(nameof(vm.TableNames), "Tabelas pelo nome lógico: account, contact, new_projeto", 16, Run),
                SubField("", Borderless(nameof(vm.EnvironmentUrl), "URL do ambiente, ex.: https://org.crm2.dynamics.com", onEnter: Run)),
                SubField("", Borderless(nameof(vm.Namespace), "Namespace do C#", onEnter: Run)),
            },
        };
        var go = GoStop("", "Gerar (Enter)", vm.GenerateCommand, vm.CancelCommand, nameof(vm.IsBusy));
        var langs = ChipGroup(["C# early-bound", "TypeScript (web resources)"], 0, i => vm.TypeScript = i == 1);
        langs.Margin = new Thickness(4, 12, 0, 0);

        var copy = Secondary("Copiar", "");
        copy.Click += (_, _) => { if (vm.Output.Length > 0) Clipboard.SetText(vm.Output); };
        var save = Secondary("Salvar", "");
        save.Click += (_, _) =>
        {
            if (vm.Output.Length == 0) { vm.StatusText = "Nada para salvar: gere o código primeiro."; return; }
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                FileName = vm.FileName,
                Filter = vm.TypeScript ? "TypeScript (*.ts)|*.ts" : "C# (*.cs)|*.cs",
            };
            if (dlg.ShowDialog() != true) return;
            File.WriteAllText(dlg.FileName, vm.Output);
            vm.StatusText = $"✓ Salvo: {dlg.FileName}";
        };

        var output = OutputBox(nameof(vm.Output), mono: true);
        var body = Body(vm, Header(Status(nameof(vm.StatusText)), copy, save), BusyBar(nameof(vm.IsBusy)),
            WithEmpty(Panel(output, 4), EmptyState("", "O código gerado aparece aqui."), () => vm.Output.Length == 0, null),
            nameof(vm.Output));
        return Page(vm, body, CommandBar("", fields, go), langs);
    }

    public static UIElement AiAssistant(AiAssistantViewModel vm)
    {
        var input = Borderless(nameof(vm.Input), "Cole aqui o FetchXML, o erro do plugin ou a definição do fluxo (Ctrl+Enter explica)", 14);
        input.AcceptsReturn = true;
        input.AcceptsTab = true;
        input.TextWrapping = TextWrapping.Wrap;
        input.FontFamily = new FontFamily(MonoFont);
        input.MinHeight = 60;
        input.MaxHeight = 220;
        input.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        input.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control && vm.ExplainCommand.CanExecute(null))
            {
                vm.ExplainCommand.Execute(null);
                e.Handled = true;
            }
        };
        var go = GoStop("", "Explicar (Ctrl+Enter)", vm.ExplainCommand, vm.CancelCommand, nameof(vm.IsBusy));
        var kinds = ChipGroup(AiAssistantViewModel.Kinds, vm.KindIndex, i => vm.KindIndex = i);
        kinds.Margin = new Thickness(4, 12, 0, 0);

        var copy = Secondary("Copiar", "");
        copy.Click += (_, _) => { if (vm.Output.Length > 0) Clipboard.SetText(vm.Output); };

        var output = OutputBox(nameof(vm.Output), mono: false);
        var body = Body(vm, Header(Status(nameof(vm.StatusText)), copy), BusyBar(nameof(vm.IsBusy)),
            WithEmpty(Panel(output, 4), EmptyState("", "A explicação aparece aqui. Usa a chave do Gemini das Configurações."), () => vm.Output.Length == 0, null),
            nameof(vm.Output));
        return Page(vm, body, CommandBar("", input, go), kinds);
    }

    private static TextBox OutputBox(string binding, bool mono)
    {
        var tb = new TextBox
        {
            IsReadOnly = true,
            TextWrapping = mono ? TextWrapping.NoWrap : TextWrapping.Wrap,
            FontFamily = new FontFamily(mono ? MonoFont : "Segoe UI Variable Text, Segoe UI"),
            FontSize = mono ? 12 : 13.5,
            Background = Brushes.Transparent,
            Foreground = AppTheme.Brush(AppTheme.Text),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(12),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        tb.SetBinding(TextBox.TextProperty, ToolsUiFactory.Bind(binding));
        return tb;
    }

    /// <summary>Cabeçalho + barra de progresso em cima, saída no resto; o vazio some quando a saída muda.</summary>
    private static DockPanel Body(System.ComponentModel.INotifyPropertyChanged notify, UIElement header, UIElement busy,
        Grid withEmpty, string outputProp)
    {
        notify.PropertyChanged += (_, e) => { if (e.PropertyName == outputProp) Refresh(withEmpty); };
        var dock = new DockPanel();
        DockPanel.SetDock(header, Dock.Top); dock.Children.Add(header);
        DockPanel.SetDock(busy, Dock.Top); dock.Children.Add(busy);
        dock.Children.Add(withEmpty);
        return dock;
    }
}
