// =============================================================================
//  SupportCardsWindow.cs — easter egg: "Conheça os membros do suporte".
//  Abre com 10 cliques em "Chamados" na barra lateral (MainWindow).
//
//  Leque de cartas → passar o mouse levanta a carta → clicar leva a carta ao
//  centro, gira mostrando o verso e abre o destaque (carta grande + ficha +
//  miniaturas). "Voltar ao leque" faz o caminho inverso.
//  Dados em Suporte/membros.json, ao lado do executável.
// =============================================================================

using D365Assistant.Core.Models;
using D365Assistant.Views.Theme;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace D365Assistant.Views.EasterEgg;

public sealed class SupportCardsWindow : Window
{
    private const double CardW = 210, CardH = CardW * 88 / 63;

    private readonly List<SupportMember> _members;
    private readonly Canvas _fan = new() { ClipToBounds = false };
    private readonly Grid _detail = new() { Opacity = 0, Visibility = Visibility.Collapsed };
    private readonly List<FanCard> _cards = [];
    private bool _busy;
    private int _current;

    // Destaque
    private readonly Border _bigHost = new();
    private readonly ScaleTransform _bigFlip = new();
    private readonly StackPanel _info = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _thumbs = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };

    private sealed record FanCard(Border Root, Border Flipper, ScaleTransform Scale, RotateTransform Rotate,
        TranslateTransform Move, ScaleTransform Flip, double X, double Y, double Angle, int Index);

    public SupportCardsWindow(string jsonPath)
    {
        Title = "Grimório · segredo encontrado";
        Width = 1200; Height = 780; MinWidth = 1000; MinHeight = 700;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new RadialGradientBrush(Hex("#2E2D2A"), Hex("#1A1A19")) { Center = new Point(.5, .3), GradientOrigin = new Point(.5, .3), RadiusX = .8, RadiusY = .9 };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { if (_detail.Visibility == Visibility.Visible) BackToFan(); else Close(); } };

        try { _members = SupportMember.Load(jsonPath); }
        catch (Exception ex) { _members = []; Serilog.Log.Warning(ex, "[EasterEgg] membros.json inválido"); }

        var root = new DockPanel();
        var head = new StackPanel { Margin = new Thickness(0, 22, 0, 0) };
        head.Children.Add(new TextBlock { Text = "Conheça os membros do suporte", FontSize = 26, FontWeight = FontWeights.SemiBold, Foreground = AppTheme.Brush(AppTheme.Text), HorizontalAlignment = HorizontalAlignment.Center });
        head.Children.Add(new TextBlock
        {
            Text = _members.Count == 0 ? $"Nenhum membro em {jsonPath}." : "Você achou o easter egg. Passe o mouse nas cartas e clique numa delas.",
            FontSize = 13.5, Foreground = AppTheme.Brush(AppTheme.TextMuted), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0),
        });
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);

        var stage = new Grid();
        stage.Children.Add(_fan);
        stage.Children.Add(_detail);
        root.Children.Add(stage);
        Content = root;

        BuildDetail();
        _fan.SizeChanged += (_, _) => LayoutFan();
        Loaded += (_, _) => { BuildFan(); DealIn(); };
    }

    // ══ LEQUE ══════════════════════════════════════════════════════════════════

    private void BuildFan()
    {
        var n = _members.Count;
        var mid = (n - 1) / 2.0;
        var spacing = Math.Min(150, 950.0 / Math.Max(1, n));
        for (var i = 0; i < n; i++)
        {
            var d = i - mid;
            var angle = n == 1 ? 0 : d * Math.Min(12, 60.0 / n);
            var card = MakeFanCard(_members[i], i, d * spacing, Math.Abs(d) * Math.Abs(d) * 9 + 20, angle);
            _cards.Add(card);
            _fan.Children.Add(card.Root);
        }
        LayoutFan();
    }

    private void LayoutFan()
    {
        foreach (var c in _cards)
        {
            Canvas.SetLeft(c.Root, (_fan.ActualWidth - CardW) / 2);
            Canvas.SetTop(c.Root, (_fan.ActualHeight - CardH) / 2 - 60);
        }
    }

    private FanCard MakeFanCard(SupportMember m, int i, double x, double y, double angle)
    {
        var scale = new ScaleTransform(1, 1);
        var rotate = new RotateTransform(0);
        var move = new TranslateTransform(0, 400);
        var flip = new ScaleTransform(1, 1);
        var flipper = new Border { Child = Face(m, CardW), RenderTransformOrigin = new Point(.5, .5), RenderTransform = flip };
        var root = new Border
        {
            Width = CardW, Height = CardH, Cursor = Cursors.Hand, Opacity = 0, Child = flipper,
            RenderTransformOrigin = new Point(.5, .5),
            RenderTransform = new TransformGroup { Children = { scale, rotate, move } },
        };
        Panel.SetZIndex(root, 100 - (int)Math.Abs(x));
        var card = new FanCard(root, flipper, scale, rotate, move, flip, x, y, angle, i);

        root.MouseEnter += (_, _) =>
        {
            if (_busy) return;
            Panel.SetZIndex(root, 1000);
            Animate(move, TranslateTransform.YProperty, y - 40, 220);
            Animate(scale, ScaleTransform.ScaleXProperty, 1.1, 220);
            Animate(scale, ScaleTransform.ScaleYProperty, 1.1, 220);
            Animate(rotate, RotateTransform.AngleProperty, angle * .4, 220);
        };
        root.MouseLeave += (_, _) =>
        {
            if (_busy) return;
            Panel.SetZIndex(root, 100 - (int)Math.Abs(x));
            RestFan(card, 220);
        };
        root.MouseLeftButtonUp += (_, _) => OpenCard(card);
        return card;
    }

    private static void RestFan(FanCard c, int ms, int delay = 0)
    {
        Animate(c.Move, TranslateTransform.XProperty, c.X, ms, delay);
        Animate(c.Move, TranslateTransform.YProperty, c.Y, ms, delay);
        Animate(c.Rotate, RotateTransform.AngleProperty, c.Angle, ms, delay);
        Animate(c.Scale, ScaleTransform.ScaleXProperty, 1, ms, delay);
        Animate(c.Scale, ScaleTransform.ScaleYProperty, 1, ms, delay);
        Animate(c.Root, OpacityProperty, 1, ms, delay);
    }

    /// <summary>Entrada: as cartas sobem do pé da tela e abrem em leque, uma de cada vez.</summary>
    private void DealIn()
    {
        foreach (var c in _cards) RestFan(c, 520, 120 + c.Index * 90);
    }

    /// <summary>Clique: carta vai ao centro, gira mostrando o verso e abre o destaque.</summary>
    private void OpenCard(FanCard c)
    {
        if (_busy) return;
        _busy = true;
        Panel.SetZIndex(c.Root, 2000);
        foreach (var o in _cards.Where(o => o != c)) Animate(o.Root, OpacityProperty, .15, 300);

        Animate(c.Move, TranslateTransform.XProperty, 0, 380);
        Animate(c.Move, TranslateTransform.YProperty, -10, 380);
        Animate(c.Rotate, RotateTransform.AngleProperty, 0, 380);
        Animate(c.Scale, ScaleTransform.ScaleXProperty, 1.35, 380);
        Animate(c.Scale, ScaleTransform.ScaleYProperty, 1.35, 380, done: () =>
            // meia volta: some de lado, troca pelo verso, volta; depois abre o destaque
            Animate(c.Flip, ScaleTransform.ScaleXProperty, 0, 160, done: () =>
            {
                c.Flipper.Child = Back(CardW);
                Animate(c.Flip, ScaleTransform.ScaleXProperty, 1, 160, done: () =>
                    Animate(c.Flip, ScaleTransform.ScaleXProperty, 0, 160, done: () =>
                    {
                        ShowDetail(c.Index);
                        Animate(_fan, OpacityProperty, 0, 220, done: () =>
                        {
                            _fan.Visibility = Visibility.Collapsed;
                            c.Flipper.Child = Face(_members[c.Index], CardW);
                            Set(c.Flip, ScaleTransform.ScaleXProperty, 1);
                            _busy = false;
                        });
                    }));
            }));
    }

    private void BackToFan()
    {
        if (_busy) return;
        _busy = true;
        Animate(_detail, OpacityProperty, 0, 220, done: () =>
        {
            _detail.Visibility = Visibility.Collapsed;
            _fan.Visibility = Visibility.Visible;
            Set(_fan, OpacityProperty, 1);
            foreach (var c in _cards)
            {
                Panel.SetZIndex(c.Root, 100 - (int)Math.Abs(c.X));
                Set(c.Root, OpacityProperty, 0);
                Set(c.Move, TranslateTransform.XProperty, 0); Set(c.Move, TranslateTransform.YProperty, 400);
                Set(c.Rotate, RotateTransform.AngleProperty, 0);
                Set(c.Scale, ScaleTransform.ScaleXProperty, 1); Set(c.Scale, ScaleTransform.ScaleYProperty, 1);
            }
            DealIn();
            _busy = false;
        });
    }

    // ══ DESTAQUE ═══════════════════════════════════════════════════════════════

    private void BuildDetail()
    {
        _detail.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _detail.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var top = new Grid { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(470) });

        var floatMove = new TranslateTransform();
        _bigHost.RenderTransformOrigin = new Point(.5, .5);
        _bigHost.RenderTransform = new TransformGroup { Children = { _bigFlip, floatMove } };
        _bigHost.Margin = new Thickness(0, 0, 56, 0);
        // flutua devagar, sobe e desce
        floatMove.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-7, 7, TimeSpan.FromSeconds(2.2))
        { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } });
        top.Children.Add(_bigHost);
        Grid.SetColumn(_info, 1);
        top.Children.Add(_info);
        _detail.Children.Add(top);

        var bottom = new StackPanel { Margin = new Thickness(0, 0, 0, 26) };
        bottom.Children.Add(_thumbs);
        var nav = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 16, 0, 0) };
        var prev = Pill("◀  anterior"); prev.MouseLeftButtonUp += (_, _) => Go(_current - 1);
        var back = Pill("Voltar ao leque"); back.MouseLeftButtonUp += (_, _) => BackToFan();
        var next = Pill("próxima  ▶"); next.MouseLeftButtonUp += (_, _) => Go(_current + 1);
        nav.Children.Add(prev); nav.Children.Add(back); nav.Children.Add(next);
        bottom.Children.Add(nav);
        Grid.SetRow(bottom, 1);
        _detail.Children.Add(bottom);
    }

    private void ShowDetail(int index)
    {
        _current = index;
        FillDetail();
        _detail.Visibility = Visibility.Visible;
        Set(_detail, OpacityProperty, 0);
        Set(_bigFlip, ScaleTransform.ScaleXProperty, 0);
        Animate(_detail, OpacityProperty, 1, 260);
        Animate(_bigFlip, ScaleTransform.ScaleXProperty, 1, 220);
    }

    /// <summary>Troca de membro no destaque: a carta grande gira e volta com o próximo.</summary>
    private void Go(int index)
    {
        if (_busy || _members.Count == 0) return;
        index = (index % _members.Count + _members.Count) % _members.Count;
        if (index == _current) return;
        _busy = true;
        Animate(_bigFlip, ScaleTransform.ScaleXProperty, 0, 150, done: () =>
        {
            _current = index;
            FillDetail();
            Animate(_bigFlip, ScaleTransform.ScaleXProperty, 1, 150, done: () => _busy = false);
        });
    }

    private void FillDetail()
    {
        var m = _members[_current];
        var c = Hex(m.Color);
        _bigHost.Child = Face(m, 300);

        _info.Children.Clear();
        _info.Children.Add(new TextBlock { Text = $"CARTA {m.RarityName.ToUpperInvariant()}  ·  ELEMENTO {m.Element.ToUpperInvariant()}", FontSize = 12.5, Foreground = new SolidColorBrush(c), FontWeight = FontWeights.SemiBold });
        _info.Children.Add(new TextBlock { Text = m.Name, FontSize = 34, FontWeight = FontWeights.Bold, Foreground = AppTheme.Brush(AppTheme.Text), Margin = new Thickness(0, 6, 0, 2), TextWrapping = TextWrapping.Wrap });
        _info.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(m.Since) ? m.Role : $"{m.Role} · no suporte desde {m.Since}",
            FontSize = 15, Foreground = AppTheme.Brush(AppTheme.TextSub), TextWrapping = TextWrapping.Wrap,
        });

        var box = new StackPanel();
        void Row(string k, string v)
        {
            if (string.IsNullOrWhiteSpace(v)) return;
            box.Children.Add(new TextBlock { Text = k, FontSize = 12.5, Foreground = AppTheme.Brush(AppTheme.TextMuted), Margin = new Thickness(0, box.Children.Count == 0 ? 0 : 12, 0, 2) });
            box.Children.Add(new TextBlock { Text = v, FontSize = 15, Foreground = AppTheme.Brush(AppTheme.Text), TextWrapping = TextWrapping.Wrap });
        }
        Row("Frase clássica", string.IsNullOrWhiteSpace(m.Catchphrase) ? "" : $"“{m.Catchphrase}”");
        Row("Combustível", m.Fuel);
        Row("Superpoder", m.Ability);
        _info.Children.Add(new Border
        {
            Background = AppTheme.Brush(AppTheme.Surface), BorderBrush = AppTheme.Brush(AppTheme.Border), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14), Padding = new Thickness(18, 16, 18, 16), Margin = new Thickness(0, 18, 0, 0), Child = box,
        });

        _thumbs.Children.Clear();
        for (var i = 0; i < _members.Count; i++)
        {
            var idx = i;
            var t = new Border
            {
                Child = Face(_members[i], 74, mini: true), Margin = new Thickness(7, 0, 7, 0), Cursor = Cursors.Hand,
                Opacity = i == _current ? 1 : .5, Padding = new Thickness(3), CornerRadius = new CornerRadius(9),
                BorderThickness = new Thickness(2), BorderBrush = i == _current ? AppTheme.Brush(AppTheme.Accent) : Brushes.Transparent,
            };
            t.MouseEnter += (_, _) => { if (idx != _current) t.Opacity = .85; };
            t.MouseLeave += (_, _) => { if (idx != _current) t.Opacity = .5; };
            t.MouseLeftButtonUp += (_, _) => Go(idx);
            _thumbs.Children.Add(t);
        }
    }

    // ══ CARTA ══════════════════════════════════════════════════════════════════

    /// <summary>Frente da carta. Tudo escala com a largura (w).</summary>
    private static Border Face(SupportMember m, double w, bool mini = false)
    {
        var k = w / 250.0;
        var c1 = Hex(m.Color);
        var c2 = Darken(c1, .45);
        var fs = 11.8 * k;

        var stack = new DockPanel { LastChildFill = false };

        var top = new DockPanel();
        var lv = new TextBlock { Text = $"Nv.{m.Level}", FontSize = fs * 1.05, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(c1), VerticalAlignment = VerticalAlignment.Bottom };
        DockPanel.SetDock(lv, Dock.Right);
        top.Children.Add(lv);
        top.Children.Add(new TextBlock { Text = m.Name, FontSize = fs * 1.35, FontWeight = FontWeights.Bold, Foreground = AppTheme.Brush(AppTheme.Text), TextTrimming = TextTrimming.CharacterEllipsis });
        DockPanel.SetDock(top, Dock.Top);
        stack.Children.Add(top);

        // retrato
        var pic = new Grid { Height = w * .62, Margin = new Thickness(0, 7 * k, 0, 6 * k) };
        pic.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(9 * k), BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 255, 255, 255)), BorderThickness = new Thickness(1),
            Background = new RadialGradientBrush(Lighten(c1, .15), c2) { Center = new Point(.5, .35), GradientOrigin = new Point(.5, .35), RadiusX = .8, RadiusY = .8 },
        });
        pic.Children.Add(Portrait(m, w * .3));
        if (!string.IsNullOrWhiteSpace(m.Element))
            pic.Children.Add(new Border
            {
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(7 * k),
                Background = new SolidColorBrush(Color.FromArgb(0x73, 0, 0, 0)), CornerRadius = new CornerRadius(10 * k), Padding = new Thickness(7 * k, 1 * k, 7 * k, 2 * k),
                Child = new TextBlock { Text = m.Element, FontSize = fs * .82, Foreground = Brushes.White },
            });
        pic.Children.Add(Shine(m.Rarity >= 4, k));
        DockPanel.SetDock(pic, Dock.Top);
        stack.Children.Add(pic);

        var role = new TextBlock { Text = m.Role, FontSize = fs * .9, Foreground = AppTheme.Brush(AppTheme.TextSub), TextTrimming = TextTrimming.CharacterEllipsis };
        DockPanel.SetDock(role, Dock.Top);
        stack.Children.Add(role);

        var hab = new StackPanel();
        hab.Children.Add(new TextBlock { Text = "HABILIDADE", FontSize = fs * .72, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(c1) });
        hab.Children.Add(new TextBlock { Text = m.Ability, FontSize = fs * .88, Foreground = AppTheme.Brush(AppTheme.Text), TextWrapping = TextWrapping.Wrap });
        var habBox = new Border { Background = new SolidColorBrush(Color.FromArgb(0x0C, 255, 255, 255)), CornerRadius = new CornerRadius(6 * k), Padding = new Thickness(7 * k, 5 * k, 7 * k, 5 * k), Margin = new Thickness(0, 5 * k, 0, 0), Child = hab };
        DockPanel.SetDock(habBox, Dock.Top);
        stack.Children.Add(habBox);

        if (!mini)
        {
            var stats = new StackPanel { Margin = new Thickness(0, 7 * k, 0, 0) };
            stats.Children.Add(Stat("Paciência", m.Patience, c1, fs, k));
            stats.Children.Add(Stat("Conhecimento", m.Knowledge, c1, fs, k));
            stats.Children.Add(Stat("SLA em dia", m.Sla, c1, fs, k));
            DockPanel.SetDock(stats, Dock.Top);
            stack.Children.Add(stats);
        }

        var foot = new DockPanel();
        var stars = new TextBlock { FontSize = fs * .95 };
        stars.Inlines.Add(new System.Windows.Documents.Run(new string('★', m.Rarity)) { Foreground = AppTheme.Brush(AppTheme.Yellow) });
        stars.Inlines.Add(new System.Windows.Documents.Run(new string('★', 5 - m.Rarity)) { Foreground = AppTheme.Brush(AppTheme.Border2) });
        foot.Children.Add(stars);
        DockPanel.SetDock(foot, Dock.Bottom);
        stack.Children.Add(foot);

        var inner = new Border
        {
            CornerRadius = new CornerRadius(10 * k), BorderBrush = new SolidColorBrush(Color.FromArgb(0x17, 255, 255, 255)), BorderThickness = new Thickness(1),
            Background = new LinearGradientBrush(Hex("#2A2A28"), Hex("#1D1D1C"), 90), Padding = new Thickness(12 * k), Child = stack,
        };
        var frame = new Grid();
        frame.Children.Add(inner);
        if (m.Rarity >= 4) frame.Children.Add(Holo(k)); // brilho holográfico nas épicas e lendárias

        return new Border
        {
            Width = w, Height = w * 88 / 63, CornerRadius = new CornerRadius(15 * k), Padding = new Thickness(8.5 * k),
            Background = new LinearGradientBrush(new GradientStopCollection { new(c1, 0), new(c2, .6), new(Hex("#1A1A19"), 1) }, new Point(0, 0), new Point(1, 1)),
            Effect = mini ? null : new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 40 * k, ShadowDepth = 14 * k, Opacity = .55, Direction = 270 },
            Child = frame,
        };
    }

    private static Border Back(double w)
    {
        var k = w / 250.0;
        var s = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        s.Children.Add(new TextBlock
        {
            Text = "✦", FontSize = 64 * k, Foreground = AppTheme.Brush(AppTheme.Accent), HorizontalAlignment = HorizontalAlignment.Center,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = AppTheme.Accent, BlurRadius = 24, ShadowDepth = 0, Opacity = .9 },
        });
        s.Children.Add(new TextBlock { Text = "G R I M Ó R I O", FontSize = 15 * k, FontWeight = FontWeights.Bold, Foreground = AppTheme.Brush(AppTheme.Text), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8 * k, 0, 0) });
        s.Children.Add(new TextBlock { Text = "cartas do suporte", FontSize = 11 * k, Foreground = AppTheme.Brush(AppTheme.TextMuted), HorizontalAlignment = HorizontalAlignment.Center });
        return new Border
        {
            Width = w, Height = w * 88 / 63, CornerRadius = new CornerRadius(15 * k), Padding = new Thickness(8.5 * k),
            Background = new LinearGradientBrush(Hex("#3B3B38"), Hex("#1E1E1D"), 45),
            Child = new Border
            {
                CornerRadius = new CornerRadius(10 * k), Child = s,
                Background = new LinearGradientBrush(new GradientStopCollection { new(Hex("#232322"), 0), new(Hex("#232322"), .5), new(Hex("#282826"), .5), new(Hex("#282826"), 1) }, new Point(0, 0), new Point(.04, .04))
                { SpreadMethod = GradientSpreadMethod.Repeat },
            },
        };
    }

    private static FrameworkElement Portrait(SupportMember m, double size)
    {
        var ring = new Ellipse { Width = size, Height = size, Stroke = new SolidColorBrush(Color.FromArgb(0x5A, 255, 255, 255)), StrokeThickness = 2 };
        if (File.Exists(m.Photo))
        {
            try
            {
                var img = new BitmapImage();
                img.BeginInit(); img.CacheOption = BitmapCacheOption.OnLoad; img.UriSource = new Uri(m.Photo); img.DecodePixelWidth = 400; img.EndInit();
                ring.Fill = new ImageBrush(img) { Stretch = Stretch.UniformToFill };
                return ring;
            }
            catch { /* foto inválida: cai nas iniciais */ }
        }
        ring.Fill = new SolidColorBrush(Color.FromArgb(0x8C, 20, 20, 19));
        var g = new Grid { Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        g.Children.Add(ring);
        g.Children.Add(new TextBlock { Text = m.Initials, FontSize = size * .36, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        return g;
    }

    private static UIElement Stat(string label, int value, Color c, double fs, double k)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, 3.5 * k) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(74 * k) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24 * k) });
        g.Children.Add(new TextBlock { Text = label, FontSize = fs * .78, Foreground = AppTheme.Brush(AppTheme.TextSub), VerticalAlignment = VerticalAlignment.Center });
        var track = new Grid { Height = 5 * k, VerticalAlignment = VerticalAlignment.Center };
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1, value), GridUnitType.Star) });
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, 100 - value), GridUnitType.Star) });
        var bg = new Border { Background = new SolidColorBrush(Color.FromArgb(0x14, 255, 255, 255)), CornerRadius = new CornerRadius(3 * k) };
        Grid.SetColumnSpan(bg, 2);
        track.Children.Add(bg);
        track.Children.Add(new Border { Background = new SolidColorBrush(c), CornerRadius = new CornerRadius(3 * k) });
        Grid.SetColumn(track, 1);
        g.Children.Add(track);
        var v = new TextBlock { Text = value.ToString(), FontSize = fs * .78, FontWeight = FontWeights.Bold, Foreground = AppTheme.Brush(AppTheme.Text), HorizontalAlignment = HorizontalAlignment.Right };
        Grid.SetColumn(v, 2);
        g.Children.Add(v);
        return g;
    }

    /// <summary>Faixa de luz que atravessa o retrato; nas raras passa sem parar.</summary>
    private static UIElement Shine(bool animated, double k)
    {
        var move = new TranslateTransform(-1, 0);
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0), EndPoint = new Point(1, .35), RelativeTransform = move,
            GradientStops = { new(Colors.Transparent, .3), new(Color.FromArgb(0x48, 255, 255, 255), .45), new(Colors.Transparent, .6) },
        };
        if (animated)
            move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-1, 1, TimeSpan.FromSeconds(2.6)) { RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(Random.Shared.NextDouble() * 2) });
        else
            move.X = .1;
        return new Border { Background = brush, CornerRadius = new CornerRadius(9 * k), IsHitTestVisible = false };
    }

    private static UIElement Holo(double k)
    {
        var move = new TranslateTransform();
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0), EndPoint = new Point(1, 1), SpreadMethod = GradientSpreadMethod.Reflect, RelativeTransform = move, Opacity = .13,
            GradientStops = { new(Hex("#FF6EC7"), 0), new(Hex("#7AA2F7"), .25), new(Hex("#3FB950"), .5), new(Hex("#E3B341"), .75), new(Hex("#FF6EC7"), 1) },
        };
        move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-.5, .5, TimeSpan.FromSeconds(4)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
        return new Border { Background = brush, CornerRadius = new CornerRadius(10 * k), IsHitTestVisible = false };
    }

    // ══ UTILITÁRIOS ════════════════════════════════════════════════════════════

    private static Border Pill(string text)
    {
        var b = new Border
        {
            BorderBrush = AppTheme.Brush(AppTheme.Border2), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(16),
            Padding = new Thickness(16, 6, 16, 7), Margin = new Thickness(6, 0, 6, 0), Cursor = Cursors.Hand, Background = Brushes.Transparent,
            Child = new TextBlock { Text = text, FontSize = 13, Foreground = AppTheme.Brush(AppTheme.TextSub) },
        };
        b.MouseEnter += (_, _) => b.Background = AppTheme.Brush(AppTheme.RowSelected);
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        return b;
    }

    private static void Animate(IAnimatable target, DependencyProperty prop, double to, int ms, int delay = 0, Action? done = null)
    {
        var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms))
        {
            BeginTime = TimeSpan.FromMilliseconds(delay),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        if (done != null) a.Completed += (_, _) => done();
        target.BeginAnimation(prop, a);
    }

    /// <summary>Tira a animação que segura o valor e grava o novo.</summary>
    private static void Set(IAnimatable target, DependencyProperty prop, double value)
    {
        target.BeginAnimation(prop, null);
        ((DependencyObject)target).SetValue(prop, value);
    }

    private static Color Hex(string s)
    {
        try { return (Color)ColorConverter.ConvertFromString(s); }
        catch { return AppTheme.Accent; }
    }

    private static Color Darken(Color c, double f) => Color.FromRgb((byte)(c.R * f), (byte)(c.G * f), (byte)(c.B * f));
    private static Color Lighten(Color c, double f) => Color.FromRgb((byte)(c.R + (255 - c.R) * f), (byte)(c.G + (255 - c.G) * f), (byte)(c.B + (255 - c.B) * f));
}
