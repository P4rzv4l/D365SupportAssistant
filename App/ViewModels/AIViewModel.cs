// =============================================================================
//  AIViewModel.cs
// =============================================================================

using ClosedXML.Excel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using D365Assistant.Core.Models.Alerts;
using D365Assistant.Core.Models.Config;
using D365Assistant.Core.Models.Incident;
using D365Assistant.Core.Models.Time;
using D365Assistant.Core.Services;
using D365Assistant.Core.Services.Settings;
using System.Collections.ObjectModel;

namespace D365Assistant.ViewModels;


public partial class AIViewModel : ObservableObject
{
    private readonly GeminiService _gemini;
    private readonly StorageService _storage;

    [ObservableProperty] private string _ticketInput = "";
    [ObservableProperty] private bool _isAnalyzing = false;
    [ObservableProperty] private string _analysisMarkdown = "";
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private string _statusColor = "#8B949E";
    [ObservableProperty] private bool _geminiEnabled;
    [ObservableProperty] private string? _suggestedResponse;

    public AIViewModel(GeminiService gemini, StorageService storage, AiConfig aiCfg)
    {
        _gemini = gemini;
        _storage = storage;
        GeminiEnabled = aiCfg.Enabled;
        StatusText = aiCfg.Enabled ? "Gemini habilitado" : "IA desabilitada — configure AI.Enabled no appsettings.json";
        StatusColor = aiCfg.Enabled ? "#3FB950" : "#F85149";
    }

    [RelayCommand]
    public async Task AnalyzeAsync()
    {
        var ticket = TicketInput.Trim();
        if (string.IsNullOrEmpty(ticket)) return;

        var snap = _storage.GetSnapshot(ticket);
        if (snap == null)
        {
            StatusText = $"Chamado {ticket} não encontrado no banco local.";
            StatusColor = "#F85149";
            return;
        }

        IsAnalyzing = true;
        StatusText = $"Analisando {ticket} com Gemini...";
        StatusColor = "#D29922";
        AnalysisMarkdown = "";
        SuggestedResponse = null;

        try
        {
            // Cria Incident mínimo a partir do snapshot
            var inc = new Incident
            {
                IncidentId = snap.IncidentId,
                TicketNumber = snap.TicketNumber,
                Title = snap.Title,
                StateCode = snap.StateCode,
                StatusCode = snap.StatusCode,
                PriorityCode = snap.PriorityCode,
                ModifiedOn = snap.ModifiedOn,
                CreatedOn = snap.FirstSeenAt,
                BzpNomeCliente = snap.BzpNomeCliente,
            };

            var result = await _gemini.AnalyzeAsync(inc);

            AnalysisMarkdown = result.ToMarkdown();
            SuggestedResponse = result.SuggestedResponse;
            StatusText = result.Error != null
                ? $"Erro: {result.Error}"
                : $"Análise concluída | Urgência: {result.UrgencyLevel} ({result.UrgencyScore}/100)";
            StatusColor = result.Error != null ? "#F85149" : "#3FB950";
        }
        catch (Exception ex)
        {
            StatusText = $"Erro: {ex.Message}";
            StatusColor = "#F85149";
        }
        finally
        {
            IsAnalyzing = false;
        }
    }

    [RelayCommand]
    public void CopyResponse()
    {
        if (!string.IsNullOrEmpty(SuggestedResponse))
            System.Windows.Clipboard.SetText(SuggestedResponse);
    }
}

