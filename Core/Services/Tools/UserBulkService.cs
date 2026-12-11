// =============================================================================
//  UserBulkService.cs — Gestão de usuários em lote: atribuir/remover role,
//  adicionar/remover de equipe, mudar a BU e desativar/reativar.
//  Role é por BU no Dataverse: a role é achada pelo nome na BU de cada usuário.
//  Ao mudar a BU o Dataverse tira as roles; elas são reaplicadas pelo nome.
// =============================================================================

using System.Net.Http;
using System.Text.Json;
using static D365Assistant.Core.Services.Tools.DataverseReader;

namespace D365Assistant.Core.Services.Tools;

public sealed record BulkUser(Guid Id, string FullName, string DomainName, Guid BusinessUnitId, string BusinessUnit, bool IsDisabled)
{
    public string State => IsDisabled ? "Desativado" : "Ativo";
}

public sealed record NamedItem(Guid Id, string Name, Guid BusinessUnitId)
{
    public override string ToString() => Name;
}

public sealed class UserBulkService(HttpClient http, IExternalAuthService auth)
{
    private readonly DataverseReader _reader = new(http, auth, "UserBulk");

    public async Task<List<BulkUser>> ListUsersAsync(string environmentUrl, string search, bool includeDisabled, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        // accessmode 4 = não interativo (inclui usuários de aplicação), fora da lista
        var filters = new List<string> { "accessmode ne 4", "applicationid eq null" };
        if (!includeDisabled) filters.Add("isdisabled eq false");
        if (search.Trim() is { Length: > 0 } s)
        {
            var v = s.Replace("'", "''");
            filters.Add($"(contains(fullname,'{v}') or contains(domainname,'{v}'))");
        }
        var rows = await _reader.GetAllAsync(env,
            $"{api}/systemusers?$select=fullname,domainname,isdisabled,_businessunitid_value&$filter={Uri.EscapeDataString(string.Join(" and ", filters))}&$orderby=fullname", ct);
        return rows.Select(r => new BulkUser(Guid.Parse(Str(r, "systemuserid")), Str(r, "fullname"), Str(r, "domainname"),
            Guid.TryParse(Str(r, "_businessunitid_value"), out var bu) ? bu : Guid.Empty, Formatted(r, "_businessunitid_value"), Bool(r, "isdisabled"))).ToList();
    }

    /// <summary>Todas as roles de todas as BUs (a lista da tela mostra os nomes distintos).</summary>
    public async Task<List<NamedItem>> ListRolesAsync(string environmentUrl, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        return Items(await _reader.GetAllAsync(env, $"{api}/roles?$select=name,_businessunitid_value&$orderby=name", ct), "roleid");
    }

    /// <summary>Equipes de proprietário e de acesso (as de grupo do Entra e as padrão da BU não aceitam membros à mão).</summary>
    public async Task<List<NamedItem>> ListTeamsAsync(string environmentUrl, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        var filter = Uri.EscapeDataString("isdefault eq false and (teamtype eq 0 or teamtype eq 1)");
        return Items(await _reader.GetAllAsync(env, $"{api}/teams?$select=name,_businessunitid_value&$filter={filter}&$orderby=name", ct), "teamid");
    }

    public async Task<List<NamedItem>> ListBusinessUnitsAsync(string environmentUrl, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        return (await _reader.GetAllAsync(env, $"{api}/businessunits?$select=name&$filter=isdisabled eq false&$orderby=name", ct))
            .Select(r => new NamedItem(Guid.Parse(Str(r, "businessunitid")), Str(r, "name"), Guid.Empty)).ToList();
    }

    private static List<NamedItem> Items(IEnumerable<JsonElement> rows, string idProp) =>
        rows.Select(r => new NamedItem(Guid.Parse(Str(r, idProp)), Str(r, "name"),
            Guid.TryParse(Str(r, "_businessunitid_value"), out var bu) ? bu : Guid.Empty)).ToList();

