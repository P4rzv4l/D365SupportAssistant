// =============================================================================
//  Grimoire.cs — os caminhos secretos para as cartas do suporte:
//  10 cliques em "Chamados", o feitiço "lumos" na paleta Ctrl+K, as runas do
//  livro na sidebar (G R I M O) e perguntar ao Assistente de IA quem escreveu o grimório.
// =============================================================================

using D365Assistant.Views.Theme;
using System.Globalization;
using System.IO;
using System.Text;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace D365Assistant.Views.EasterEgg;

public static class Grimoire
{
    /// <summary>Versão do app (o workflow de release passa -p:Version=X.Y.Z).</summary>
    public static string Version { get; } = Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "?";

    /// <summary>Palavras que, digitadas na paleta, abrem as cartas.</summary>
    public static bool IsSpell(string text) => Fold(text) is "lumos" or "abracadabra" or "revelio";

    /// <summary>"quem escreveu este grimório?" e parecidas.</summary>
    public static bool IsAuthorQuestion(string text)
    {
        var t = Fold(text);
        return t.Contains("grimorio") && (t.Contains("quem escreveu") || t.Contains("quem fez") || t.Contains("quem criou") || t.Contains("autor"));
    }

    private static string Fold(string s) => new string(s.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD)
        .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray());

    public const string Legend =
        "Conta-se que este grimório não foi escrito por um só mago.\n\n" +
        "Nas noites de chamado aberto, um círculo de guardiões do suporte se reunia diante de telas azuladas. " +
        "Cada um deixava uma página: um feitiço de FetchXML, uma runa contra plugins rebeldes, um encantamento que fazia fluxos voltarem a correr.\n\n" +
        "Seus nomes ficaram selados nas cartas que agora se abrem diante de você.";

    /// <summary>Abre as cartas. Com <paramref name="spell"/>, antes escurece a janela e a runa azul brilha.</summary>
    public static void Reveal(bool spell = false)
    {
        var owner = Application.Current.MainWindow;
        if (!spell) { OpenCards(owner); return; }

        var glow = new DropShadowEffect { Color = AppTheme.Accent, ShadowDepth = 0, BlurRadius = 0, Opacity = 1 };
        var scale = new ScaleTransform(.6, .6);
        var rune = new TextBlock
        {
            Text = "ᚷ", FontFamily = new FontFamily("Segoe UI Symbol"), FontSize = 150,
            Foreground = AppTheme.Brush(AppTheme.Accent), HorizontalAlignment = HorizontalAlignment.Center,
            Effect = glow, RenderTransform = scale, RenderTransformOrigin = new Point(.5, .5),
        };
        var words = new TextBlock
        {
            Text = "o livro desperta…", FontSize = 18, FontStyle = FontStyles.Italic, Margin = new Thickness(0, 18, 0, 0),
            Foreground = AppTheme.Brush(AppTheme.Text), HorizontalAlignment = HorizontalAlignment.Center,
        };
        var overlay = new Window
        {
            Owner = owner, WindowStyle = WindowStyle.None, AllowsTransparency = true, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, Opacity = 0, Background = new SolidColorBrush(Color.FromArgb(0xEE, 0x10, 0x10, 0x0F)),
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = owner.Left, Top = owner.Top, Width = owner.ActualWidth, Height = owner.ActualHeight,
            Content = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { rune, words } },
        };
        if (owner.WindowState == WindowState.Maximized) overlay.WindowState = WindowState.Maximized;
        overlay.Show();

        var ease = new SineEase();
        overlay.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(500)));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(1100)) { EasingFunction = ease });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(1100)) { EasingFunction = ease });
        var pulse = new DoubleAnimation(10, 70, TimeSpan.FromMilliseconds(650)) { AutoReverse = true, RepeatBehavior = new RepeatBehavior(2) };
        pulse.Completed += (_, _) =>
        {
            OpenCards(owner);
            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(400));
            fade.Completed += (_, _) => overlay.Close();
            overlay.BeginAnimation(UIElement.OpacityProperty, fade);
        };
        glow.BeginAnimation(DropShadowEffect.BlurRadiusProperty, pulse);
    }

    private static void OpenCards(Window owner)
    {
        var json = Path.Combine(AppContext.BaseDirectory, "Suporte", "membros.json");
        new SupportCardsWindow(json) { Owner = owner }.Show();
    }
}
