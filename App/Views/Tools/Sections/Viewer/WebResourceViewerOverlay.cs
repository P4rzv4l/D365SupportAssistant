// =============================================================================
//  WebResourceViewerOverlay.cs — Visualizador e editor de conteúdo em tela cheia.
//  Texto (JS, HTML, CSS, XML...) fica editável: salvar grava, publica e guarda
//  a versão anterior no histórico local, que dá para reabrir no editor.
// =============================================================================

using D365Assistant.Core.Models.WebResource;
using D365Assistant.Core.Services;
using D365Assistant.Core.Services.Tools;
using D365Assistant.Views.Theme;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using WpfBorder = System.Windows.Controls.Border;

namespace D365Assistant.Views.Tools.Sections.Viewer;

public sealed class WebResourceViewerOverlay
{
    private readonly HttpClient _http;
    private readonly IExternalAuthService _auth;
    private readonly CustomizationService _custom;
    private WebResource? _resource;
    private string _env = "";
    private bool _crlf;

    private readonly WpfBorder _overlay;
    private TextBlock? _titleTb;
    private TextBlock? _statusTb;
    private Grid? _contentArea;

    public WpfBorder Root => _overlay;

    public WebResourceViewerOverlay(HttpClient http, IExternalAuthService auth)
    {
        _http = http;
        _auth = auth;
        _custom = new CustomizationService(http, auth, new SolutionAlmService(http, auth));
        _overlay = Build();
    }

    // ── Show ──────────────────────────────────────────────────────────────────

    public async Task ShowAsync(WebResource resource, string environmentUrl)
    {
        _overlay.Visibility = Visibility.Visible;
        (_resource, _env) = (resource, environmentUrl);

        if (_titleTb != null) _titleTb.Text = resource.Name;
        if (_statusTb != null) _statusTb.Text = "⏳ Carregando conteúdo...";
        if (_contentArea != null) _contentArea.Children.Clear();

        try
        {
            var content = await FetchContentAsync(resource, environmentUrl);
            _crlf = content.Contains("\r\n");
            ShowText(content);

            if (_statusTb != null)
                _statusTb.Text = $"{resource.TypeLabel}  •  {CountLines(content)} linhas  •  {FormatSize(content)}" +
                                 (Editable ? "  •  editável" : "");
        }
        catch (Exception ex)
        {
            if (_statusTb != null)
                _statusTb.Text = $"⚠ Erro ao carregar: {ex.Message}";
        }
    }

    public void Hide() => _overlay.Visibility = Visibility.Collapsed;

    // Tipos de texto: HTML, CSS, JS, XML, XSL, SVG, RESX.
    private bool Editable => _resource?.TypeCode is 1 or 2 or 3 or 4 or 9 or 11 or 12;

    private void ShowText(string content)
    {
        if (_contentArea == null || _resource == null) return;
        var rtb = SyntaxHighlighter.Build(content, SyntaxHighlighter.DetectLanguage(_resource.TypeCode));
        if (Editable) SyntaxHighlighter.MakeEditable(rtb);
        _contentArea.Children.Clear();
        _contentArea.Children.Add(rtb);
    }

    /// <summary>Texto do editor com as quebras de linha do original.</summary>
    private string CurrentText()
    {
        if (_contentArea?.Children.Count is not > 0 || _contentArea.Children[0] is not RichTextBox rtb) return "";
        var t = SyntaxHighlighter.GetText(rtb);
        return _crlf ? t.Replace("\n", "\r\n") : t;
    }