    /// <summary>A role com esse nome na BU do usuário (cada BU tem sua cópia da role).</summary>
    public static NamedItem? RoleFor(IEnumerable<NamedItem> roles, string name, Guid businessUnitId) =>
        roles.FirstOrDefault(r => r.BusinessUnitId == businessUnitId && r.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    private async Task<List<NamedItem>> UserRolesAsync(string env, string api, Guid userId, CancellationToken ct) =>
        Items(await _reader.GetAllAsync(env, $"{api}/systemusers({userId})/systemuserroles_association?$select=name,_businessunitid_value", ct), "roleid");

    public async Task AssignRoleAsync(string environmentUrl, BulkUser u, string roleName, IReadOnlyList<NamedItem> roles, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        var role = RoleFor(roles, roleName, u.BusinessUnitId)
            ?? throw new InvalidOperationException($"a role \"{roleName}\" não existe na BU {u.BusinessUnit}");
        if ((await UserRolesAsync(env, api, u.Id, ct)).Any(r => r.Id == role.Id)) return; // já tem
        await _reader.SendJsonAsync(env, HttpMethod.Post, $"{api}/systemusers({u.Id})/systemuserroles_association/$ref",
            JsonSerializer.Serialize(new Dictionary<string, string> { ["@odata.id"] = $"{api}/roles({role.Id})" }), ct);
    }

    /// <summary>Tira a role pelo nome; roleName null tira todas.</summary>
    public async Task RemoveRoleAsync(string environmentUrl, BulkUser u, string? roleName, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        foreach (var r in await UserRolesAsync(env, api, u.Id, ct))
            if (roleName is null || r.Name.Equals(roleName, StringComparison.OrdinalIgnoreCase))
                await _reader.SendJsonAsync(env, HttpMethod.Delete, $"{api}/systemusers({u.Id})/systemuserroles_association({r.Id})/$ref", null, ct);
    }

    public async Task AddToTeamAsync(string environmentUrl, BulkUser u, Guid teamId, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        if (await IsMemberAsync(env, api, u.Id, teamId, ct)) return;
        await _reader.SendJsonAsync(env, HttpMethod.Post, $"{api}/teams({teamId})/teammembership_association/$ref",
            JsonSerializer.Serialize(new Dictionary<string, string> { ["@odata.id"] = $"{api}/systemusers({u.Id})" }), ct);
    }

    public async Task RemoveFromTeamAsync(string environmentUrl, BulkUser u, Guid teamId, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        if (!await IsMemberAsync(env, api, u.Id, teamId, ct)) return;
        await _reader.SendJsonAsync(env, HttpMethod.Delete, $"{api}/teams({teamId})/teammembership_association({u.Id})/$ref", null, ct);
    }

    private async Task<bool> IsMemberAsync(string env, string api, Guid userId, Guid teamId, CancellationToken ct) =>
        (await _reader.GetAllAsync(env, $"{api}/teams({teamId})/teammembership_association?$select=systemuserid&$filter=systemuserid eq {userId}", ct)).Count > 0;

    /// <summary>Muda a BU e reaplica as roles que o usuário tinha (pelo nome, na BU nova). Devolve as que não existem lá.</summary>
    public async Task<List<string>> MoveToBusinessUnitAsync(string environmentUrl, BulkUser u, Guid businessUnitId,
        IReadOnlyList<NamedItem> roles, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        if (u.BusinessUnitId == businessUnitId) return [];
        var before = (await UserRolesAsync(env, api, u.Id, ct)).Select(r => r.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        await _reader.SendJsonAsync(env, HttpMethod.Patch, $"{api}/systemusers({u.Id})",
            JsonSerializer.Serialize(new Dictionary<string, string> { ["businessunitid@odata.bind"] = $"/businessunits({businessUnitId})" }), ct);
        var moved = u with { BusinessUnitId = businessUnitId };
        var missing = new List<string>();
        foreach (var name in before)
        {
            if (RoleFor(roles, name, businessUnitId) is null) { missing.Add(name); continue; }
            await AssignRoleAsync(environmentUrl, moved, name, roles, ct);
        }
        return missing;
    }

    /// <summary>
    /// isdisabled. Usuário sincronizado com o Entra ID pode recusar: aí o caminho é
    /// bloquear no Entra ou tirar as roles (botão "Tirar todas as roles").
    /// </summary>
    public async Task SetDisabledAsync(string environmentUrl, BulkUser u, bool disabled, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        await _reader.SendJsonAsync(env, HttpMethod.Patch, $"{api}/systemusers({u.Id})", $"{{\"isdisabled\":{(disabled ? "true" : "false")}}}", ct);
    }

    /// <summary>Roda a ação para cada usuário; um erro não para os outros. Devolve "nome: erro".</summary>
    public static async Task<List<string>> ForEachAsync(IReadOnlyList<BulkUser> users, Func<BulkUser, Task> action, IProgress<string>? progress = null)
    {
        var errors = new List<string>();
        for (var i = 0; i < users.Count; i++)
        {
            progress?.Report($"{i + 1} de {users.Count}: {users[i].FullName}");
            try { await action(users[i]); }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException) { errors.Add($"{users[i].FullName}: {ex.Message}"); }
        }
        return errors;
    }
}
