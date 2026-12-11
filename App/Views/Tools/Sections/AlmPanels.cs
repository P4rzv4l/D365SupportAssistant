// =============================================================================
//  AlmPanels.cs — Telas do grupo "Soluções e ALM": Comparar soluções,
//  Exportar / importar, Dependências e Variáveis e conexões.
//  O ambiente é digitado ou escolhido nas conexões salvas no Cofre (aba
//  Conexões); o login usa a conexão salva para a URL, como nas outras telas.
// =============================================================================

using D365Assistant.Core.Services;
using D365Assistant.Core.Services.Tools;
using D365Assistant.ViewModels;
using D365Assistant.Views.Theme;
using D365Assistant.Views.Tools.Components;
using D365Assistant.Views.Tools.Sections.Comparator;
using Serilog;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using static D365Assistant.Views.Tools.Components.ModernUi;

namespace D365Assistant.Views.Tools.Sections;

/// <summary>Peças comuns das telas de ALM: campo de ambiente com o Cofre e execução com status.</summary>
public sealed class AlmUi(SolutionAlmService svc, VaultViewModel vault, VaultService vaultService)
{
    public SolutionAlmService Svc => svc;

    /// <summary>Campo de URL com botão "Cofre" que lista as conexões salvas.</summary>
    public DockPanel EnvField(string placeholder, out TextBox box, double size = 16, Action? onEnter = null)
    {
        var tb = Borderless(null, placeholder, size, onEnter);
        box = tb;
        var pick = AppTheme.Button("Cofre", AppTheme.Btn.Ghost, small: true);
        pick.ToolTip = "Escolher uma conexão salva no Cofre";
        pick.Click += (_, _) =>
        {
            var menu = new ContextMenu { PlacementTarget = pick, Placement = PlacementMode.Bottom };
            if (!vaultService.IsUnlocked)
            {
                var unlock = new MenuItem { Header = "Desbloquear o Cofre..." };
                unlock.Click += (_, _) => vault.ToggleLockCommand.Execute(null);
                menu.Items.Add(unlock);
            }
            else
            {
                foreach (var client in vaultService.ListClients())
                    foreach (var c in vaultService.GetConnections(client.Id))
                    {
                        var item = new MenuItem { Header = $"{client.Name}  ·  {c.EnvName}  ·  {c.Name}", ToolTip = c.Url };
                        item.Click += (_, _) => tb.Text = c.Url;
                        menu.Items.Add(item);
                    }
                if (menu.Items.Count == 0)
                    menu.Items.Add(new MenuItem { Header = "Nenhuma conexão salva (Cofre > cliente > Conexões)", IsEnabled = false });
            }
            menu.IsOpen = true;
        };
        var row = new DockPanel();
        DockPanel.SetDock(pick, Dock.Right);
        row.Children.Add(pick);
        row.Children.Add(tb);
        return row;
    }

    /// <summary>Nome curto do ambiente: o EnvName da conexão do Cofre (DEV, PRD...) ou o início do host.</summary>
    public string Label(string url)
    {
        try { if (vaultService.FindConnectionByUrl(url) is { EnvName.Length: > 0 } c) return c.EnvName; }
        catch (Exception ex) { Log.Debug(ex, "[ALM] Cofre"); }
        return Uri.TryCreate(url.Trim(), UriKind.Absolute, out var u) ? u.Host.Split('.')[0] : url;
    }

    /// <summary>Roda o trabalho com a tela travada; o progresso e os erros vão para o status.</summary>
    public static async Task RunAsync(FrameworkElement root, TextBlock status, string busy, Func<IProgress<string>, Task<string>> work)
    {
        if (!root.IsEnabled) return;
        root.IsEnabled = false;
        status.Text = busy;
        try { status.Text = await work(new Progress<string>(s => status.Text = s)); }
        catch (Exception ex)
        {
            Log.Warning(ex, "[ALM] Falha");
            status.Text = $"✗ {ex.Message}";
        }
        finally { root.IsEnabled = true; }
    }

