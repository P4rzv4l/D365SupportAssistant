// =============================================================================
//  RibbonStudioPanel.cs — Tela "Ribbon Studio": edita os botões de uma tabela
//  num rascunho (RibbonDraft) e publica com backup e aviso de conflito.
//  Aqui ficam a barra do topo, carregar e publicar; a área central está em
//  .Canvas.cs e o painel da direita em .Properties.cs.
// =============================================================================

using D365Assistant.Core.Services;
using D365Assistant.Core.Services.Tools;
using D365Assistant.Core.Services.Tools.Ribbon;
using D365Assistant.Views.Theme;
using D365Assistant.Views.Tools.Sections.Viewer;
using Serilog;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Xml.Linq;
using static D365Assistant.Views.Tools.Components.ModernUi;

namespace D365Assistant.Views.Tools.Sections.Ribbon;

public sealed partial class RibbonStudioPanel
{
    private sealed record TableItem(RibbonTable Table)
    {
        public override string ToString() => $"{Table.DisplayName}  ·  {Table.LogicalName}";
    }

    private sealed record SolutionItem(RibbonSolution? Solution)
    {
        public override string ToString() => Solution?.Name ?? "Todas as tabelas";
    }

    private readonly CustomizationService _svc;
    private readonly AlmUi _alm;
    private readonly WebResourceViewerOverlay _viewer;

    // Estado: o que foi carregado e o que está na tela
    private string _url = "", _catalogUrl = "";
    private List<RibbonTable> _tables = [];
    private RibbonDocument? _doc;
    private RibbonDraft? _draft;
    private List<RibbonNode> _tabs = [];
    private RibbonPlace _place = RibbonPlace.Grid;
    private bool _simulating;
    private string? _selectedId, _tabId;

    // Campo em edição: grava ao sair dele ou antes de qualquer outra ação.
    private Action? _pendingCommit;
    // Campos (ou grupos de campos) com valor recusado: não estão no rascunho, então não dá para publicar.
    private readonly Dictionary<object, string> _fieldErrors = [];

    private readonly Grid _root = new();
    private readonly DockPanel _page;
    private readonly TextBlock _status = Status(text: "Informe o ambiente e carregue para escolher a tabela.");
    private readonly TextBox _envBox;
    private readonly ComboBox _solutionBox = new() { ToolTip = "Solução: filtra as tabelas e define o prefixo do que for criado" };
    private readonly ComboBox _tableBox = new() { IsEditable = true, ToolTip = "Tabela: escolha na lista ou digite o nome lógico, ex.: account" };
    private readonly Button _undo, _redo, _backups, _xml, _publish;