    private async Task SaveAsync()
    {
        if (_resource is not { } r || !Editable) return;
        var host = Uri.TryCreate(_env, UriKind.Absolute, out var u) ? u.Host : _env;
        if (MessageBox.Show($"Salvar e publicar {r.Name} em {host}?\n\nA versão atual do ambiente fica guardada no histórico local.",
                "Salvar web resource", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        var text = CurrentText();
        _statusTb!.Text = "⏳ Salvando e publicando...";
        try
        {
            await Task.Run(() => _custom.SaveWebResourceAsync(_env, r.WebResourceId, r.Name, text));
            _statusTb.Text = $"✓ Salvo e publicado às {DateTime.Now:HH:mm:ss}  •  {CountLines(text)} linhas  •  {FormatSize(text)}";
        }
        catch (Exception ex) { _statusTb.Text = $"⚠ Erro ao salvar: {ex.Message}"; }
    }

    /// <summary>Menu com as versões guardadas antes de cada gravação; escolher uma carrega no editor (sem salvar).</summary>
    private void ShowHistory(Button anchor)
    {
        if (_resource is not { } r) return;
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        var origin = Uri.TryCreate(_env, UriKind.Absolute, out var u) ? u.GetLeftPart(UriPartial.Authority) : _env;
        foreach (var v in CustomizationService.ListVersions(origin, r.Name))
        {
            var item = new MenuItem { Header = $"Versão de {v.Label}", ToolTip = v.File };
            item.Click += (_, _) =>
            {
                ShowText(System.IO.File.ReadAllText(v.File));
                _statusTb!.Text = $"Versão de {v.Label} carregada no editor. Salve para publicar.";
            };
            menu.Items.Add(item);
        }
        if (menu.Items.Count == 0)
            menu.Items.Add(new MenuItem { Header = "Nenhuma versão guardada ainda (cada gravação guarda a anterior)", IsEnabled = false });
        menu.IsOpen = true;
    }

    // ── Build UI ──────────────────────────────────────────────────────────────

    private WpfBorder Build()
    {
        var overlay = new WpfBorder
        {
            Background = new SolidColorBrush(Color.FromArgb(0xF5, 0x0D, 0x11, 0x17)),
            Visibility = Visibility.Collapsed,
        };

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        overlay.Child = root;

        // ── Header ────────────────────────────────────────────────────────────
        var header = new WpfBorder
        {
            Background = AppTheme.Brush(AppTheme.Surface),
            BorderBrush = AppTheme.Brush(AppTheme.Border),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(20, 12, 20, 12),
        };
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        var hg = new Grid();
        hg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        hg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Child = hg;

        var left = new StackPanel();
        Grid.SetColumn(left, 0);
        hg.Children.Add(left);

        _titleTb = new TextBlock
        {
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = AppTheme.Brush(AppTheme.Text),
            FontFamily = new FontFamily("Consolas"),
        };
        left.Children.Add(_titleTb);

        _statusTb = new TextBlock
        {
            FontSize = 11,
            Foreground = AppTheme.Brush(AppTheme.TextSub),
            Margin = new Thickness(0, 4, 0, 0),
        };
        left.Children.Add(_statusTb);

        // Right: copy + close buttons
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        Grid.SetColumn(right, 1);
        hg.Children.Add(right);

        var btnCopy = HeaderButton("📋 Copiar tudo");
        btnCopy.Click += async (_, _) =>
        {
            if (_contentArea?.Children.Count > 0
                && _contentArea.Children[0] is RichTextBox rtb)
            {
                var text = new TextRange(
                    rtb.Document.ContentStart,
                    rtb.Document.ContentEnd).Text;
                System.Windows.Clipboard.SetText(text);
            }
        };
        right.Children.Add(btnCopy);

        var btnColor = HeaderButton("Recolorir");
        btnColor.Margin = new Thickness(8, 0, 0, 0);
        btnColor.ToolTip = "Refaz o destaque de sintaxe depois de editar";
        btnColor.Click += (_, _) => { if (Editable) ShowText(CurrentText()); };
        right.Children.Add(btnColor);

        var btnHistory = HeaderButton("Histórico");
        btnHistory.Margin = new Thickness(8, 0, 0, 0);
        btnHistory.Click += (_, _) => ShowHistory(btnHistory);
        right.Children.Add(btnHistory);

        var btnSave = AppTheme.Button("Salvar e publicar", AppTheme.Btn.Primary, small: true);
        btnSave.Margin = new Thickness(8, 0, 0, 0);
        btnSave.Click += async (_, _) => await SaveAsync();
        right.Children.Add(btnSave);

        var btnClose = HeaderButton("✕ Fechar");
        btnClose.Margin = new Thickness(8, 0, 0, 0);
        btnClose.Click += (_, _) => Hide();
        right.Children.Add(btnClose);

        // ── Content area ──────────────────────────────────────────────────────
        _contentArea = new Grid();
        Grid.SetRow(_contentArea, 1);
        root.Children.Add(_contentArea);

        return overlay;
    }

    private static Button HeaderButton(string label) => new()
    {
        Content = label,
        FontSize = 11,
        Background = AppTheme.Brush(AppTheme.Surface2),
        Foreground = AppTheme.Brush(AppTheme.TextSub),
        BorderBrush = AppTheme.Brush(AppTheme.Border),
        BorderThickness = new Thickness(1),
        Cursor = Cursors.Hand,
        Padding = new Thickness(12, 6, 12, 6),
    };

    // ── Fetch content ─────────────────────────────────────────────────────────

    private async Task<string> FetchContentAsync(WebResource resource, string environmentUrl)
    {
        var baseUrl = environmentUrl.TrimEnd('/') + "/api/data/v9.2/";
        var url = $"{baseUrl}webresourceset({resource.WebResourceId})?$select=content,name";

        var headers = await _auth.GetHeadersAsync(environmentUrl);
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        foreach (var (k, v) in headers)
            req.Headers.TryAddWithoutValidation(k, v);

        var resp = await _http.SendAsync(req);
        resp.EnsureSuccessStatusCode();

        var json = await resp.Content.ReadAsStringAsync();
        var doc = JsonDocument.Parse(json);

        if (doc.RootElement.TryGetProperty("content", out var contentEl))
        {
            var base64 = contentEl.GetString() ?? "";
            if (!string.IsNullOrEmpty(base64))
                return Encoding.UTF8.GetString(Convert.FromBase64String(base64));
        }

        return "// Conteúdo não disponível ou recurso binário.";
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static int CountLines(string content) =>
        content.Split('\n').Length;

    private static string FormatSize(string content)
    {
        var bytes = Encoding.UTF8.GetByteCount(content);
        return bytes < 1024 ? $"{bytes} B"
             : bytes < 1024 * 1024 ? $"{bytes / 1024.0:F1} KB"
             : $"{bytes / (1024.0 * 1024):F1} MB";
    }
}