    public static (string, Color)[] StatusColors(params string[] extraRed) =>
    [
        ("Igual", AppTheme.Gray), ("Versão diferente", AppTheme.Yellow), ("Conteúdo diferente", AppTheme.Yellow),
        ("Sem valor", AppTheme.Red), ("Sem conexão", AppTheme.Red), ("Padrão", AppTheme.Gray),
        ("Definido", AppTheme.Green), ("Ok", AppTheme.Green), ("Exportar", AppTheme.Blue), ("Importar", AppTheme.Purple),
        .. extraRed.Select(s => (s, AppTheme.Orange)),
    ];

    public static DockPanel Titled(UIElement title, UIElement body, params UIElement[] top)
    {
        var d = new DockPanel();
        DockPanel.SetDock(title, Dock.Top); d.Children.Add(title);
        foreach (var t in top) { DockPanel.SetDock(t, Dock.Top); d.Children.Add(t); }
        d.Children.Add(body);
        return d;
    }

    // ══════════════════════════════════════════════════════════════════════════
    //  Comparar soluções
    // ══════════════════════════════════════════════════════════════════════════

    public UIElement ComparePanel()
    {
        var solutions = new ObservableCollection<CompareRow>();
        var components = new ObservableCollection<CompareRow>();
        var status = Status(text: "Informe os dois ambientes (ex.: DEV e PRD) e clique em comparar.");
        var compStatus = Status(text: "Escolha uma solução para comparar os componentes.");
        string urlA = "", urlB = "", labelA = "A", labelB = "B";
        DockPanel root = null!;

        TextBox boxA = null!, boxB = null!;
        ListBox solList = null!, compList = null!;
        var go = RoundButton("", "Comparar (Enter)");
        async Task Compare() => await RunAsync(root, status, "Lendo as soluções dos dois ambientes...", async _ =>
        {
            (urlA, urlB) = (boxA.Text, boxB.Text);
            (labelA, labelB) = (Label(urlA), Label(urlB));
            if (labelA == labelB) (labelA, labelB) = (labelA + " (A)", labelB + " (B)");
            SetTemplates();
            var rows = await Task.Run(() => svc.CompareSolutionListsAsync(urlA, urlB, labelA, labelB));
            solutions.Clear(); components.Clear();
            foreach (var r in rows) solutions.Add(r);
            return $"{rows.Count(r => r.Status != "Igual")} diferença(s) em {rows.Count} solução(ões).";
        });
        var fieldA = EnvField("Ambiente A, ex.: DEV", out boxA, onEnter: () => _ = Compare());
        var fieldB = EnvField("Ambiente B, ex.: PRD", out boxB, 12.5, () => _ = Compare());
        fieldB.Margin = new Thickness(0, 8, 0, 0);
        go.Click += async (_, _) => await Compare();

        solList = CardList(CardTemplate(nameof(CompareRow.Name), nameof(CompareRow.Status), sub: nameof(CompareRow.Detail),
            badgeColors: StatusColors(), badgeWidth: 110), solutions);
        var compView = CollectionViewSource.GetDefaultView(components);
        var onlyDiff = true;
        compView.Filter = o => !onlyDiff || ((CompareRow)o).Status != "Igual";
        compList = CardList(CardTemplate(nameof(CompareRow.Name), nameof(CompareRow.Status), nameof(CompareRow.Type), nameof(CompareRow.Detail),
            badgeColors: StatusColors(), badgeWidth: 110), compView);

        // As cores dos selos "Só em DEV/PRD" dependem dos rótulos, então o modelo é refeito a cada comparação.
        void SetTemplates()
        {
            var colors = StatusColors($"Só em {labelA}", $"Só em {labelB}");
            solList.ItemTemplate = CardTemplate(nameof(CompareRow.Name), nameof(CompareRow.Status), sub: nameof(CompareRow.Detail), badgeColors: colors, badgeWidth: 110);
            compList.ItemTemplate = CardTemplate(nameof(CompareRow.Name), nameof(CompareRow.Status), nameof(CompareRow.Type), nameof(CompareRow.Detail), badgeColors: colors, badgeWidth: 110);
        }

        solList.SelectionChanged += async (_, _) =>
        {
            if (solList.SelectedItem is not CompareRow { Tag: ValueTuple<AlmSolution?, AlmSolution?> t } row) return;
            await RunAsync(root, compStatus, $"Comparando {row.Name}...", async p =>
            {
                List<CompareRow> rows;
                if (t.Item1 is { } a && t.Item2 is { } b)
                    rows = await Task.Run(() => svc.CompareComponentsAsync(urlA, a, urlB, b, labelA, labelB, p));
                else if (t.Item1 is { } onlyA)
                    rows = SolutionAlmService.CompareComponents(await Task.Run(() => svc.GetComponentsAsync(urlA, onlyA.Id)), [], labelA, labelB);
                else
                    rows = SolutionAlmService.CompareComponents([], await Task.Run(() => svc.GetComponentsAsync(urlB, t.Item2!.Id)), labelA, labelB);
                components.Clear();
                foreach (var r in rows) components.Add(r);
                var diffs = rows.Count(r => r.Status != "Igual");
                return $"{row.Name}: {diffs} diferença(s) em {rows.Count} componente(s).";
            });
        };
        compList.MouseDoubleClick += (_, _) =>
        {
            if (compList.SelectedItem is CompareRow { Tag: ValueTuple<string, string> c } r)
                DiffWindow.Show(r.Name, labelA, labelB, c.Item1, c.Item2);
        };

        var filter = ChipGroup(["Só diferenças", "Todos"], 0, i => { onlyDiff = i == 0; compView.Refresh(); });
        var right = Titled(Header(compStatus), WithEmpty(compList, EmptyState("", "Os componentes da solução aparecem aqui. Web resources com conteúdo diferente abrem o diff com dois cliques."), () => components.Count == 0, components), filter);
        var left = Titled(Header(status), WithEmpty(solList, EmptyState("", "As soluções dos dois ambientes aparecem aqui, com as versões."), () => solutions.Count == 0, solutions));

        root = Page(null, Split(left, right, 320, 0.42), CommandBar("", new StackPanel { Children = { fieldA, fieldB } }, go));
        return root;
    }