    public RibbonStudioPanel(CustomizationService svc, AlmUi alm, HttpClient http, IExternalAuthService auth)
    {
        (_svc, _alm) = (svc, alm);
        _viewer = new WebResourceViewerOverlay(http, auth);

        var env = alm.EnvField("Ambiente, ex.: https://org.crm2.dynamics.com", out _envBox, 13.5, onEnter: () => _ = LoadAsync());
        _solutionBox.SelectionChanged += async (_, _) => await FilterTablesAsync();
        _tableBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) _ = LoadAsync(); };
        var go = RoundButton("\uE72C", "Carregar (Enter)");
        go.Click += async (_, _) => await LoadAsync();

        var fields = new Grid();
        foreach (var w in new[] { 1.3, 1.0, 1.0 }) fields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w, GridUnitType.Star) });
        _solutionBox.Margin = _tableBox.Margin = new Thickness(12, 0, 0, 0);
        Grid.SetColumn(_solutionBox, 1);
        Grid.SetColumn(_tableBox, 2);
        fields.Children.Add(env);
        fields.Children.Add(_solutionBox);
        fields.Children.Add(_tableBox);

        _undo = IconButton("\uE7A7", "Desfazer (Ctrl+Z)", () => Step(d => d.Undo()));
        _redo = IconButton("\uE7A6", "Refazer (Ctrl+Y)", () => Step(d => d.Redo()));
        _backups = Secondary("Backups", "\uE81C");
        _backups.ToolTip = "Versões guardadas neste computador antes de cada publicação";
        _backups.Click += (_, _) => ShowBackups();
        _xml = Secondary("XML", "\uE943");
        _xml.ToolTip = "Editar o RibbonDiffXml do rascunho";
        _xml.Click += (_, _) => EditXml();
        _publish = Primary("Revisar e publicar");
        _publish.Click += async (_, _) => await PublishAsync();

        var modes = ChipGroup(["Editar", "Simular"], 0, i => { CommitPending(); _simulating = i == 1; Render(); });
        var places = ChipGroup(["Grid principal", "Formulário", "Subgrid"], 0, i =>
        {
            CommitPending();
            (_place, _selectedId, _tabId) = ((RibbonPlace)i, null, null);
            Reload();
        });
        modes.Margin = new Thickness(0, 0, 18, 0);
        var chips = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { modes, places } };
        var actions = Row(8, _undo, _redo, _backups, _xml, _publish);
        var bar = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(actions, Dock.Right);
        bar.Children.Add(actions);
        bar.Children.Add(chips);
        _status.Margin = new Thickness(2, 8, 0, 0);
        // A linha de status corta textos longos: o completo fica na dica.
        _status.SetBinding(FrameworkElement.ToolTipProperty, new System.Windows.Data.Binding(nameof(TextBlock.Text)) { Source = _status });

        _page = Page(null, BuildCanvas(), CommandBar("\uE774", fields, go), bar, _status);
        ((FrameworkElement)_page.Children[0]).Margin = new Thickness(0, 0, 0, 12);
        _page.PreviewKeyDown += OnShortcut;
        _root.Children.Add(_page);
        _root.Children.Add(_viewer.Root);
        Render();
    }

    public UIElement Root => _root;

    private static Button IconButton(string glyph, string tip, Action click)
    {
        var b = AppTheme.Button(Icon(glyph, 13, AppTheme.Text), AppTheme.Btn.Ghost);
        b.ToolTip = tip;
        b.Padding = new Thickness(9, 7, 9, 7);
        System.Windows.Automation.AutomationProperties.SetName(b, tip);
        b.Click += (_, _) => click();
        return b;
    }

    private void OnShortcut(object sender, KeyEventArgs e)
    {
        // Dentro de um campo, Ctrl+Z desfaz a digitação, como em qualquer caixa de texto.
        if (Keyboard.Modifiers != ModifierKeys.Control || e.OriginalSource is TextBoxBase) return;
        if (e.Key == Key.Z) { Step(d => d.Undo()); e.Handled = true; }
        if (e.Key == Key.Y) { Step(d => d.Redo()); e.Handled = true; }
    }

    // ── Carregar ──────────────────────────────────────────────────────────────

    /// <summary>Prefixo do que for criado: o da solução escolhida ou o da própria tabela.</summary>
    private string Prefix =>
        (_solutionBox.SelectedItem as SolutionItem)?.Solution?.Prefix is { Length: > 0 } p ? p
        : _draft?.Table.Split('_') is { Length: > 1 } parts ? parts[0] : "new";

    private string TypedTable => _tableBox.SelectedItem is TableItem t && t.ToString() == _tableBox.Text ? t.Table.LogicalName : _tableBox.Text.Trim();

    private bool ConfirmDiscard() =>
        _draft is null || _draft.Changes().Count == 0 ||
        MessageBox.Show($"O rascunho de {_draft.Table} tem mudanças que não foram publicadas. Descartar?",
            "Descartar rascunho", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;

    private async Task LoadAsync()
    {
        CommitPending();
        if (!ConfirmDiscard()) return;
        var (url, table) = (_envBox.Text.Trim(), TypedTable);
        await AlmUi.RunAsync(_page, _status, "Conectando...", async p =>
        {
            if (url != _catalogUrl)
            {
                _status.Text = "Lendo soluções e tabelas...";
                var catalog = await Task.Run(() => _svc.LoadRibbonCatalogAsync(url));
                (_catalogUrl, _tables) = (url, catalog.Tables);
                _solutionBox.ItemsSource = catalog.Solutions.Select(s => new SolutionItem(s)).Prepend(new SolutionItem(null)).ToList();
                _solutionBox.SelectedIndex = 0;
                _tableBox.Text = table;
            }
            if (table.Length == 0) return $"{_tables.Count} tabelas em {_alm.Label(url)}. Escolha uma e carregue.";
            var doc = await Task.Run(() => _svc.LoadRibbonAsync(url, table, p));
            _url = url;
            SetDocument(doc);
            return Summary();
        });
    }

    private void SetDocument(RibbonDocument doc)
    {
        _doc = doc;
        _draft = new RibbonDraft(doc.Table, doc.FullXml, doc.DiffXml, doc.BaseLanguage);
        (_selectedId, _tabId) = (null, null);
        _language = doc.BaseLanguage;
        Reload();
    }

    private string Summary()
    {
        var mine = _draft!.Diff.Elements("CustomActions").Elements("CustomAction").Count();
        var lost = _draft.UnplacedCount();
        return $"{_draft.Table} em {_alm.Label(_url)}: {mine} botão(ões) ou grupo(s) da sua equipe." +
               (lost > 0 ? $" {lost} não aparece(m) nestes três locais; veja no XML." : "");
    }

    private async Task FilterTablesAsync()
    {
        if (_solutionBox.SelectedItem is not SolutionItem item) return;
        var tables = _tables;
        if (item.Solution is { } solution)
            try
            {
                var ids = await Task.Run(() => _svc.GetSolutionTablesAsync(_catalogUrl, solution.Id));
                if (!ReferenceEquals(_solutionBox.SelectedItem, item)) return; // já escolheu outra
                tables = _tables.Where(t => ids.Contains(t.MetadataId)).ToList();
                _status.Text = $"{tables.Count} tabela(s) em {solution.Name}.";
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[Ribbon] Tabelas da solução");
                _status.Text = $"✗ {ex.Message}";
            }
        var text = _tableBox.Text; // depois da consulta: pode ter sido digitado enquanto isso
        _tableBox.ItemsSource = tables.Select(t => new TableItem(t)).ToList();
        _tableBox.Text = text;
    }

    // ── Editar ────────────────────────────────────────────────────────────────

    /// <summary>Grava o que está sendo digitado num campo do painel.</summary>
    private void CommitPending()
    {
        var commit = _pendingCommit;
        _pendingCommit = null;
        commit?.Invoke();
    }

    /// <summary>Aplica uma edição e redesenha tudo. Regras quebradas viram aviso no status.</summary>
    private void Apply(Action<RibbonDraft> edit, string? done = null)
    {
        CommitPending();
        var refused = _fieldErrors.Values.FirstOrDefault();
        if (TryEdit(edit)) _status.Text = refused is null ? done ?? "" : $"✗ {refused} O campo voltou ao valor anterior.";
        Reload();
    }

    /// <summary>O nó como está agora: o que a tela guardou pode ser de antes da última edição.</summary>
    private RibbonNode Fresh(RibbonDraft draft, RibbonNode node) =>
        RibbonDraft.Flatten(draft.Tree(_place)).FirstOrDefault(n => n.Id == node.Id) ?? node;

    private bool TryEdit(Action<RibbonDraft> edit)
    {
        if (_draft is null) return false;
        try { edit(_draft); return true; }
        // ArgumentException: caractere que não cabe em XML. As outras: backup ilegível.
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or System.Xml.XmlException or IOException or UnauthorizedAccessException)
        {
            _status.Text = $"✗ {ex.Message}";
            return false;
        }
    }

    private void Step(Action<RibbonDraft> step) => Apply(step);

    private void EditXml()
    {
        CommitPending();
        if (_draft is null || RibbonDialogs.EditXml(_draft.DiffXml) is not { } xml) return;
        Apply(d => d.ReplaceXml(xml), "XML aplicado ao rascunho.");
    }

    private void ShowBackups()
    {
        if (_draft is null) return;
        var menu = new ContextMenu { PlacementTarget = _backups, Placement = PlacementMode.Bottom };
        foreach (var v in CustomizationService.ListVersions(_url, _draft.Table, CustomizationService.RibbonArea))
        {
            var item = new MenuItem { Header = $"Ribbon de {v.Label}", ToolTip = v.File };
            item.Click += (_, _) => Apply(d => d.ReplaceXml(File.ReadAllText(v.File)), $"Backup de {v.Label} carregado como rascunho. Revise e publique para voltar a ele.");
            menu.Items.Add(item);
        }
        if (menu.Items.Count == 0)
            menu.Items.Add(new MenuItem { Header = "Nenhum backup ainda (cada publicação guarda o ribbon anterior)", IsEnabled = false });
        menu.IsOpen = true;
    }

    // ── Publicar ──────────────────────────────────────────────────────────────

    private async Task PublishAsync()
    {
        CommitPending();
        if (_draft is not { } draft || _doc is not { } doc) return;
        if (_fieldErrors.Values.FirstOrDefault() is { } refused) { _status.Text = $"✗ {refused} Corrija antes de publicar."; return; }
        var changes = draft.Changes();
        if (changes.Count == 0) { _status.Text = "Nada para publicar: o rascunho está igual ao ambiente."; return; }
        if (!RibbonDialogs.Review(changes, draft.Table, _alm.Label(_url), _url)) return;

        var xml = draft.DiffXml;
        await AlmUi.RunAsync(_page, _status, "Publicando o ribbon...", async p =>
        {
            RibbonSaveResult result;
            try
            {
                try { result = await Task.Run(() => _svc.SaveRibbonAsync(_url, doc, xml, overwrite: false, p)); }
                catch (RibbonConflictException)
                {
                    if (MessageBox.Show($"Alguém mudou o ribbon de {doc.Table} em {_alm.Label(_url)} depois que você o carregou.\n\n" +
                                        "Publicar mesmo assim apaga o que a outra pessoa fez (uma cópia fica em Backups).\n\n" +
                                        "Para juntar as duas versões, escolha Não, copie seu XML e recarregue a tabela.\n\nPublicar mesmo assim?",
                            "O ribbon mudou", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                        return "Publicação cancelada. Seu rascunho continua aqui.";
                    result = await Task.Run(() => _svc.SaveRibbonAsync(_url, doc, xml, overwrite: true, p));
                }
            }
            catch (Exception ex)
            {
                // Erros de importação são longos e não cabem na linha de status.
                Log.Warning(ex, "[Ribbon] Publicação");
                MessageBox.Show($"{ex.Message}\n\nSeu rascunho continua aqui.", "Não foi possível publicar", MessageBoxButton.OK, MessageBoxImage.Error);
                return "✗ A publicação falhou. Seu rascunho continua aqui.";
            }

            if (result.Document is not { } published)
                return "Publicado, mas não consegui reler o ambiente para conferir. Recarregue a tabela.";
            SetDocument(published);
            if (result.Verified) return $"✓ Ribbon de {doc.Table} publicado em {_alm.Label(_url)} e conferido. O anterior está em Backups.";
            // O rascunho volta por cima do que ficou lá: o que sobrar em Alterações é a diferença.
            TryEdit(d => d.ReplaceXml(xml));
            Reload();
            return "Publicado, mas o ambiente não ficou igual ao rascunho. A diferença está em Alterações.";
        });
    }

    // ── Abrir no navegador e scripts ──────────────────────────────────────────

    private void OpenCommandChecker()
    {
        var page = _place == RibbonPlace.Form ? "entityrecord" : "entitylist";
        var origin = new Uri(_url).GetLeftPart(UriPartial.Authority);
        Process.Start(new ProcessStartInfo($"{origin}/main.aspx?pagetype={page}&etn={Uri.EscapeDataString(_draft!.Table)}&ribbondebug=true") { UseShellExecute = true });
    }

    private async void OpenScript(string name)
    {
        try
        {
            _status.Text = $"Abrindo {name}...";
            var resource = await Task.Run(() => _svc.FindWebResourceAsync(_url, name));
            if (resource is null) { _status.Text = $"✗ O web resource {name} não existe neste ambiente."; return; }
            _status.Text = "";
            await _viewer.ShowAsync(resource, _url);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[Ribbon] Abrir script");
            _status.Text = $"✗ {ex.Message}";
        }
    }
}
