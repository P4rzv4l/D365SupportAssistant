// =============================================================================
//  AppTheme.cs — Paleta única do app: grafite quente, cantos arredondados, azul suave de destaque.
//  Todas as telas usam estas cores; não espalhe Color.FromRgb/hex pelo código.
// =============================================================================

using System.Windows.Media;

namespace D365Assistant.Views.Theme;

public static class AppTheme
{
    // ── Fundos ────────────────────────────────────────────────────────────────
    public static readonly Color Bg = Parse("#262624");
    public static readonly Color Sidebar = Parse("#1E1E1D"); // menu lateral e barra de título
    public static readonly Color Surface = Parse("#2C2C2A");
    public static readonly Color Surface2 = Parse("#32322F");
    public static readonly Color Surface3 = Parse("#383835");

    // ── Bordas ────────────────────────────────────────────────────────────────
    public static readonly Color Border = Parse("#3B3B38");
    public static readonly Color Border2 = Parse("#4A4A46");

    // ── Texto ─────────────────────────────────────────────────────────────────
    public static readonly Color Text = Parse("#ECEBE6");
    public static readonly Color TextSub = Parse("#A6A49C");
    public static readonly Color TextMuted = Parse("#7F7D76");

    // ── Semânticas ────────────────────────────────────────────────────────────
    public static readonly Color Accent = Parse("#7AA2F7");   // seleção, links, item ativo
    public static readonly Color Primary = Parse("#4F7FE5");  // botão de ação principal
    public static readonly Color Blue = Parse("#58A6FF");
    public static readonly Color Green = Parse("#3FB950");
    public static readonly Color Red = Parse("#F85149");
    public static readonly Color Yellow = Parse("#D29922");
    public static readonly Color Orange = Parse("#DB6D28");
    public static readonly Color Purple = Parse("#A371F7");
    public static readonly Color Gray = Parse("#A6A49C");

    // ── Linhas de lista ───────────────────────────────────────────────────────
    public static readonly Color RowHover = Parse("#31312E");
    public static readonly Color RowSelected = Parse("#363B47");

    public static SolidColorBrush Brush(Color c) => new(c);
    public static SolidColorBrush Brush(string hex) => new(Parse(hex));
    public static SolidColorBrush AlphaBrush(Color c, byte alpha) => new(Color.FromArgb(alpha, c.R, c.G, c.B));

    // ── Botões: os quatro estilos do App.xaml (BtnPrimary/Secondary/Ghost/Danger) ──
    public enum Btn { Primary, Secondary, Ghost, Danger }

    public static System.Windows.Controls.Button Button(object content, Btn kind = Btn.Secondary, bool small = false)
    {
        var b = new System.Windows.Controls.Button
        {
            Content = content,
            Style = System.Windows.Application.Current?.TryFindResource("Btn" + kind) as System.Windows.Style,
        };
        if (small)
        {
            b.FontSize = 12;
            b.Padding = new System.Windows.Thickness(10, 5, 10, 5);
        }
        return b;
    }

    private static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);
}
