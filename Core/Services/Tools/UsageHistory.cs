// =============================================================================
//  UsageHistory.cs — Histórico de uso: registros, listas de tabela e consultas
//  FetchXML abertos recentemente, com favoritos por ambiente. Fica num JSON
//  local (DataDir/historico_uso.json), fora do git.
// =============================================================================

using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace D365Assistant.Core.Services.Tools;

/// <summary>Kind: Registro, Tabela ou Consulta. Target: URL (registro/tabela) ou o FetchXML.</summary>
public sealed record UsageEntry(string Kind, string Env, string Title, string Target, DateTime At, bool Favorite = false)
{
    public const string Record = "Registro", Table = "Tabela", Query = "Consulta";
    [JsonIgnore] public string Shown => (Favorite ? "★  " : "") + Title;
    [JsonIgnore] public string When => At.ToString("dd/MM HH:mm");

    public bool Same(UsageEntry o) => Kind == o.Kind && Target == o.Target
                                      && string.Equals(Env, o.Env, StringComparison.OrdinalIgnoreCase);
}

public static class UsageHistory
{
    /// <summary>Recentes guardados (favoritos não contam e nunca saem sozinhos).</summary>
    public const int MaxRecent = 100;

    private static readonly object Gate = new();
    private static string FilePath => Path.Combine(Settings.AppPaths.DataDir, "historico_uso.json");

    /// <summary>Disparado depois de qualquer mudança (as telas abertas se atualizam).</summary>
    public static event Action? Changed;

    public static List<UsageEntry> All()
    {
        lock (Gate)
        {
            if (!File.Exists(FilePath)) return [];
            try { return JsonSerializer.Deserialize<List<UsageEntry>>(File.ReadAllText(FilePath)) ?? []; }
            catch (JsonException) { return []; } // arquivo corrompido não derruba o app
        }
    }

    public static void Add(string kind, string env, string title, string target) =>
        Update(l => Touch(l, new UsageEntry(kind, env.TrimEnd('/'), title, target, DateTime.Now)));

    public static void SetFavorite(UsageEntry e, bool favorite) =>
        Update(l => Touch(l, e with { Favorite = favorite }, keepTime: true));

    public static void Remove(UsageEntry e) => Update(l => { l.RemoveAll(e.Same); return l; });

    public static void ClearRecent() => Update(l => { l.RemoveAll(x => !x.Favorite); return l; });

    /// <summary>
    /// Põe a entrada no topo (ou atualiza a mesma), mantendo a marca de favorito de antes,
    /// e corta os recentes além do limite.
    /// </summary>
    public static List<UsageEntry> Touch(List<UsageEntry> list, UsageEntry e, bool keepTime = false, int max = MaxRecent)
    {
        var old = list.FindIndex(e.Same);
        if (old >= 0)
        {
            var prev = list[old];
            list.RemoveAt(old);
            if (!keepTime) e = e with { Favorite = prev.Favorite };
        }
        list.Insert(keepTime && old >= 0 ? old : 0, e);
        var recent = 0;
        list.RemoveAll(x => !x.Favorite && ++recent > max);
        return list;
    }

    private static void Update(Func<List<UsageEntry>, List<UsageEntry>> change)
    {
        lock (Gate)
        {
            var list = change(All());
            Directory.CreateDirectory(Settings.AppPaths.DataDir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(list));
        }
        Changed?.Invoke();
    }
}
