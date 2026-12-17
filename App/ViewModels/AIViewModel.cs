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
    private readonly AiService _ai;
    private readonly StorageService _storage;

    [ObservableProperty] private string _ticketInput = "";
    [ObservableProperty] private bool _isAnalyzing = false;
    [ObservableProperty] private string _analysisMarkdown = "";
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private string _statusColor = "#A6A49C";
    [ObservableProperty] private string? _suggestedResponse;

    public AIViewModel(AiService ai, StorageService storage)
    {
        _ai = ai;
        _storage = storage;
        RefreshConnection();
    }

    /// <summary>Mostra qual IA está em uso, sem apagar o resultado de uma análise.</summary>
    public void RefreshConnection()
    {
        if (IsAnalyzing || AnalysisMarkdown.Length > 0) return;
        StatusText = _ai.IsConnected ? $"Usando {_ai.Label}" : "Nenhuma IA conectada. Escolha uma em Configurações > Inteligência artificial.";
        StatusColor = _ai.IsConnected ? "#3FB950" : "#D29922";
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
        StatusText = $"Analisando {ticket} com {_ai.Label}...";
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

            var result = await _ai.AnalyzeAsync(inc);

            if (!result.AiAvailable || result.Error is not null)
            {
                StatusText = result.Error ?? result.ProblemSummary ?? "IA indisponível.";
                StatusColor = "#F85149";
                return;
            }

            AnalysisMarkdown = result.ToMarkdown();
            SuggestedResponse = result.SuggestedResponse;
            StatusText = $"Análise concluída | Urgência: {result.UrgencyLevel} ({result.UrgencyScore}/100)";
            StatusColor = "#3FB950";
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

