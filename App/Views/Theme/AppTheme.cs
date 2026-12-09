// =============================================================================
//  AppTheme.cs — Paleta única do app (tema escuro do layout "Sidebar agrupada").
//  Todas as telas usam estas cores; não espalhe Color.FromRgb/hex pelo código.
// =============================================================================

using System.Windows.Media;

namespace D365Assistant.Views.Theme;

public static class AppTheme
{
    // ── Fundos ────────────────────────────────────────────────────────────────
    public static readonly Color Bg = Parse("#0D1117");
    public static readonly Color Surface = Parse("#161B22");
    public static readonly Color Surface2 = Parse("#1C2128");
    public static readonly Color Surface3 = Parse("#21262D");

    // ── Bordas ────────────────────────────────────────────────────────────────
    public static readonly Color Border = Parse("#30363D");
    public static readonly Color Border2 = Parse("#3D444D");

    // ── Texto ─────────────────────────────────────────────────────────────────
    public static readonly Color Text = Parse("#E6EDF3");
    public static readonly Color TextSub = Parse("#8B949E");
    public static readonly Color TextMuted = Parse("#6E7681");

    // ── Semânticas ────────────────────────────────────────────────────────────
    public static readonly Color Accent = Parse("#2F81F7");   // seleção, links, item ativo
    public static readonly Color Primary = Parse("#238636");  // botão de ação principal
    public static readonly Color Blue = Parse("#58A6FF");
    public static readonly Color Green = Parse("#3FB950");
    public static readonly Color Red = Parse("#F85149");
    public static readonly Color Yellow = Parse("#D29922");
    public static readonly Color Orange = Parse("#DB6D28");
    public static readonly Color Purple = Parse("#A371F7");
    public static readonly Color Gray = Parse("#8B949E");

    // ── Linhas de lista ───────────────────────────────────────────────────────
    public static readonly Color RowHover = Parse("#161B22");
    public static readonly Color RowSelected = Parse("#1C2D41");

    public static SolidColorBrush Brush(Color c) => new(c);
    public static SolidColorBrush Brush(string hex) => new(Parse(hex));
    public static SolidColorBrush AlphaBrush(Color c, byte alpha) => new(Color.FromArgb(alpha, c.R, c.G, c.B));

    private static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);
}
