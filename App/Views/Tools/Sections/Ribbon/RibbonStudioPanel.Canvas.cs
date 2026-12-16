// =============================================================================
//  RibbonStudioPanel.Canvas.cs — Área central do Ribbon Studio: árvore, prévia
//  da barra, cartões dos grupos (com arrastar), simulação e a gaveta de listas.
// =============================================================================

using D365Assistant.Core.Services.Tools.Ribbon;
using D365Assistant.Views.Theme;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using static D365Assistant.Views.Tools.Components.ModernUi;

namespace D365Assistant.Views.Tools.Sections.Ribbon;

public sealed partial class RibbonStudioPanel
{
    private sealed record DrawerRow(string Id, string Badge, string Detail);

    private const double TwoColumnsFrom = 520;
    private readonly StackPanel _tree = new() { Margin = new Thickness(0, 0, 8, 0) }, _properties = new() { Margin = new Thickness(0, 0, 10, 0) };
    private readonly DockPanel _center = new();
    private readonly ScrollViewer _cardsScroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBox _treeFilter = Borderless(null, "Filtrar abas e botões", 12.5);
    private Border _treePanel = null!;
    private readonly HashSet<string> _collapsed = [];

    private readonly WrapPanel _drawerChips = new();
    private readonly DockPanel _drawerBody = new() { Height = 230, Visibility = Visibility.Collapsed };
    private readonly TextBox _drawerFilter = Borderless(null, "Filtrar", 12.5);
    private readonly ListBox _drawerList = CardList(CardTemplate(nameof(DrawerRow.Id), nameof(DrawerRow.Badge), sub: nameof(DrawerRow.Detail),
        badgeColors: [("Seu", AppTheme.Blue), ("Novo", AppTheme.Green), ("Alterado", AppTheme.Yellow), ("Removido", AppTheme.Red)], badgeWidth: 76));
    private int _drawer = -1;
    private List<DrawerRow> _drawerRows = [];

    private int _selectedCount = 1;
    private bool _showHidden;

