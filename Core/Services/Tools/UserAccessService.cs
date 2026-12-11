// =============================================================================
//  UserAccessService.cs — Roles (diretas e herdadas das equipes), equipes e
//  unidade de negócio de um ou dois usuários, com comparação lado a lado (port
//  de getUserInfo do Analisador de fluxos). Usuário por GUID ou e-mail/UPN.
// =============================================================================

using System.Net.Http;
using System.Text.Json;
using static D365Assistant.Core.Services.Tools.DataverseReader;

namespace D365Assistant.Core.Services.Tools;

public sealed record UserAccess(Guid Id, string FullName, string DomainName,
    IReadOnlyList<string> Roles, IReadOnlyList<string> Teams,
    string BusinessUnit = "", IReadOnlyList<string>? TeamRoles = null);

/// <summary>Uma linha da comparação. InA/InB dizem quem tem o item.</summary>
public sealed record AccessRow(string Kind, string Name, bool InA, bool InB)
{
    public string A => InA ? "✓" : "—";
    public string B => InB ? "✓" : "—";
    public string Status => (InA, InB) switch
    {
        (true, true) => "Ambos",
        (true, false) => "Só A",
        (false, true) => "Só B",
        _ => "",
    };
}

public sealed class UserAccessService(HttpClient http, IExternalAuthService auth)
{
    private readonly DataverseReader _reader = new(http, auth, "UserAccess");

    private const string Select = "$select=fullname,domainname,systemuserid,_businessunitid_value";

    public async Task<UserAccess> GetAsync(string environmentUrl, string user, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        user = user?.Trim() ?? "";
        if (user.Length == 0)
            throw new ArgumentException("Informe o usuário (GUID ou e-mail).");

        JsonElement found;
        if (Guid.TryParse(user, out var id))
        {
            using var doc = await _reader.GetJsonAsync(env, $"{api}/systemusers({id})?{Select}", ct);
            found = doc.RootElement.Clone();
        }
        else
        {
            // Aspas simples escapadas (padrão OData) e valor codificado na URL.
            // UPN e e-mail podem diferir (alias, convidado #EXT#): procura nos dois.
            var v = user.Replace("'", "''");
            var filter = Uri.EscapeDataString($"domainname eq '{v}' or internalemailaddress eq '{v}'");
            var list = await _reader.GetAllAsync(env, $"{api}/systemusers?{Select}&$filter={filter}", ct);
            if (list.Count == 0)
                throw new InvalidOperationException($"Usuário \"{user}\" não encontrado neste ambiente.");
            found = list[0];
        }

        var uid = Guid.TryParse(Str(found, "systemuserid"), out var parsed) ? parsed : id;
        // Coleções lidas à parte (com paginação): $expand pode vir truncado em usuários com muitos vínculos.
        var roles = await _reader.GetAllAsync(env, $"{api}/systemusers({uid})/systemuserroles_association?$select=name", ct);
        var teams = await _reader.GetAllAsync(env, $"{api}/systemusers({uid})/teammembership_association?$select=name,teamid", ct);
        // Roles herdadas: as das equipes de que o usuário é membro (uma chamada por equipe).
        var teamRoles = new List<JsonElement>();
        foreach (var t in teams)
            if (Guid.TryParse(Str(t, "teamid"), out var tid))
                teamRoles.AddRange(await _reader.GetAllAsync(env, $"{api}/teams({tid})/teamroles_association?$select=name", ct));

        return new UserAccess(
            uid,
            Str(found, "fullname") is { Length: > 0 } n ? n : "(sem nome)",
            Str(found, "domainname"),
            Names(roles),
            Names(teams),
            Formatted(found, "_businessunitid_value"),
            Names(teamRoles));
    }

    /// <summary>Junta BU, roles e equipes dos dois usuários; diferenças primeiro.</summary>
    public static List<AccessRow> Compare(UserAccess a, UserAccess? b)
    {
        IEnumerable<AccessRow> Rows(string kind, IReadOnlyList<string> la, IReadOnlyList<string> lb)
        {
            var setA = la.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var setB = lb.ToHashSet(StringComparer.OrdinalIgnoreCase);
            return setA.Union(setB, StringComparer.OrdinalIgnoreCase)
                .Select(name => new AccessRow(kind, name, setA.Contains(name), setB.Contains(name)));
        }

        var roles = Rows("Role", a.Roles, b?.Roles ?? []);
        var teams = Rows("Equipe", a.Teams, b?.Teams ?? []);
        var teamRoles = Rows("Role via equipe", a.TeamRoles ?? [], b?.TeamRoles ?? []);
        string[] Bu(UserAccess? u) => u is { BusinessUnit.Length: > 0 } ? [u.BusinessUnit] : [];
        var bu = Rows("BU", Bu(a), Bu(b));
        return bu.Concat(roles).Concat(teamRoles).Concat(teams)
            .OrderBy(r => b is not null && r.InA && r.InB) // diferenças no topo
            .ThenBy(r => r.Kind)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static List<string> Names(IEnumerable<JsonElement> items) =>
        items.Select(x => Str(x, "name")).Where(s => s.Length > 0)
             .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}
