// =============================================================================
//  NotesView.cs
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

public partial class NotesView : Page
{
    private readonly NotesViewModel _vm;

    // paleta compartilhada
    private static readonly Color CBg = AppTheme.Bg;
    private static readonly Color CSurface = AppTheme.Surface;
    private static readonly Color CSurface2 = AppTheme.Surface2;
    private static readonly Color CBorder = AppTheme.Border;
    private static readonly Color CText = AppTheme.Text;
    private static readonly Color CMuted = AppTheme.TextMuted;
    private static readonly Color CAccent = AppTheme.Accent;
    private static readonly Color CGreen = AppTheme.Green;
    private static readonly Color CRed = AppTheme.Red;
    private static readonly Color CBlue = AppTheme.Blue;

    // estado das abas
    private Core.Models.Notes.Note? _activeNote;
    private readonly Dictionary<int, TabEntry> _tabs = [];  // noteId → entry

    // elementos de layout
    private StackPanel? _tabStrip;
    private Grid? _editorArea;
    private TextBox? _titleBox;
    private TextBox? _contentBox;
    private TextBlock? _metaTb;
    private Border? _incidentBadge;
    private TextBlock? _incidentBadgeTb;
    private bool _suppressSave;

    private record TabEntry(Core.Models.Notes.Note Note, Border Tab, TextBlock Label);

    public NotesView(NotesViewModel vm)
    {
        _vm = vm;
        DataContext = _vm;
        Title = "Notas";
        Background = new SolidColorBrush(CBg);

        // ── root layout ───────────────────────────────────────────────────────
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // 0: header
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // 1: tab strip
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 2: editor

        root.Children.Add(BuildHeader());

        // ── tab strip ─────────────────────────────────────────────────────────
        var tabStripBorder = new Border
        {
            Background = AppTheme.Brush(AppTheme.Surface),
            BorderBrush = new SolidColorBrush(CBorder),
            BorderThickness = new Thickness(0, 0, 0, 1),
        };
        Grid.SetRow(tabStripBorder, 1);
        root.Children.Add(tabStripBorder);

        var tabStripScroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        _tabStrip = new StackPanel { Orientation = Orientation.Horizontal };
        tabStripScroll.Content = _tabStrip;
        tabStripBorder.Child = tabStripScroll;

        // ── editor area ───────────────────────────────────────────────────────
        _editorArea = new Grid { Margin = new Thickness(0) };
        _editorArea.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // toolbar
        _editorArea.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // textarea
        _editorArea.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // statusbar
        Grid.SetRow(_editorArea, 2);
        root.Children.Add(_editorArea);

        BuildEditorArea();

        Content = root;

        // Carrega notas existentes como abas
        foreach (var note in _vm.Notes)
            AddTab(note, activate: false);

        // Abre primeira aba ou placeholder
        if (_tabs.Count > 0)
            ActivateTab(_tabs.Values.First().Note);
        else
            ShowEmptyState();
    }

    // ── Header ────────────────────────────────────────────────────────────────