    // ══════════════════════════════════════════════════════════════════════════
    //  Exportar / importar
    // ══════════════════════════════════════════════════════════════════════════

    public UIElement TransferPanel()
    {
        var solutions = new ObservableCollection<AlmSolution>();
        var history = new ObservableCollection<AlmHistoryEntry>(SolutionAlmService.ReadHistory());
        var status = Status(text: "Liste as soluções não gerenciadas do ambiente de origem.");
        string source = "";
        DockPanel root = null!;

        TextBox srcBox = null!;
        var go = RoundButton("", "Listar soluções (Enter)");
        async Task List() => await RunAsync(root, status, "Listando soluções...", async _ =>
        {
            source = srcBox.Text;
            var list = await Task.Run(() => svc.ListSolutionsAsync(source));
            solutions.Clear();
            foreach (var s in list.Where(s => !s.IsManaged)) solutions.Add(s); // gerenciada não se exporta
            return $"{solutions.Count} solução(ões) não gerenciada(s) em {Label(source)}.";
        });
        var srcField = EnvField("Ambiente de origem, ex.: DEV", out srcBox, onEnter: () => _ = List());
        go.Click += async (_, _) => await List();

        var managed = false;
        var bump = Chip("Incrementar versão antes"); bump.IsChecked = true;
        var kind = ChipGroup(["Não gerenciada", "Gerenciada"], 0, i => managed = i == 1);
        kind.Children.Add(bump);

        var solList = CardList(CardTemplate(nameof(AlmSolution.FriendlyName), right: nameof(AlmSolution.Version), sub: nameof(AlmSolution.UniqueName)), solutions);
        var export = Primary("Exportar");
        export.Click += async (_, _) =>
        {
            if (solList.SelectedItem is not AlmSolution s) { status.Text = "Escolha uma solução na lista."; return; }
            await RunAsync(root, status, $"Exportando {s.UniqueName}...", async p =>
            {
                var version = s.Version;
                if (bump.IsChecked == true)
                {
                    version = SolutionAlmService.IncrementVersion(s.Version);
                    await Task.Run(() => svc.SetVersionAsync(source, s.Id, version));
                    solutions[solutions.IndexOf(s)] = s with { Version = version };
                }
                var zip = await Task.Run(() => svc.ExportAsync(source, s.UniqueName, managed, p));
                var dir = Path.Combine(SolutionAlmService.HistoryDir, Label(source));
                Directory.CreateDirectory(dir);
                var file = Path.Combine(dir, $"{s.UniqueName}_{version.Replace('.', '_')}{(managed ? "_managed" : "")}.zip");
                await File.WriteAllBytesAsync(file, zip);
                var e = new AlmHistoryEntry(DateTime.Now, "Exportar", Label(source), s.UniqueName, version, managed, file, "Ok");
                SolutionAlmService.AppendHistory(e);
                history.Insert(0, e);
                return $"✓ {s.UniqueName} {version} exportada: {file}";
            });
        };
        var folder = Secondary("Abrir pasta", "");
        folder.Click += (_, _) =>
        {
            Directory.CreateDirectory(SolutionAlmService.HistoryDir);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(SolutionAlmService.HistoryDir) { UseShellExecute = true });
        };

