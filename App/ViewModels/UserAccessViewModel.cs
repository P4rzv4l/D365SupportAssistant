// =============================================================================
//  UserAccessViewModel.cs — Ferramenta "Comparar permissões"
// =============================================================================

using ClosedXML.Excel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using D365Assistant.Core.Models.Config;
using D365Assistant.Core.Services.Tools;
using Serilog;
using System.Collections.ObjectModel;

namespace D365Assistant.ViewModels;

public partial class UserAccessViewModel : ObservableObject
{
    private readonly UserAccessService _service;

    [ObservableProperty] private string _environmentUrl = "";
    [ObservableProperty] private string _userA = "";
    [ObservableProperty] private string _userB = "";
    [ObservableProperty] private string _headerA = "A";
    [ObservableProperty] private string _headerB = "B";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusText = "Informe um usuário (ou dois, para comparar) por GUID ou e-mail.";

    public ObservableCollection<AccessRow> Rows { get; } = [];

    public UserAccessViewModel(UserAccessService service, AppSettings cfg)
    {
        _service = service;
        _environmentUrl = cfg.Dataverse.IsConfigured ? cfg.Dataverse.Url.TrimEnd('/') : "";
    }

    [RelayCommand]
    public async Task CompareAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        Rows.Clear();
        HeaderA = "A";
        HeaderB = "B";
        StatusText = "Buscando usuário(s)...";
        try
        {
            var (env, a, b) = (EnvironmentUrl, UserA, UserB);
            var userA = await Task.Run(() => _service.GetAsync(env, a));
            var userB = string.IsNullOrWhiteSpace(b) ? null : await Task.Run(() => _service.GetAsync(env, b));

            HeaderA = userA.FullName;
            HeaderB = userB?.FullName ?? "—";
            foreach (var r in UserAccessService.Compare(userA, userB)) Rows.Add(r);

            StatusText = userB is null
                ? $"{userA.FullName} ({userA.BusinessUnit}): {userA.Roles.Count} role(s) direta(s), {userA.TeamRoles?.Count ?? 0} via equipe, {userA.Teams.Count} equipe(s)."
                : $"{Rows.Count(r => r.InA != r.InB)} diferença(s) entre {userA.FullName} e {userB.FullName}.";
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[UserAccess] Falha");
            StatusText = $"✗ {ex.Message}";
        }
        finally { IsBusy = false; }
    }

    public void ExportTo(string path)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Acessos");
        ws.Cell(1, 1).Value = "Tipo";
        ws.Cell(1, 2).Value = "Nome";
        ws.Cell(1, 3).Value = HeaderA;
        ws.Cell(1, 4).Value = HeaderB;
        ws.Cell(1, 5).Value = "Situação";
        var row = 2;
        foreach (var r in Rows)
        {
            ws.Cell(row, 1).Value = r.Kind;
            ws.Cell(row, 2).Value = r.Name;
            ws.Cell(row, 3).Value = r.InA ? "Sim" : "Não";
            ws.Cell(row, 4).Value = r.InB ? "Sim" : "Não";
            ws.Cell(row, 5).Value = r.Status;
            row++;
        }
        ws.Row(1).Style.Font.Bold = true;
        ws.Columns().AdjustToContents();
        wb.SaveAs(path);
        StatusText = $"✓ Exportado: {path}";
    }
}
