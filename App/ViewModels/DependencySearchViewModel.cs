// =============================================================================
//  DependencySearchViewModel.cs — Aba "Busca de dependências" em Ferramentas
// =============================================================================

using ClosedXML.Excel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using D365Assistant.Core.Models.Config;
using D365Assistant.Core.Services.Tools;
using Serilog;
using System.Collections.ObjectModel;

namespace D365Assistant.ViewModels;

public partial class DependencySearchViewModel : ObservableObject
{
    private readonly DependencySearchService _service;
    private CancellationTokenSource? _cts;

    [ObservableProperty] private string _environmentUrl = "";
    [ObservableProperty] private string _searchTerm = "";
    [ObservableProperty] private bool _inFields = true;
    [ObservableProperty] private bool _inWebResources = true;
    [ObservableProperty] private bool _inForms = true;
    [ObservableProperty] private bool _inViews = true;
    [ObservableProperty] private bool _inWorkflows = true;
    [ObservableProperty] private bool _inPluginSteps = true;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusText = "Informe o ambiente e o termo (nome de campo, tabela, texto...).";

    public ObservableCollection<DependencyHit> Results { get; } = [];

    public DependencySearchViewModel(DependencySearchService service, AppSettings cfg)
    {
        _service = service;
        _environmentUrl = cfg.Dataverse.IsConfigured ? cfg.Dataverse.Url.TrimEnd('/') : "";
    }

    private DependencyScope SelectedScopes =>
        (InFields ? DependencyScope.Fields : 0) |
        (InWebResources ? DependencyScope.WebResources : 0) |
        (InForms ? DependencyScope.Forms : 0) |
        (InViews ? DependencyScope.Views : 0) |
        (InWorkflows ? DependencyScope.Workflows : 0) |
        (InPluginSteps ? DependencyScope.PluginSteps : 0);

    [RelayCommand]
    public async Task SearchAsync()
    {
        if (IsBusy) return;
        if (SelectedScopes == DependencyScope.None)
        {
            StatusText = "Marque ao menos um lugar para procurar.";
            return;
        }

        _cts = new CancellationTokenSource();
        IsBusy = true;
        Results.Clear();
        try
        {
            var progress = new Progress<string>(msg => StatusText = msg);
            // Fora da UI thread: parse de metadados/XAML grandes travaria a tela.
            // O Progress foi criado na UI thread, então as mensagens voltam para ela.
            var (env, term, scopes, token) = (EnvironmentUrl, SearchTerm, SelectedScopes, _cts.Token);
            var hits = await Task.Run(() => _service.SearchAsync(env, term, scopes, progress, token), token);
            foreach (var h in hits.OrderBy(h => h.Kind).ThenBy(h => h.Name))
                Results.Add(h);
            StatusText = hits.Count == 0
                ? $"Nenhuma ocorrência de \"{SearchTerm.Trim()}\"."
                : $"{hits.Count} ocorrência(s) de \"{SearchTerm.Trim()}\".";
        }
        catch (OperationCanceledException)
        {
            StatusText = "Busca cancelada.";
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[DependencySearch] Falha na busca");
            StatusText = $"✗ {ex.Message}";
        }
        finally
        {
            IsBusy = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    [RelayCommand]
    public void Cancel() => _cts?.Cancel();

    /// <summary>Exporta os resultados para .xlsx no caminho escolhido pela View.</summary>
    public void ExportTo(string path)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Ocorrências");
        ws.Cell(1, 1).Value = "Tipo";
        ws.Cell(1, 2).Value = "Nome";
        ws.Cell(1, 3).Value = "Tabela";
        ws.Cell(1, 4).Value = "Trecho";
        var row = 2;
        foreach (var h in Results)
        {
            ws.Cell(row, 1).Value = h.Kind;
            ws.Cell(row, 2).Value = h.Name;
            ws.Cell(row, 3).Value = h.Entity;
            ws.Cell(row, 4).Value = h.Snippet;
            row++;
        }
        ws.Row(1).Style.Font.Bold = true;
        ws.Columns(1, 3).AdjustToContents();
        ws.Column(4).Width = 100;
        wb.SaveAs(path);
        StatusText = $"✓ Exportado: {path}";
    }
}
