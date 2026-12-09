// =============================================================================
//  SlaViewModel.cs — Ferramenta "SLA": escolhe um SLA e lista seus itens
// =============================================================================

using ClosedXML.Excel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using D365Assistant.Core.Models.Config;
using D365Assistant.Core.Services.Tools;
using Serilog;
using System.Collections.ObjectModel;

namespace D365Assistant.ViewModels;

public partial class SlaViewModel : ObservableObject
{
    private readonly SlaService _service;

    [ObservableProperty] private string _environmentUrl = "";
    [ObservableProperty] private SlaSummary? _selectedSla;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusText = "Informe o ambiente e clique em Carregar SLAs.";

    public ObservableCollection<SlaSummary> Slas { get; } = [];
    public ObservableCollection<SlaItemInfo> Items { get; } = [];

    public SlaViewModel(SlaService service, AppSettings cfg)
    {
        _service = service;
        _environmentUrl = cfg.Dataverse.IsConfigured ? cfg.Dataverse.Url.TrimEnd('/') : "";
    }

    // Ambiente de onde vieram os SLAs listados: os itens são lidos dele,
    // mesmo que a URL na tela seja editada depois.
    private string _slaEnvironment = "";
    private CancellationTokenSource? _itemsCts;

    [RelayCommand]
    public async Task LoadSlasAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        _itemsCts?.Cancel();
        StatusText = "Carregando SLAs...";
        Slas.Clear();
        Items.Clear();
        try
        {
            var env = EnvironmentUrl;
            var slas = await Task.Run(() => _service.ListSlasAsync(env));
            _slaEnvironment = env;
            foreach (var s in slas) Slas.Add(s);
            StatusText = slas.Count == 0 ? "Nenhum SLA neste ambiente." : $"{slas.Count} SLA(s). Escolha um para ver os itens.";
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[Sla] Falha ao listar SLAs");
            StatusText = $"✗ {ex.Message}";
        }
        finally { IsBusy = false; }
    }

    // Escolher o SLA já carrega os itens; uma troca no meio cancela a carga anterior.
    partial void OnSelectedSlaChanged(SlaSummary? value)
    {
        if (value is not null) _ = LoadItemsAsync(value);
    }

    private async Task LoadItemsAsync(SlaSummary sla)
    {
        _itemsCts?.Cancel();
        var cts = _itemsCts = new CancellationTokenSource();
        StatusText = $"Carregando itens de \"{sla.Name}\"...";
        Items.Clear();
        try
        {
            var env = _slaEnvironment;
            var items = await Task.Run(() => _service.GetItemsAsync(env, sla.Id, cts.Token), cts.Token);
            if (cts.IsCancellationRequested) return;
            foreach (var i in items) Items.Add(i);
            StatusText = $"{items.Count} item(ns) em \"{sla.Name}\".";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (cts.IsCancellationRequested) return;
            Log.Warning(ex, "[Sla] Falha ao carregar itens");
            StatusText = $"✗ {ex.Message}";
        }
    }

    public void ExportTo(string path)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Itens de SLA");
        string[] headers = ["Seq", "Item", "Aviso", "Falha", "Aplicável quando", "Sucesso quando",
                            "KPI", "Horário comercial", "Pausa", "Ação ao finalizar"];
        for (var c = 0; c < headers.Length; c++) ws.Cell(1, c + 1).Value = headers[c];
        var row = 2;
        foreach (var i in Items)
        {
            ws.Cell(row, 1).Value = i.Sequence;
            ws.Cell(row, 2).Value = i.Name;
            ws.Cell(row, 3).Value = i.Warn;
            ws.Cell(row, 4).Value = i.Failure;
            ws.Cell(row, 5).Value = i.ApplicableWhen;
            ws.Cell(row, 6).Value = i.SuccessWhen;
            ws.Cell(row, 7).Value = i.Kpi;
            ws.Cell(row, 8).Value = i.BusinessHours;
            ws.Cell(row, 9).Value = i.Pause;
            ws.Cell(row, 10).Value = i.Action;
            row++;
        }
        ws.Row(1).Style.Font.Bold = true;
        ws.Columns().AdjustToContents(1, 60);
        wb.SaveAs(path);
        StatusText = $"✓ Exportado: {path}";
    }
}