        var left = Titled(Header(status, folder, export),
            WithEmpty(solList, EmptyState("", "As soluções não gerenciadas aparecem aqui. A versão é incrementada no ambiente antes de exportar."), () => solutions.Count == 0, solutions),
            kind);

        // ── Importar ──
        var impStatus = Hint("Escolha um .zip do histórico (exportações) ou de um arquivo.", 12);
        impStatus.Margin = new Thickness(0, 8, 0, 0);
        var target = EnvField("Ambiente de destino, ex.: PRD", out var targetBox, 13);
        var targetBar = Panel(target, 10);
        targetBar.Margin = new Thickness(0, 0, 0, 8);
        string? zipPath = null;
        var overwrite = Chip("Sobrescrever personalizações não gerenciadas");
        var publish = Chip("Ativar processos e fluxos"); publish.IsChecked = true;
        var pickZip = Secondary("Escolher .zip", "");
        pickZip.Click += (_, _) =>
        {
            if (ToolsUiFactory.PickOpenFile("Solução (*.zip)|*.zip") is { } f) { zipPath = f; impStatus.Text = Path.GetFileName(f); }
        };
        var histList = CardList(CardTemplate(nameof(AlmHistoryEntry.Solution), nameof(AlmHistoryEntry.Action), nameof(AlmHistoryEntry.When),
            nameof(AlmHistoryEntry.Version), badgeColors: StatusColors(), badgeWidth: 70), history);
        histList.SelectionChanged += (_, _) =>
        {
            if (histList.SelectedItem is AlmHistoryEntry { Action: "Exportar" } h && File.Exists(h.File))
            { zipPath = h.File; impStatus.Text = $"{Path.GetFileName(h.File)}  ({h.Environment}, {h.When:dd/MM HH:mm})"; }
        };
        var import = Primary("Importar");
        import.Click += async (_, _) =>
        {
            if (zipPath is null || !File.Exists(zipPath)) { impStatus.Text = "Escolha o .zip primeiro."; return; }
            var url = targetBox.Text;
            if (string.IsNullOrWhiteSpace(url)) { impStatus.Text = "Informe o ambiente de destino."; return; }
            if (MessageBox.Show($"Importar {Path.GetFileName(zipPath)} em {Label(url)}?\n\n{url}\n\nA importação altera o ambiente e não dá para desfazer por aqui.",
                    "Importar solução", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            var file = zipPath;
            var (ow, pub) = (overwrite.IsChecked == true, publish.IsChecked == true);
            await RunAsync(root, impStatus, "Enviando a solução...", async p =>
            {
                var result = "Ok";
                try { await Task.Run(async () => await svc.ImportAsync(url, await File.ReadAllBytesAsync(file), ow, pub, p)); }
                catch (Exception ex) { result = ex.Message; throw; }
                finally
                {
                    var e = new AlmHistoryEntry(DateTime.Now, "Importar", Label(url), Path.GetFileNameWithoutExtension(file), "", false, file, result);
                    SolutionAlmService.AppendHistory(e);
                    history.Insert(0, e);
                }
                return $"✓ Importada em {Label(url)}.";
            });
        };

        var histTitle = Hint("Histórico", 11.5);
        histTitle.Margin = new Thickness(2, 16, 0, 6);
        var impTop = new StackPanel
        {
            Children =
            {
                Title("Importar"),
                targetBar,
                new WrapPanel { Children = { overwrite, publish } },
                Row(8, pickZip, import),
                impStatus,
                histTitle,
            },
        };
        var right = Titled(impTop, WithEmpty(histList, EmptyState("", "Exportações e importações feitas por aqui."), () => history.Count == 0, history));

        root = Page(null, Split(left, right, 320, 0.55), CommandBar("", srcField, go));
        return root;
    }

    // ══════════════════════════════════════════════════════════════════════════
    //  Dependências
    // ══════════════════════════════════════════════════════════════════════════

    public UIElement DependenciesPanel()
    {
        var solutions = new List<AlmSolution>();
        var components = new ObservableCollection<SolutionComponent>();
        var deps = new ObservableCollection<DependencyRow>();
        var status = Status(text: "Liste as soluções e escolha uma para ver os componentes.");
        var depStatus = Hint("Escolha um componente para ver o que depende dele.", 12);
        string url = "";
        DockPanel root = null!;

        var combo = DH.Combo([]);
        combo.IsEditable = false;
        combo.Margin = new Thickness(0, 8, 0, 0);
        TextBox envBox = null!;
        var go = RoundButton("", "Listar soluções (Enter)");
        async Task List() => await RunAsync(root, status, "Listando soluções...", async _ =>
        {
            url = envBox.Text;
            var list = await Task.Run(() => svc.ListSolutionsAsync(url));
            solutions.Clear(); solutions.AddRange(list);
            combo.ItemsSource = list.Select(s => $"{s.FriendlyName}  ({s.Version})").ToList();
            components.Clear(); deps.Clear();
            return $"{list.Count} solução(ões). Escolha uma acima.";
        });
        var envField = EnvField("URL do ambiente, ex.: DEV", out envBox, onEnter: () => _ = List());
        go.Click += async (_, _) => await List();

        var search = Borderless(null, "Filtrar componentes", 13);
        var view = CollectionViewSource.GetDefaultView(components);
        view.Filter = o => search.Text.Length == 0 || ((SolutionComponent)o).Title.Contains(search.Text, StringComparison.OrdinalIgnoreCase)
                                                   || ((SolutionComponent)o).Type.Contains(search.Text, StringComparison.OrdinalIgnoreCase);
        search.TextChanged += (_, _) => view.Refresh();
        var searchBar = Panel(search, 10);
        searchBar.Margin = new Thickness(0, 0, 0, 10);

        combo.SelectionChanged += async (_, _) =>
        {
            if (combo.SelectedIndex < 0 || combo.SelectedIndex >= solutions.Count) return;
            var s = solutions[combo.SelectedIndex];
            await RunAsync(root, status, $"Lendo componentes de {s.FriendlyName}...", async _ =>
            {
                var list = await Task.Run(() => svc.GetComponentsAsync(url, s.Id));
                components.Clear(); deps.Clear();
                foreach (var c in list) components.Add(c);
                return $"{s.FriendlyName}: {list.Count} componente(s).";
            });
        };

        var compList = CardList(CardTemplate(nameof(SolutionComponent.Title), right: nameof(SolutionComponent.Type)), view);
        compList.SelectionChanged += async (_, _) =>
        {
            if (compList.SelectedItem is not SolutionComponent c) return;
            await RunAsync(root, depStatus, $"Procurando o que depende de {c.Name}...", async _ =>
            {
                var list = await Task.Run(() => svc.DependentsAsync(url, c));
                deps.Clear();
                foreach (var d in list) deps.Add(d);
                return list.Count == 0 ? $"Nada depende de {c.Name}: dá para remover." : $"{list.Count} componente(s) dependem de {c.Name}.";
            });
        };

        var missing = Secondary("Faltando na solução", "");
        missing.ToolTip = "Componentes de que a solução precisa e que não estão nela (o import em outro ambiente pode falhar)";
        missing.Click += async (_, _) =>
        {
            if (combo.SelectedIndex < 0 || combo.SelectedIndex >= solutions.Count) { depStatus.Text = "Escolha uma solução primeiro."; return; }
            var s = solutions[combo.SelectedIndex];
            await RunAsync(root, depStatus, $"Checando dependências de {s.UniqueName}...", async _ =>
            {
                var list = await Task.Run(() => svc.MissingDependenciesAsync(url, s.UniqueName));
                deps.Clear();
                foreach (var d in list) deps.Add(d);
                return list.Count == 0 ? $"✓ {s.FriendlyName} não depende de nada fora dela." : $"{list.Count} componente(s) exigidos e fora de {s.FriendlyName}.";
            });
        };

        var depList = CardList(CardTemplate(nameof(DependencyRow.Name), right: nameof(DependencyRow.Type), sub: nameof(DependencyRow.Solution)), deps);
        var actions = Row(0, missing);
        actions.Margin = new Thickness(0, 10, 0, 10);
        var side = Panel(Titled(new StackPanel { Children = { Title("Dependências"), depStatus, actions } },
            WithEmpty(depList, EmptyState("", "Nada para mostrar."), () => deps.Count == 0, deps)), 16);

        var main = Titled(Header(status), WithEmpty(compList, EmptyState("", "Os componentes da solução aparecem aqui."), () => components.Count == 0, components), searchBar);
        root = Page(null, Split(main, side, 320, 0.58), CommandBar("", new StackPanel { Children = { envField, combo } }, go));
        return root;
    }

    // ══════════════════════════════════════════════════════════════════════════
    //  Variáveis de ambiente e connection references
    // ══════════════════════════════════════════════════════════════════════════

    public UIElement EnvVarsPanel()
    {
        var vars = new ObservableCollection<EnvVarRow>();
        var refs = new ObservableCollection<ConnRefRow>();
        var status = Status(text: "Carregue o ambiente para ver as variáveis e as connection references.");
        string url = "";
        var onlyMissing = false;
        DockPanel root = null!;

        var varView = CollectionViewSource.GetDefaultView(vars);
        varView.Filter = o => !onlyMissing || ((EnvVarRow)o).Missing;
        var refView = CollectionViewSource.GetDefaultView(refs);
        refView.Filter = o => !onlyMissing || ((ConnRefRow)o).Missing;

        var varList = CardList(CardTemplate(nameof(EnvVarRow.DisplayName), nameof(EnvVarRow.Status), nameof(EnvVarRow.Type), nameof(EnvVarRow.Shown),
            badgeColors: StatusColors(), badgeWidth: 84), varView);
        var refList = CardList(CardTemplate(nameof(ConnRefRow.DisplayName), nameof(ConnRefRow.Status), sub: nameof(ConnRefRow.Shown),
            badgeColors: StatusColors(), badgeWidth: 84), refView);
        refList.Visibility = Visibility.Collapsed;

        // ── Edição ──
        var editTitle = Title("Escolha um item");
        var editHint = Hint("Variáveis: o valor atual deste ambiente (o padrão continua o da solução). Connection references: o ID da conexão (make.powerapps.com > Conexões).", 11.5);
        var value = ToolsUiFactory.InputBox();
        value.AcceptsReturn = true;
        value.TextWrapping = TextWrapping.Wrap;
        value.MinHeight = 90;
        value.Margin = new Thickness(0, 12, 0, 12);
        var save = Primary("Salvar");
        object? editing = null;
        void Edit(object? item)
        {
            editing = item;
            (editTitle.Text, value.Text) = item switch
            {
                EnvVarRow v => (v.SchemaName, v.Value ?? ""),
                ConnRefRow r => (r.LogicalName, r.ConnectionId ?? ""),
                _ => ("Escolha um item", ""),
            };
        }
        varList.SelectionChanged += (_, _) => Edit(varList.SelectedItem);
        refList.SelectionChanged += (_, _) => Edit(refList.SelectedItem);
        save.Click += async (_, _) =>
        {
            if (editing is null) { status.Text = "Escolha uma variável ou connection reference."; return; }
            if (MessageBox.Show($"Gravar em {Label(url)}?\n\n{editTitle.Text} = {value.Text}", "Salvar valor",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            var (item, text) = (editing, value.Text);
            await RunAsync(root, status, "Gravando...", async _ =>
            {
                if (item is EnvVarRow v) await Task.Run(() => svc.SetEnvironmentVariableAsync(url, v, text));
                else if (item is ConnRefRow r) await Task.Run(() => svc.SetConnectionAsync(url, r.Id, text));
                await LoadInto();
                return $"✓ {editTitle.Text} gravado em {Label(url)}.";
            });
        };
        var side = Panel(new StackPanel { Children = { editTitle, editHint, value, Row(0, save) } }, 18);
        side.VerticalAlignment = VerticalAlignment.Top;

        TextBox envBox = null!;
        async Task LoadInto()
        {
            var v = await Task.Run(() => svc.GetEnvironmentVariablesAsync(url));
            var r = await Task.Run(() => svc.GetConnectionReferencesAsync(url));
            vars.Clear(); refs.Clear();
            foreach (var x in v) vars.Add(x);
            foreach (var x in r) refs.Add(x);
            Edit(null);
        }
        var tabs = new WrapPanel();
        var missingChip = Chip("Só pendentes");
        missingChip.Click += (_, _) => { onlyMissing = missingChip.IsChecked == true; varView.Refresh(); refView.Refresh(); };
        void Tabs() => ChipGroup([$"Variáveis  {vars.Count}", $"Connection references  {refs.Count}"], varList.Visibility == Visibility.Visible ? 0 : 1, i =>
        {
            varList.Visibility = i == 0 ? Visibility.Visible : Visibility.Collapsed;
            refList.Visibility = i == 1 ? Visibility.Visible : Visibility.Collapsed;
        }, tabs);
        Tabs();
        var go = RoundButton("", "Carregar (Enter)");
        async Task Load() => await RunAsync(root, status, "Lendo variáveis e connection references...", async _ =>
        {
            url = envBox.Text;
            await LoadInto();
            Tabs();
            tabs.Children.Add(missingChip);
            var pend = vars.Count(x => x.Missing) + refs.Count(x => x.Missing);
            return pend == 0 ? $"✓ {Label(url)}: tudo com valor." : $"{Label(url)}: {pend} item(ns) sem valor.";
        });
        var envField = EnvField("URL do ambiente, ex.: PRD", out envBox, onEnter: () => _ = Load());
        go.Click += async (_, _) => await Load();

        var lists = new Grid { Children = { varList, refList } };
        var main = Titled(Header(status), WithEmpty(lists, EmptyState("", "As variáveis de ambiente e connection references aparecem aqui; as sem valor vêm primeiro."),
            () => vars.Count == 0 && refs.Count == 0, vars), tabs);
        tabs.Margin = new Thickness(0, 0, 0, 10);
        root = Page(null, Split(main, side, 300, 0.62), CommandBar("", envField, go));
        return root;
    }
}

/// <summary>Diff de um web resource entre os dois ambientes (linhas removidas em vermelho, novas em verde).</summary>
internal static class DiffWindow
{
    public static void Show(string name, string labelA, string labelB, string a, string b)
    {
        var lines = DiffEngine.Compute(a, b);
        var list = new ListBox { Background = AppTheme.Brush(AppTheme.Bg), BorderThickness = new Thickness(0), FontFamily = new FontFamily(MonoFont), FontSize = 12 };
        VirtualizingPanel.SetIsVirtualizing(list, true);
        list.ItemsSource = lines.Select(l => new TextBlock
        {
            Text = (l.Status switch { DiffStatus.Removed => "− ", DiffStatus.Added => "+ ", _ => "  " }) + l.Text,
            Foreground = AppTheme.Brush(l.Status switch { DiffStatus.Removed => AppTheme.Red, DiffStatus.Added => AppTheme.Green, _ => AppTheme.TextSub }),
            Background = l.Status == DiffStatus.Equal ? Brushes.Transparent : AppTheme.AlphaBrush(l.Status == DiffStatus.Removed ? AppTheme.Red : AppTheme.Green, 0x22),
            Padding = new Thickness(8, 1, 8, 1),
        }).ToList();
        var removed = lines.Count(l => l.Status == DiffStatus.Removed);
        var added = lines.Count(l => l.Status == DiffStatus.Added);
        var head = Hint($"−{removed} linha(s) só em {labelA}   +{added} linha(s) só em {labelB}", 12.5);
        head.Margin = new Thickness(16, 12, 16, 12);
        var dock = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        dock.Children.Add(head);
        dock.Children.Add(list);
        new Window
        {
            Title = $"{name}: {labelA} × {labelB}",
            Owner = Application.Current.MainWindow,
            Width = 1000,
            Height = 700,
            Background = AppTheme.Brush(AppTheme.Bg),
            Content = dock,
        }.Show();
    }
}
