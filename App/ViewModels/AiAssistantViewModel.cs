// =============================================================================
//  AiAssistantViewModel.cs — Ferramenta "Assistente de IA": explica FetchXML,
//  erro de plugin, fluxo ou qualquer trecho técnico com o Gemini.
// =============================================================================

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using D365Assistant.Core.Services;
using Serilog;

namespace D365Assistant.ViewModels;

public partial class AiAssistantViewModel(GeminiService gemini) : ObservableObject
{
    public static readonly string[] Kinds = ["FetchXML", "Erro de plugin", "Fluxo (Power Automate)", "Outro"];

    private CancellationTokenSource? _cts;

    [ObservableProperty] private int _kindIndex;
    [ObservableProperty] private string _input = "";
    [ObservableProperty] private string _output = "";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusText = "Cole o FetchXML, o erro (trace do plugin) ou a definição do fluxo e clique em Explicar.";

    [RelayCommand]
    public async Task ExplainAsync()
    {
        if (IsBusy) return;
        if (D365Assistant.Views.EasterEgg.Grimoire.IsAuthorQuestion(Input))
        {
            Output = D365Assistant.Views.EasterEgg.Grimoire.Legend;
            StatusText = "✨ O grimório respondeu.";
            IsBusy = true;
            await Task.Delay(2500); // tempo de ler a lenda antes das cartas
            IsBusy = false;
            D365Assistant.Views.EasterEgg.Grimoire.Reveal(spell: true);
            return;
        }
        _cts = new CancellationTokenSource();
        IsBusy = true;
        StatusText = "Perguntando ao Gemini...";
        try
        {
            Output = await gemini.ExplainAsync(Kinds[KindIndex], Input, _cts.Token);
            StatusText = "✓ Pronto.";
        }
        catch (OperationCanceledException) { StatusText = _cts.IsCancellationRequested ? "Cancelado." : "✗ O Gemini não respondeu em 60 s."; }
        catch (Exception ex)
        {
            Log.Warning(ex, "[AiAssistant] Falha");
            StatusText = $"✗ {ex.Message}";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    public void Cancel() => _cts?.Cancel();
}
