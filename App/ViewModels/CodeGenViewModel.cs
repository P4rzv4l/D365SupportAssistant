// =============================================================================
//  CodeGenViewModel.cs — Ferramenta "Gerar código" (early-bound C# e TypeScript)
// =============================================================================

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using D365Assistant.Core.Models.Config;
using D365Assistant.Core.Services.Tools;
using Serilog;

namespace D365Assistant.ViewModels;

public partial class CodeGenViewModel : ObservableObject
{
    private readonly CodeGenService _service;
    private CancellationTokenSource? _cts;
    private List<TableMetadata> _tables = [];

    [ObservableProperty] private string _environmentUrl = "";
    [ObservableProperty] private string _tableNames = "";
    [ObservableProperty] private string _namespace = "Dataverse.Model";
    [ObservableProperty] private bool _typeScript;
    [ObservableProperty] private string _output = "";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusText = "Informe as tabelas pelo nome lógico, separadas por vírgula (ex.: account, contact).";

    public CodeGenViewModel(CodeGenService service, AppSettings cfg)
    {
        _service = service;
        _environmentUrl = cfg.Dataverse.IsConfigured ? cfg.Dataverse.Url.TrimEnd('/') : "";
    }

    // Trocar a linguagem ou o namespace regera com os metadados já lidos.
    partial void OnTypeScriptChanged(bool value) => Render();
    partial void OnNamespaceChanged(string value) => Render();

    private void Render() => Output = _tables.Count == 0 ? "" :
        TypeScript ? CodeGenService.TypeScript(_tables) : CodeGenService.CSharp(_tables, Namespace);

    [RelayCommand]
    public async Task GenerateAsync()
    {
        if (IsBusy) return;
        var names = TableNames.Split(new[] { ',', ';', ' ', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                              .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (names.Count == 0) { StatusText = "Informe ao menos uma tabela."; return; }

        _cts = new CancellationTokenSource();
        IsBusy = true;
        try
        {
            var (env, token) = (EnvironmentUrl, _cts.Token);
            var tables = new List<TableMetadata>();
            foreach (var n in names)
            {
                StatusText = $"Lendo metadados de {n}...";
                tables.Add(await Task.Run(() => _service.GetTableAsync(env, n, token), token));
            }
            _tables = tables;
            Render();
            StatusText = $"✓ {tables.Count} tabela(s), {tables.Sum(t => t.Columns.Count)} coluna(s).";
        }
        catch (OperationCanceledException) { StatusText = "Cancelado."; }
        catch (Exception ex)
        {
            Log.Warning(ex, "[CodeGen] Falha");
            StatusText = $"✗ {ex.Message}";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    public void Cancel() => _cts?.Cancel();

    public string FileName => TypeScript ? "dataverse.d.ts" : "Model.cs";
}