    private Grid BuildCanvas()
    {
        _treeFilter.TextChanged += (_, _) => RenderTree();
        _center.SizeChanged += (_, e) =>
        {
            if (!_simulating && e.NewSize.Width < TwoColumnsFrom != e.PreviousSize.Width < TwoColumnsFrom) RenderCanvas();
        };
        var treeBody = new DockPanel();
        var filter = SubField("\uE721", _treeFilter);
        filter.Margin = new Thickness(6, 0, 0, 10);
        DockPanel.SetDock(filter, Dock.Top);
        treeBody.Children.Add(filter);
        treeBody.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _tree });
        _treePanel = Panel(treeBody, 12);
        _treePanel.Margin = new Thickness(0, 0, 12, 0);

        var side = Panel(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _properties }, 16);
        side.Margin = new Thickness(12, 0, 0, 0);

        var columns = new Grid();
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 260 });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(304) });
        _treePanel.Width = 224;
        Grid.SetColumn(_center, 1);
        Grid.SetColumn(side, 2);
        columns.Children.Add(_treePanel);
        columns.Children.Add(_center);
        columns.Children.Add(side);

        _drawerFilter.TextChanged += (_, _) => FilterDrawer();
        var drawerSearch = SubField("\uE721", _drawerFilter);
        drawerSearch.Margin = new Thickness(4, 4, 0, 8);
        DockPanel.SetDock(drawerSearch, Dock.Top);
        _drawerBody.Children.Add(drawerSearch);
        _drawerBody.Children.Add(_drawerList);
        _drawerList.MouseDoubleClick += (_, _) =>
        {
            if (_drawerList.SelectedItem is not DrawerRow r) return;
            try { Clipboard.SetText(r.Id); _status.Text = $"Copiado: {r.Id}"; }
            catch (System.Runtime.InteropServices.ExternalException) { _status.Text = "✗ A área de transferência está em uso. Tente de novo."; }
        };
        _drawerList.ToolTip = "Duplo clique copia o Id";
        var drawer = Panel(new StackPanel { Children = { _drawerChips, _drawerBody } }, 12);
        drawer.Padding = new Thickness(14, 10, 14, 4);
        drawer.Margin = new Thickness(0, 12, 0, 0);

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(drawer, 1);
        grid.Children.Add(columns);
        grid.Children.Add(drawer);
        return grid;
    }

    // ── Redesenho ─────────────────────────────────────────────────────────────

    /// <summary>Relê o rascunho e redesenha tudo.</summary>
    private void Reload()
    {
        RebuildTabs();
        Render();
    }

    private void RebuildTabs()
    {
        _tabs = _draft?.Tree(_place) ?? [];
        if (_tabs.All(t => t.Id != _tabId))
            // A aba principal costuma ser a única com botões da equipe e a com mais botões.
            _tabId = _tabs.OrderByDescending(t => RibbonDraft.Flatten(t.Children).Count(n => n.Mine)).ThenByDescending(t => RibbonDraft.Flatten(t.Children).Count()).FirstOrDefault()?.Id;
    }

    private void Render()
    {
        RenderCanvas();
        RenderProperties();
    }

    private void RenderCanvas()
    {
        var changes = _draft?.Changes().Count ?? 0;
        _undo.IsEnabled = _draft?.CanUndo == true;
        _redo.IsEnabled = _draft?.CanRedo == true;
        _backups.IsEnabled = _xml.IsEnabled = _draft is not null;
        _publish.IsEnabled = changes > 0;
        _publish.Content = changes > 0 ? $"Revisar e publicar · {changes}" : "Revisar e publicar";
        _treePanel.Visibility = _simulating ? Visibility.Collapsed : Visibility.Visible;

        RenderTree();
        _center.Children.Clear();
        if (_draft is null)
            _center.Children.Add(EmptyState("\uE8FD", "Carregue uma tabela para ver os botões do grid, do formulário e do subgrid."));
        else if (_simulating) RenderSimulation();
        else RenderCards();
        RenderDrawer(changes);
    }

    /// <summary>
    /// Depois de gravar um campo: redesenha sem refazer o painel da direita (perderia o foco) e só
    /// quando o mouse soltar, senão o item clicado some antes do clique terminar.
    /// </summary>
    private async void RenderAfterFieldEdit()
    {
        while (Mouse.LeftButton == MouseButtonState.Pressed) await Task.Delay(30);
        RebuildTabs();
        RenderCanvas();
    }

    private void Select(string id)
    {
        CommitPending();
        _selectedId = id;
        if (_tabs.Find(t => t.Id == id || RibbonDraft.Flatten(t.Children).Any(n => n.Id == id)) is { } tab) _tabId = tab.Id;
        Render();
    }

    /// <summary>Da aba até o nó.</summary>
    private List<RibbonNode> PathTo(string id)
    {
        static List<RibbonNode>? Find(IEnumerable<RibbonNode> nodes, string id)
        {
            foreach (var n in nodes)
                if (n.Id == id) return [n];
                else if (Find(n.Children, id) is { } rest) return [n, .. rest];
            return null;
        }
        return Find(_tabs, id) ?? [];
    }

    /// <summary>Botões da barra, sem os ocultados (eles ou o grupo).</summary>
    private List<RibbonNode> BarButtons() =>
        RibbonDraft.Buttons(_tabs.Where(t => !t.Hidden)).Where(b => !PathTo(b.Id).Any(n => n.Hidden)).ToList();

    private RibbonNode? Selected => _selectedId is null ? null : RibbonDraft.Flatten(_tabs).FirstOrDefault(n => n.Id == _selectedId);

    private static TextBlock Text(string text, double size = 12.5, Color? color = null, bool bold = false) => new()
    {
        Text = text,
        FontSize = size,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        Foreground = AppTheme.Brush(color ?? AppTheme.Text),
        VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    /// <summary>Linha clicável; também responde a Tab e Enter.</summary>
    private static Border Clickable(UIElement child, string name, bool selected, Action click)
    {
        var normal = selected ? AppTheme.Brush(AppTheme.RowSelected) : Brushes.Transparent;
        var row = new Border
        {
            Child = child, Background = normal, CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 5, 8, 5),
            BorderThickness = new Thickness(1), BorderBrush = selected ? AppTheme.Brush(AppTheme.Accent) : Brushes.Transparent,
            Cursor = Cursors.Hand, Focusable = true, FocusVisualStyle = null,
        };
        System.Windows.Automation.AutomationProperties.SetName(row, name);
        row.MouseEnter += (_, _) => { if (!selected) row.Background = AppTheme.Brush(AppTheme.RowHover); };
        row.MouseLeave += (_, _) => row.Background = normal;
        row.GotKeyboardFocus += (_, _) => row.BorderBrush = AppTheme.Brush(AppTheme.Accent);
        row.LostKeyboardFocus += (_, _) => { if (!selected) row.BorderBrush = Brushes.Transparent; };
        row.MouseLeftButtonUp += (_, _) => click();
        row.KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Space) { e.Handled = true; click(); } };
        return row;
    }

    private static Border Dot() => new()
    {
        Width = 7, Height = 7, CornerRadius = new CornerRadius(4), Background = AppTheme.Brush(AppTheme.Blue),
        Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Customizado pela sua equipe",
    };

    // ── Árvore ────────────────────────────────────────────────────────────────

    private void RenderTree()
    {
        _tree.Children.Clear();
        var filter = _treeFilter.Text.Trim();
        bool Matches(RibbonNode n) => filter.Length == 0 || n.Label.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
            || n.Id.Contains(filter, StringComparison.OrdinalIgnoreCase) || n.Children.Any(Matches);

        void Add(RibbonNode n, int level)
        {
            if (!Matches(n)) return;
            // Só a aba atual começa aberta; filtrar abre tudo.
            var open = filter.Length > 0 || (n.Kind == "Tab" ? n.Id == _tabId && !_collapsed.Contains(n.Id) : !_collapsed.Contains(n.Id));
            var row = new DockPanel();
            var right = Text(n.Children.Count > 0 || n.Kind is "Tab" or "Group" ? n.Children.Count.ToString() : n.Sequence.ToString(), 11, AppTheme.TextMuted);
            right.Margin = new Thickness(7, 0, 0, 0);
            DockPanel.SetDock(right, Dock.Right);
            row.Children.Add(right);
            if (n.Mine)
            {
                var dot = Dot();
                DockPanel.SetDock(dot, Dock.Right);
                row.Children.Add(dot);
            }
            var chevron = Icon(open ? "\uE70D" : "\uE76C", 9, AppTheme.TextSub);
            chevron.Width = 16;
            chevron.Visibility = n.Children.Count > 0 ? Visibility.Visible : Visibility.Hidden;
            chevron.Margin = new Thickness(level * 12, 0, 0, 0);
            row.Children.Add(chevron);
            var label = Text(n.Label, 12.5, n.Hidden ? AppTheme.TextMuted : AppTheme.Text);
            if (n.Hidden) label.TextDecorations = TextDecorations.Strikethrough;
            row.Children.Add(label);
            var item = Clickable(row, n.Label, n.Id == _selectedId, () =>
            {
                if (n.Kind is "Tab" or "Group")
                {
                    if (n.Kind == "Tab" && n.Id != _tabId) _collapsed.Remove(n.Id);
                    else if (!_collapsed.Add(n.Id)) _collapsed.Remove(n.Id);
                }
                Select(n.Id);
            });
            item.ToolTip = n.Id;
            _tree.Children.Add(item);
            if (open) foreach (var c in n.Children) Add(c, level + 1);
        }
        foreach (var t in _tabs) Add(t, 0);

        // Os ocultos já publicados não vêm no ribbon completo: sem esta lista não daria para reexibir.
        var hidden = _draft?.HiddenIds(_place) ?? [];
        if (hidden.Count == 0) return;
        var title = Text($"Ocultos pela equipe ({hidden.Count})", 11.5, AppTheme.TextSub);
        title.Margin = new Thickness(8, 14, 0, 4);
        _tree.Children.Add(title);
        foreach (var id in hidden)
        {
            var show = AppTheme.Button("Reexibir", AppTheme.Btn.Ghost, small: true);
            show.Click += (_, _) => Apply(d => d.Unhide(id), "Reexibido. Se ele já estava oculto no ambiente, volta a aparecer aqui depois de publicar.");
            DockPanel.SetDock(show, Dock.Right);
            var row = new DockPanel { Margin = new Thickness(8, 0, 0, 0), ToolTip = id };
            row.Children.Add(show);
            row.Children.Add(Text(RibbonDraft.Humanize(id), 12.5, AppTheme.TextMuted));
            _tree.Children.Add(row);
        }
    }

    // ── Editar: prévia e cartões ──────────────────────────────────────────────

    private void RenderCards()
    {
        var preview = new StackPanel();
        var title = Row(8, Text("Como o usuário vê", 13, bold: true), Text("sem aplicar as regras; use Simular para isso", 11.5, AppTheme.TextMuted));
        title.Margin = new Thickness(2, 0, 0, 8);
        preview.Children.Add(title);
        var bar = new Border { Background = AppTheme.Brush(AppTheme.Bg), CornerRadius = new CornerRadius(10), Padding = new Thickness(4) };
        FillBar(bar, BarButtons(), b => BarButton(b, AppTheme.Text, b.Id == _selectedId));
        preview.Children.Add(bar);
        var top = Panel(preview, 12);
        top.Margin = new Thickness(0, 0, 0, 12);
        DockPanel.SetDock(top, Dock.Top);
        _center.Children.Add(top);

        var columns = new Grid();
        var wide = _center.ActualWidth >= TwoColumnsFrom;
        columns.ColumnDefinitions.Add(new ColumnDefinition());
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = wide ? new GridLength(1, GridUnitType.Star) : new GridLength(0) });
        var stacks = new[] { new StackPanel { Margin = new Thickness(0, 0, 6, 0) }, new StackPanel { Margin = new Thickness(6, 0, 6, 0) } };
        Grid.SetColumn(stacks[1], 1);
        var sizes = new int[2];
        foreach (var group in _tabs.Find(t => t.Id == _tabId)?.Children ?? [])
        {
            var i = !wide || sizes[0] <= sizes[1] ? 0 : 1; // na coluna mais curta
            sizes[i] += group.Children.Count + 3;
            stacks[i].Children.Add(GroupCard(group));
        }
        foreach (var s in stacks) columns.Children.Add(s);
        _cardsScroll.Content = columns;
        _center.Children.Add(_cardsScroll);
    }

    private Border GroupCard(RibbonNode group)
    {
        var body = new StackPanel();
        body.Children.Add(Text(group.Label, 13.5, bold: true));
        var template = Text((string?)group.Xml.Attribute("Template") ?? "", 11, AppTheme.TextMuted);
        template.FontFamily = new FontFamily(MonoFont);
        template.Margin = new Thickness(0, 2, 0, 8);
        body.Children.Add(template);
        if (group.Children.Count == 0)
        {
            var empty = Text("Nenhum botão neste grupo", 12, AppTheme.TextMuted);
            empty.Margin = new Thickness(9, 2, 0, 6);
            body.Children.Add(empty);
        }
        foreach (var b in group.Children) body.Children.Add(ButtonRow(group, b));

        var add = AppTheme.Button("+  Adicionar botão", AppTheme.Btn.Ghost, small: true);
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.Click += (_, _) =>
        {
            if (RibbonDialogs.Ask("Novo botão", $"Rótulo do botão em {group.Label}", "Adicionar") is not { } label) return;
            Apply(d => _selectedId = d.AddButton(_place, Fresh(d, group), label, Prefix), "Botão criado. Agora defina a ação e as regras no painel ao lado.");
        };
        body.Children.Add(add);

        var card = Panel(body, 12);
        card.Margin = new Thickness(0, 0, 0, 12);
        card.AllowDrop = true;
        card.DragOver += (_, e) => Highlight(card, e);
        card.DragLeave += (_, _) => card.BorderBrush = AppTheme.Brush(AppTheme.Border);
        card.Drop += (_, e) => Drop(e, group, null);
        return card;
    }

    private static void Highlight(Border target, DragEventArgs e)
    {
        var ok = e.Data.GetDataPresent(typeof(RibbonNode));
        e.Effects = ok ? DragDropEffects.Move : DragDropEffects.None;
        if (ok) target.BorderBrush = AppTheme.Brush(AppTheme.Accent);
        e.Handled = true;
    }

    private Border ButtonRow(RibbonNode group, RibbonNode b)
    {
        var editable = b.Mine && _draft!.CanEdit(b.Id);
        var row = new DockPanel();
        var sequence = Text(b.Sequence.ToString(), 11, AppTheme.TextMuted);
        sequence.MinWidth = 30;
        sequence.TextAlignment = TextAlignment.Right;
        DockPanel.SetDock(sequence, Dock.Right);
        row.Children.Add(sequence);
        var tag = new Border
        {
            CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 2, 8, 2), VerticalAlignment = VerticalAlignment.Center,
            Background = AppTheme.AlphaBrush(b.Mine ? AppTheme.Blue : AppTheme.Gray, 0x28),
            Child = Text(b.Hidden ? "Oculto" : b.Mine ? "Seu" : "Padrão", 10.5, b.Mine ? AppTheme.Blue : AppTheme.TextSub),
        };
        DockPanel.SetDock(tag, Dock.Right);
        row.Children.Add(tag);
        var handle = Icon(editable ? "\uE76F" : "\uE72E", 11, AppTheme.TextMuted);
        handle.Width = 20;
        handle.ToolTip = editable ? "Arraste para mudar a posição" : "Padrão ou de outra solução: só dá para ocultar ou duplicar";
        row.Children.Add(handle);
        var icon = Icon(Glyph(b.Icon), 12.5, AppTheme.Text);
        icon.Width = 22;
        row.Children.Add(icon);
        var label = Text(b.Label + (b.Children.Count > 0 ? $"  ▾ {b.Children.Count}" : ""), 12.5, b.Hidden ? AppTheme.TextMuted : AppTheme.Text);
        if (b.Hidden) label.TextDecorations = TextDecorations.Strikethrough;
        row.Children.Add(label);

        var item = Clickable(row, b.Label, b.Id == _selectedId, () => Select(b.Id));
        item.ToolTip = b.Id;
        item.AllowDrop = true;
        item.DragOver += (_, e) => Highlight(item, e);
        item.DragLeave += (_, _) => item.BorderBrush = b.Id == _selectedId ? AppTheme.Brush(AppTheme.Accent) : Brushes.Transparent;
        item.Drop += (_, e) =>
        {
            // Na metade de baixo, entra depois deste; na de cima, antes.
            var after = e.GetPosition(item).Y > item.ActualHeight / 2;
            var next = group.Children.SkipWhile(c => c.Id != b.Id).Skip(1).FirstOrDefault()?.Id;
            Drop(e, group, after ? next : b.Id);
        };
        if (!editable) return item;

        Point? start = null;
        item.PreviewMouseLeftButtonDown += (_, e) => start = e.GetPosition(item);
        item.MouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed || start is not { } s) return;
            var p = e.GetPosition(item);
            if (Math.Abs(p.X - s.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(p.Y - s.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            start = null;
            CommitPending();
            DragDrop.DoDragDrop(item, new DataObject(typeof(RibbonNode), b), DragDropEffects.Move);
        };
        return item;
    }

    private void Drop(DragEventArgs e, RibbonNode group, string? beforeId)
    {
        e.Handled = true;
        if (e.Data.GetData(typeof(RibbonNode)) is not RibbonNode b) return;
        var exact = true;
        _selectedId = b.Id;
        Apply(d => exact = d.Move(b.Id, Fresh(d, group), beforeId));
        if (!exact) _status.Text = "Os botões padrão ao redor têm sequências coladas: a posição ficou a mais próxima possível.";
    }

    // ── Barra como o usuário vê ───────────────────────────────────────────────

    private Border BarButton(RibbonNode b, Color color, bool selected, Verdict verdict = Verdict.Yes)
    {
        var label = Text(b.Label + (b.Children.Count > 0 ? "  ▾" : ""), 12.5, color);
        if (verdict == Verdict.No) label.TextDecorations = TextDecorations.Strikethrough;
        var content = Row(7, Icon(Glyph(b.Icon), 12.5, color), label);
        var button = Clickable(content, b.Label, false, () => Select(b.Id));
        button.Margin = new Thickness(0, 0, 4, 0);
        button.ToolTip = b.Id;
        if (selected) { button.BorderBrush = AppTheme.Brush(AppTheme.Accent); button.LostKeyboardFocus += (_, _) => button.BorderBrush = AppTheme.Brush(AppTheme.Accent); }
        return button;
    }

    /// <summary>Põe na barra o que cabe na largura; o resto vai para o menu "mais comandos", como no Dynamics.</summary>
    private void FillBar(Border bar, List<RibbonNode> buttons, Func<RibbonNode, FrameworkElement> make, Color? more = null)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        bar.Child = panel;
        bar.MinHeight = 40;
        void Fill()
        {
            panel.Children.Clear();
            var available = bar.ActualWidth - 70;
            var shown = 0;
            foreach (var b in buttons)
            {
                var item = make(b);
                item.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                if (shown > 0 && available < item.DesiredSize.Width) break;
                available -= item.DesiredSize.Width;
                panel.Children.Add(item);
                shown++;
            }
            if (buttons.Count == 0)
            {
                var none = Text("Nenhum botão aqui", 12.5, AppTheme.TextMuted);
                none.Margin = new Thickness(8, 0, 0, 0);
                panel.Children.Add(none);
            }
            if (shown == buttons.Count) return;
            var rest = buttons.Skip(shown).ToList();
            Border dots = null!;
            dots = Clickable(Text($"\u22EF  {rest.Count}", 12.5, more ?? AppTheme.TextSub), $"Mais {rest.Count} comandos", rest.Any(b => b.Id == _selectedId), () =>
            {
                var menu = new ContextMenu { PlacementTarget = dots, Placement = PlacementMode.Bottom };
                foreach (var b in rest)
                {
                    var item = new MenuItem { Header = b.Label.Replace("_", "__"), ToolTip = b.Id };
                    item.Click += (_, _) => Select(b.Id);
                    menu.Items.Add(item);
                }
                menu.IsOpen = true;
            });
            panel.Children.Add(dots);
        }
        bar.SizeChanged += (_, e) => { if (e.WidthChanged) Fill(); };
    }

    // ── Simular ───────────────────────────────────────────────────────────────

    // Cores do próprio Dynamics 365: a simulação imita a página do usuário.
    private const string DynamicsNavy = "#0B1F3F", DynamicsPage = "#F3F2F1", DynamicsText = "#242424", DynamicsSelected = "#EBF3FC", DynamicsLine = "#E5E5E5";

    private SimulationContext Context => new(_place, _selectedCount, _draft!.Table);

    private void RenderSimulation()
    {
        var results = BarButtons()
            .Select(b => (Button: b, RibbonSimulator.Evaluate(_draft!, b.Command, Context).Verdict)).ToList();
        int Count(Verdict v) => results.Count(r => r.Verdict == v);

        var options = new StackPanel { Orientation = Orientation.Horizontal };
        if (_place != RibbonPlace.Form)
        {
            var caption = Text("Selecionados", 12, AppTheme.TextSub);
            caption.Margin = new Thickness(0, 0, 10, 6);
            options.Children.Add(caption);
            options.Children.Add(ChipGroup(["0", "1", "2+"], _selectedCount, i => { _selectedCount = i; Render(); }));
        }
        var hiddenChip = Chip("Mostrar ocultos");
        hiddenChip.IsChecked = _showHidden;
        hiddenChip.Click += (_, _) => { _showHidden = hiddenChip.IsChecked == true; Render(); };
        options.Children.Add(hiddenChip);
        var counts = Row(0, Text($"{Count(Verdict.Yes)} visíveis", 12, AppTheme.Green), Text("  ·  ", 12, AppTheme.TextMuted),
            Text($"{Count(Verdict.Unknown)} incertos", 12, AppTheme.Yellow), Text($"  ·  {Count(Verdict.No)} ocultos", 12, AppTheme.TextSub));
        counts.Margin = new Thickness(0, 0, 0, 6);
        var line = new DockPanel();
        DockPanel.SetDock(counts, Dock.Right);
        line.Children.Add(counts);
        line.Children.Add(options);
        var top = Panel(line, 12);
        top.Padding = new Thickness(14, 10, 14, 4);
        top.Margin = new Thickness(0, 0, 0, 12);
        DockPanel.SetDock(top, Dock.Top);
        _center.Children.Add(top);

        var dark = AppTheme.Brush(DynamicsText).Color;
        var page = new DockPanel { Background = AppTheme.Brush(DynamicsPage) };
        var header = new DockPanel { Background = AppTheme.Brush(DynamicsNavy) };
        var note = Text("simulação, com registros fictícios", 11, Colors.LightGray);
        note.Margin = new Thickness(0, 0, 16, 0);
        DockPanel.SetDock(note, Dock.Right);
        header.Children.Add(note);
        var brand = Text("Dynamics 365", 13.5, Colors.White, bold: true);
        brand.Margin = new Thickness(16, 11, 0, 11);
        header.Children.Add(brand);
        DockPanel.SetDock(header, Dock.Top);
        page.Children.Add(header);

        Border White(UIElement? child, double bottom) => new()
        {
            Background = Brushes.White, CornerRadius = new CornerRadius(8), Margin = new Thickness(14, 12, 14, bottom), Padding = new Thickness(4), Child = child,
        };
        var bar = White(null, 0);
        var verdicts = results.ToDictionary(r => r.Button, r => r.Verdict);
        FillBar(bar, results.Where(r => _showHidden || r.Verdict != Verdict.No).Select(r => r.Button).ToList(), b =>
        {
            var button = BarButton(b, verdicts[b] == Verdict.No ? Colors.Gray : dark, b.Id == _selectedId, verdicts[b]);
            button.MouseEnter += (_, _) => button.Background = AppTheme.Brush(DynamicsSelected);
            if (verdicts[b] != Verdict.Unknown) return button;
            button.ToolTip = "Incerto: " + b.Id;
            return new Border { BorderThickness = new Thickness(0, 0, 0, 2), BorderBrush = AppTheme.Brush(AppTheme.Yellow), Child = button, Margin = new Thickness(0, 0, 4, 0) };
        }, dark);
        DockPanel.SetDock(bar, Dock.Top);
        page.Children.Add(bar);

        var legend = Text("Traço amarelo: depende de JavaScript, do registro ou do ambiente, e só a página real responde. Considera um administrador no navegador.", 11.5, Colors.DimGray);
        legend.TextWrapping = TextWrapping.Wrap;
        legend.Margin = new Thickness(16, 10, 16, 14);
        DockPanel.SetDock(legend, Dock.Bottom);
        page.Children.Add(legend);

        var name = _tabs.Find(t => t.Id == _tabId)?.Label ?? _draft!.Table;
        var content = new StackPanel();
        var heading = Text(name, 17, dark, bold: true);
        heading.Margin = new Thickness(12, 10, 0, 12);
        content.Children.Add(heading);
        if (_place != RibbonPlace.Form)
            for (var i = 1; i <= 4; i++)
            {
                var on = i <= _selectedCount;
                var cell = Row(12, new CheckBox { IsChecked = on, IsHitTestVisible = false, Focusable = false }, Text($"Registro {i}", 12.5, dark));
                content.Children.Add(new Border
                {
                    Child = cell, Padding = new Thickness(12, 9, 12, 9), Background = on ? AppTheme.Brush(DynamicsSelected) : Brushes.White,
                    BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = AppTheme.Brush(DynamicsLine),
                });
            }
        page.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = White(content, 0) });
        _center.Children.Add(new Border { CornerRadius = new CornerRadius(12), ClipToBounds = true, Child = page });
    }

    // ── Gaveta de listas ──────────────────────────────────────────────────────

    private void RenderDrawer(int changes)
    {
        _drawerChips.Children.Clear();
        string[] names = ["Comandos", "Regras de habilitação", "Regras de exibição", $"Alterações · {changes}"];
        for (var i = 0; i < names.Length; i++)
        {
            var index = i;
            var chip = Chip(names[i]);
            chip.IsChecked = _drawer == i;
            chip.IsEnabled = _draft is not null;
            chip.Click += (_, _) => { _drawer = _drawer == index ? -1 : index; RenderCanvas(); };
            _drawerChips.Children.Add(chip);
        }
        _drawerBody.Visibility = _drawer >= 0 && _draft is not null ? Visibility.Visible : Visibility.Collapsed;
        if (_drawer < 0 || _draft is null) return;
        _drawerRows = _drawer switch
        {
            0 => _draft.Commands().Select(c => new DrawerRow(c.Id, c.Custom ? "Seu" : "Padrão", c.Rules)).ToList(),
            1 => RuleRows(RuleKind.Enable),
            2 => RuleRows(RuleKind.Display),
            _ => _draft.Changes().Select(c => new DrawerRow(c.Id, c.Status, c.Type)).ToList(),
        };
        FilterDrawer();
    }

    private List<DrawerRow> RuleRows(RuleKind kind) =>
        _draft!.Rules(kind).Select(r => new DrawerRow(r.Id, r.Mine ? "Seu" : "Padrão", r.Steps)).ToList();

    private void FilterDrawer()
    {
        var f = _drawerFilter.Text.Trim();
        _drawerList.ItemsSource = _drawerRows.Where(r => r.Id.Contains(f, StringComparison.OrdinalIgnoreCase) || r.Detail.Contains(f, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    // ── Ícones ────────────────────────────────────────────────────────────────

    // ModernImage usa nomes próprios do Dynamics; estes são os equivalentes mais comuns na fonte do Windows.
    internal static readonly Dictionary<string, string> Glyphs = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Add"] = "\uE710", ["New"] = "\uE710", ["Edit"] = "\uE70F", ["Delete"] = "\uE74D", ["Remove"] = "\uE711", ["Cancel"] = "\uE711",
        ["Refresh"] = "\uE72C", ["Save"] = "\uE74E", ["SaveAndClose"] = "\uE78C", ["Download"] = "\uE896", ["Upload"] = "\uE898",
        ["ExportToExcel"] = "\uE9F9", ["Email"] = "\uE715", ["EmailLink"] = "\uE71B", ["Assign"] = "\uE8FA", ["Share"] = "\uE72D",
        ["Activate"] = "\uE73E", ["DeActivate"] = "\uE733", ["Run"] = "\uE768", ["Flows"] = "\uE945", ["Chart"] = "\uE9D2",
        ["Print"] = "\uE749", ["Search"] = "\uE721", ["Copy"] = "\uE8C8", ["Link"] = "\uE71B", ["Contact"] = "\uE77B",
        ["Calendar"] = "\uE787", ["Phone"] = "\uE717", ["Document"] = "\uE8A5", ["Lock"] = "\uE72E", ["Settings"] = "\uE713",
    };

    private static string Glyph(string icon) =>
        Glyphs.TryGetValue(icon, out var g) ? g : icon.StartsWith("$webresource:", StringComparison.OrdinalIgnoreCase) ? "\uE91B" : "\uE71D";
}