    private UIElement BuildHeader()
    {
        var hdr = new Grid
        {
            Background = new SolidColorBrush(CSurface),
            Margin = new Thickness(0),
        };
        hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleStack = new StackPanel { Margin = new Thickness(24, 14, 0, 14) };
        Grid.SetColumn(titleStack, 0);
        hdr.Children.Add(titleStack);

        var btnNew = new Button
        {
            Content = "+ Nova nota",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Background = new SolidColorBrush(Color.FromArgb(0x25, CAccent.R, CAccent.G, CAccent.B)),
            Foreground = new SolidColorBrush(CAccent),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, CAccent.R, CAccent.G, CAccent.B)),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            Padding = new Thickness(18, 8, 18, 8),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 24, 0),
        };
        btnNew.MouseEnter += (_, _) => btnNew.Background = new SolidColorBrush(Color.FromArgb(0x40, CAccent.R, CAccent.G, CAccent.B));
        btnNew.MouseLeave += (_, _) => btnNew.Background = new SolidColorBrush(Color.FromArgb(0x25, CAccent.R, CAccent.G, CAccent.B));
        btnNew.Click += (_, _) => NewNote();
        Grid.SetColumn(btnNew, 1);
        hdr.Children.Add(btnNew);

        Grid.SetRow(hdr, 0);
        return hdr;
    }

    // ── Editor Area ───────────────────────────────────────────────────────────

    // _pickerContainer is a Border whose .Child is replaced on each open — no reuse of visual nodes
    private Border? _pickerContainer;

    private void BuildEditorArea()
    {
        if (_editorArea == null) return;

        // ── Row 0: Toolbar ────────────────────────────────────────────────────
        var toolbar = new Border
        {
            Background = new SolidColorBrush(CSurface),
            BorderBrush = new SolidColorBrush(CBorder),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(20, 10, 20, 10),
        };
        Grid.SetRow(toolbar, 0);
        _editorArea.Children.Add(toolbar);

        var toolbarContent = new Grid();
        toolbarContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolbarContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.Child = toolbarContent;

        var leftBar = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(leftBar, 0);
        toolbarContent.Children.Add(leftBar);

        _titleBox = new TextBox
        {
            Background = Brushes.Transparent,
            Foreground = new SolidColorBrush(CText),
            BorderThickness = new Thickness(0),
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            Padding = new Thickness(0),
            CaretBrush = new SolidColorBrush(CAccent),
            IsEnabled = false,
        };
        _titleBox.TextChanged += OnTitleChanged;
        leftBar.Children.Add(_titleBox);

        _incidentBadge = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x20, CBlue.R, CBlue.G, CBlue.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x44, CBlue.R, CBlue.G, CBlue.B)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 3, 8, 3),
            Margin = new Thickness(0, 6, 0, 0),
            Cursor = Cursors.Hand,
            Visibility = Visibility.Collapsed,
        };
        _incidentBadgeTb = new TextBlock
        {
            FontSize = 11,
            FontFamily = new FontFamily("Consolas"),
            Foreground = new SolidColorBrush(CBlue),
        };
        _incidentBadge.Child = _incidentBadgeTb;
        _incidentBadge.MouseLeftButtonUp += (_, _) => ToggleIncidentPicker();
        leftBar.Children.Add(_incidentBadge);

        _metaTb = new TextBlock
        {
            FontSize = 10,
            Foreground = new SolidColorBrush(CMuted),
            Margin = new Thickness(0, 4, 0, 0),
        };
        leftBar.Children.Add(_metaTb);

        var rightBar = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(rightBar, 1);
        toolbarContent.Children.Add(rightBar);

        var btnLink = ToolbarBtn("🔗 Vincular chamado", CBlue);
        btnLink.Click += (_, _) => ToggleIncidentPicker();
        rightBar.Children.Add(btnLink);

        var btnUnlink = ToolbarBtn("✕ Desvincular", CMuted);
        btnUnlink.Margin = new Thickness(6, 0, 0, 0);
        btnUnlink.Click += (_, _) => UnlinkIncident();
        rightBar.Children.Add(btnUnlink);

        var btnDelete = ToolbarBtn("🗑 Excluir", CRed);
        btnDelete.Margin = new Thickness(6, 0, 0, 0);
        btnDelete.Click += (_, _) => DeleteActive();
        rightBar.Children.Add(btnDelete);

        // ── Row 1: editorStack (picker + textarea) ────────────────────────────
        var editorStack = new Grid();
        editorStack.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 0: picker
        editorStack.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 1: textarea
        Grid.SetRow(editorStack, 1);
        _editorArea.Children.Add(editorStack);

        // Picker container — child is rebuilt fresh each open; never reused across parents
        _pickerContainer = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x16, 0x1C, 0x25)),
            BorderBrush = new SolidColorBrush(CBorder),
            BorderThickness = new Thickness(0, 0, 0, 1),
            MaxHeight = 240,
            Visibility = Visibility.Collapsed,
        };
        Grid.SetRow(_pickerContainer, 0);
        editorStack.Children.Add(_pickerContainer);

        // Textarea
        _contentBox = new TextBox
        {
            Background = new SolidColorBrush(CBg),
            Foreground = new SolidColorBrush(CText),
            BorderThickness = new Thickness(0),
            FontSize = 14,
            FontFamily = new FontFamily("Consolas"),
            Padding = new Thickness(24, 18, 24, 18),
            AcceptsReturn = true,
            AcceptsTab = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            CaretBrush = new SolidColorBrush(CAccent),
            IsEnabled = false,
        };
        _contentBox.TextChanged += OnContentChanged;
        Grid.SetRow(_contentBox, 1);
        editorStack.Children.Add(_contentBox);

        // ── Row 2: Status bar ─────────────────────────────────────────────────
        var statusBar = new Border
        {
            Background = AppTheme.Brush(AppTheme.Surface),
            BorderBrush = new SolidColorBrush(CBorder),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(20, 5, 20, 5),
        };
        Grid.SetRow(statusBar, 2);
        _editorArea.Children.Add(statusBar);

        var statusGrid = new Grid();
        statusGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        statusGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        statusBar.Child = statusGrid;

        var savedTb = new TextBlock
        {
            Text = "Salvo automaticamente",
            FontSize = 10,
            Foreground = new SolidColorBrush(CMuted),
        };
        Grid.SetColumn(savedTb, 0);
        statusGrid.Children.Add(savedTb);

        var charCountTb = new TextBlock { FontSize = 10, Foreground = new SolidColorBrush(CMuted) };
        Grid.SetColumn(charCountTb, 1);
        statusGrid.Children.Add(charCountTb);

        _contentBox.TextChanged += (_, _) =>
        {
            if (_contentBox == null) return;
            var chars = _contentBox.Text.Length;
            var lines = _contentBox.Text.Split('\n').Length;
            charCountTb.Text = $"{chars} chars · {lines} linhas";
        };
    }

    // ── Tab management ────────────────────────────────────────────────────────

    private void AddTab(Core.Models.Notes.Note note, bool activate = true)
    {
        if (_tabStrip == null) return;

        var label = new TextBlock
        {
            Text = TruncateTitle(note.Title),
            FontSize = 12,
            Foreground = new SolidColorBrush(CMuted),
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 140,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        // Close button
        var closeBtn = new TextBlock
        {
            Text = "×",
            FontSize = 14,
            Foreground = new SolidColorBrush(CMuted),
            Margin = new Thickness(6, 0, 0, 0),
            Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var tabInner = new StackPanel { Orientation = Orientation.Horizontal };
        if (!string.IsNullOrEmpty(note.TicketNumber))
        {
            tabInner.Children.Add(new TextBlock
            {
                Text = "🔗 ",
                FontSize = 10,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 2, 0),
                Opacity = 0.6,
            });
        }
        tabInner.Children.Add(label);
        tabInner.Children.Add(closeBtn);

        var tab = new Border
        {
            Background = new SolidColorBrush(CSurface2),
            BorderBrush = new SolidColorBrush(CBorder),
            BorderThickness = new Thickness(1, 1, 1, 0),
            CornerRadius = new CornerRadius(6, 6, 0, 0),
            Padding = new Thickness(12, 7, 10, 7),
            Margin = new Thickness(0, 4, 3, 0),
            Cursor = Cursors.Hand,
            Child = tabInner,
        };

        var entry = new TabEntry(note, tab, label);
        _tabs[note.Id] = entry;

        tab.MouseLeftButtonUp += (_, e) =>
        {
            if (e.Source == closeBtn) return;
            ActivateTab(note);
        };
        closeBtn.MouseLeftButtonUp += (_, _) => CloseTab(note);
        closeBtn.MouseEnter += (_, _) => closeBtn.Foreground = new SolidColorBrush(CRed);
        closeBtn.MouseLeave += (_, _) => closeBtn.Foreground = new SolidColorBrush(CMuted);
        tab.MouseEnter += (_, _) => { if (_activeNote?.Id != note.Id) tab.Background = AppTheme.Brush(AppTheme.Surface2); };
        tab.MouseLeave += (_, _) => { if (_activeNote?.Id != note.Id) tab.Background = new SolidColorBrush(CSurface2); };

        // Insert before any "+" button placeholder
        _tabStrip.Children.Add(tab);

        if (activate)
            ActivateTab(note);
    }

    private void ActivateTab(Core.Models.Notes.Note note)
    {
        // Deactivate all
        foreach (var e in _tabs.Values)
        {
            e.Tab.Background = new SolidColorBrush(CSurface2);
            e.Tab.BorderBrush = new SolidColorBrush(CBorder);
            e.Label.Foreground = new SolidColorBrush(CMuted);
        }

        if (!_tabs.TryGetValue(note.Id, out var entry)) return;

        // Activate
        entry.Tab.Background = new SolidColorBrush(CSurface);
        entry.Tab.BorderBrush = new SolidColorBrush(CAccent);
        entry.Label.Foreground = new SolidColorBrush(CText);

        _activeNote = note;
        LoadNoteIntoEditor(note);
        HideEmptyState();
    }

    private void CloseTab(Core.Models.Notes.Note note)
    {
        if (!_tabs.TryGetValue(note.Id, out var entry)) return;

        // Save before closing
        if (_activeNote?.Id == note.Id)
            SaveActive();

        _tabStrip?.Children.Remove(entry.Tab);
        _tabs.Remove(note.Id);

        if (_activeNote?.Id == note.Id)
        {
            _activeNote = null;
            if (_tabs.Count > 0)
                ActivateTab(_tabs.Values.Last().Note);
            else
                ShowEmptyState();
        }
    }

    private void LoadNoteIntoEditor(Core.Models.Notes.Note note)
    {
        if (_titleBox == null || _contentBox == null) return;

        _suppressSave = true;
        _titleBox.IsEnabled = true;
        _contentBox.IsEnabled = true;
        _titleBox.Text = note.Title;
        _contentBox.Text = note.Content;
        _suppressSave = false;

        if (_metaTb != null)
            _metaTb.Text = $"Criada {note.CreatedAt:dd/MM/yyyy HH:mm}  ·  Editada {note.UpdatedAt:dd/MM/yyyy HH:mm}";

        UpdateIncidentBadge(note);
        RebuildIncidentPicker();
    }

    private void UpdateIncidentBadge(Core.Models.Notes.Note note)
    {
        if (_incidentBadge == null || _incidentBadgeTb == null) return;
        if (!string.IsNullOrEmpty(note.TicketNumber))
        {
            _incidentBadgeTb.Text = $"🔗 {note.TicketNumber}  {note.IncidentTitle ?? ""}".Trim();
            _incidentBadge.Visibility = Visibility.Visible;
        }
        else
        {
            _incidentBadge.Visibility = Visibility.Collapsed;
        }
    }

    // ── Incident picker ───────────────────────────────────────────────────────

    private bool _pickerOpen = false;

    private void ToggleIncidentPicker()
    {
        if (_pickerContainer == null) return;
        _pickerOpen = !_pickerOpen;
        if (_pickerOpen)
        {
            RebuildIncidentPicker();
            _pickerContainer.Visibility = Visibility.Visible;
        }
        else
        {
            _pickerContainer.Visibility = Visibility.Collapsed;
            _pickerContainer.Child = null;
        }
    }

    private void RebuildIncidentPicker()
    {
        if (_pickerContainer == null) return;

        // Build completely fresh every time — no reuse of visual nodes
        var outer = new Grid();
        outer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });  // search
        outer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // list

        var searchBox = new TextBox
        {
            Background = AppTheme.Brush(AppTheme.Bg),
            Foreground = new SolidColorBrush(CText),
            BorderBrush = new SolidColorBrush(CBorder),
            BorderThickness = new Thickness(0, 0, 0, 1),
            FontSize = 12,
            Padding = new Thickness(14, 8, 14, 8),
            CaretBrush = new SolidColorBrush(CAccent),
        };
        Grid.SetRow(searchBox, 0);
        outer.Children.Add(searchBox);

        var listPanel = new StackPanel();
        var listSv = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = 180,
            Content = listPanel,
        };
        Grid.SetRow(listSv, 1);
        outer.Children.Add(listSv);

        void PopulateList(string filter)
        {
            listPanel.Children.Clear();
            var matches = _vm.Incidents
                .Where(i => string.IsNullOrEmpty(filter) ||
                    i.TicketNumber.ToLower().Contains(filter) ||
                    i.Title.ToLower().Contains(filter) ||
                    (i.CustomerDisplayName ?? "").ToLower().Contains(filter))
                .Take(20);

            foreach (var inc in matches)
            {
                var row = new Border
                {
                    Padding = new Thickness(14, 8, 14, 8),
                    Cursor = Cursors.Hand,
                    BorderBrush = AppTheme.Brush(AppTheme.Surface2),
                    BorderThickness = new Thickness(0, 0, 0, 1),
                };
                var rowContent = new StackPanel { Orientation = Orientation.Horizontal };
                rowContent.Children.Add(new TextBlock
                {
                    Text = inc.TicketNumber,
                    FontSize = 11,
                    FontFamily = new FontFamily("Consolas"),
                    Foreground = new SolidColorBrush(CBlue),
                    Margin = new Thickness(0, 0, 10, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                });
                rowContent.Children.Add(new TextBlock
                {
                    Text = inc.Title.Length > 60 ? inc.Title[..60] + "…" : inc.Title,
                    FontSize = 12,
                    Foreground = new SolidColorBrush(CText),
                    VerticalAlignment = VerticalAlignment.Center,
                });
                row.Child = rowContent;

                var captured = inc;
                row.MouseEnter += (_, _) => row.Background = AppTheme.Brush(AppTheme.Surface2);
                row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
                row.MouseLeftButtonUp += (_, _) => LinkIncident(captured);
                listPanel.Children.Add(row);
            }

            if (!listPanel.Children.Cast<UIElement>().Any())
                listPanel.Children.Add(new TextBlock
                {
                    Text = "Nenhum chamado encontrado.",
                    FontSize = 11,
                    Foreground = new SolidColorBrush(CMuted),
                    Padding = new Thickness(14, 8, 14, 8),
                });
        }

        searchBox.TextChanged += (_, _) => PopulateList(searchBox.Text.ToLower());
        PopulateList("");

        // Assign fresh tree to container — no prior parent
        _pickerContainer.Child = outer;
    }

    private void LinkIncident(IncidentSnapshot inc)
    {
        if (_activeNote == null) return;
        _activeNote.IncidentId = inc.IncidentId;
        _activeNote.IncidentTitle = inc.Title;
        _activeNote.TicketNumber = inc.TicketNumber;
        SaveActive();
        UpdateIncidentBadge(_activeNote);
        UpdateTabIcon(_activeNote);
        ToggleIncidentPicker(); // close
    }

    private void UnlinkIncident()
    {
        if (_activeNote == null) return;
        _activeNote.IncidentId = null;
        _activeNote.IncidentTitle = null;
        _activeNote.TicketNumber = null;
        SaveActive();
        UpdateIncidentBadge(_activeNote);
        UpdateTabIcon(_activeNote);
    }

    private void UpdateTabIcon(Core.Models.Notes.Note note)
    {
        if (!_tabs.TryGetValue(note.Id, out var entry)) return;
        if (entry.Tab.Child is not StackPanel sp) return;
        // Rebuild inner
        sp.Children.Clear();
        if (!string.IsNullOrEmpty(note.TicketNumber))
            sp.Children.Add(new TextBlock
            {
                Text = "🔗 ",
                FontSize = 10,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 2, 0),
                Opacity = 0.6,
            });
        sp.Children.Add(entry.Label);
        var closeX = new TextBlock
        {
            Text = "×",
            FontSize = 14,
            Foreground = new SolidColorBrush(CMuted),
            Margin = new Thickness(6, 0, 0, 0),
            Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center,
        };
        closeX.MouseLeftButtonUp += (_, _) => CloseTab(note);
        closeX.MouseEnter += (_, _) => closeX.Foreground = new SolidColorBrush(CRed);
        closeX.MouseLeave += (_, _) => closeX.Foreground = new SolidColorBrush(CMuted);
        sp.Children.Add(closeX);
    }

    // ── Save / Delete ─────────────────────────────────────────────────────────

    private System.Threading.Timer? _autosaveTimer;

    private void OnTitleChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressSave || _activeNote == null || _titleBox == null) return;
        _activeNote.Title = _titleBox.Text;
        // Update tab label
        if (_tabs.TryGetValue(_activeNote.Id, out var entry))
            entry.Label.Text = TruncateTitle(_activeNote.Title);
        ScheduleAutosave();
    }

    private void OnContentChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressSave || _activeNote == null || _contentBox == null) return;
        _activeNote.Content = _contentBox.Text;
        ScheduleAutosave();
    }

    private void ScheduleAutosave()
    {
        _autosaveTimer?.Dispose();
        _autosaveTimer = new System.Threading.Timer(_ =>
            Dispatcher.Invoke(SaveActive), null, 800, System.Threading.Timeout.Infinite);
    }

    private void SaveActive()
    {
        if (_activeNote == null) return;
        _vm.SaveNote(_activeNote);
        if (_metaTb != null)
            _metaTb.Text = $"Criada {_activeNote.CreatedAt:dd/MM/yyyy HH:mm}  ·  Editada {_activeNote.UpdatedAt:dd/MM/yyyy HH:mm}";
    }

    private void DeleteActive()
    {
        if (_activeNote == null) return;
        var res = MessageBox.Show(
            $"Excluir a nota \"{_activeNote.Title}\"?",
            "Confirmar exclusão",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (res != MessageBoxResult.Yes) return;

        var toDelete = _activeNote;
        CloseTab(toDelete);
        _vm.DeleteNote(toDelete);
    }

    // ── New note ──────────────────────────────────────────────────────────────

    private void NewNote()
    {
        var note = _vm.CreateNote();
        AddTab(note, activate: true);
    }

    // ── Empty state ───────────────────────────────────────────────────────────

    private Border? _emptyState;

    private void ShowEmptyState()
    {
        if (_titleBox != null) { _titleBox.Text = ""; _titleBox.IsEnabled = false; }
        if (_contentBox != null) { _contentBox.Text = ""; _contentBox.IsEnabled = false; }

        if (_emptyState != null || _editorArea == null) return;

        _emptyState = new Border
        {
            Background = new SolidColorBrush(CBg),
        };
        var center = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        center.Children.Add(new TextBlock
        {
            Text = "📝",
            FontSize = 48,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 16),
        });
        center.Children.Add(new TextBlock
        {
            Text = "Nenhuma nota aberta",
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(CMuted),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 8),
        });
        center.Children.Add(new TextBlock
        {
            Text = "Clique em \"+ Nova nota\" para começar",
            FontSize = 13,
            Foreground = AppTheme.Brush(AppTheme.Border2),
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        _emptyState.Child = center;
        Grid.SetRow(_emptyState, 1);
        Grid.SetRowSpan(_emptyState, 2);
        _editorArea.Children.Add(_emptyState);
    }

    private void HideEmptyState()
    {
        if (_emptyState == null || _editorArea == null) return;
        _editorArea.Children.Remove(_emptyState);
        _emptyState = null;
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static string TruncateTitle(string t)
        => string.IsNullOrWhiteSpace(t) ? "Nova nota"
         : t.Length > 22 ? t[..22] + "…"
         : t;

    private static Button ToolbarBtn(string label, Color fg) => new()
    {
        Content = label,
        FontSize = 11,
        Background = new SolidColorBrush(Color.FromArgb(0x18, fg.R, fg.G, fg.B)),
        Foreground = new SolidColorBrush(fg),
        BorderBrush = new SolidColorBrush(Color.FromArgb(0x44, fg.R, fg.G, fg.B)),
        BorderThickness = new Thickness(1),
        Cursor = Cursors.Hand,
        Padding = new Thickness(10, 5, 10, 5),
    };
}
