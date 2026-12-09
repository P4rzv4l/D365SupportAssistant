// =============================================================================
//  SupportMember.cs — membros do suporte do easter egg (Suporte/membros.json).
// =============================================================================

using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace D365Assistant.Core.Models;

public sealed class SupportMember
{
    [JsonPropertyName("nome")] public string Name { get; set; } = "";
    /// <summary>Caminho da foto relativo à pasta do JSON (ex.: fotos/ana.jpg). Vazio = iniciais.</summary>
    [JsonPropertyName("foto")] public string Photo { get; set; } = "";
    [JsonPropertyName("cargo")] public string Role { get; set; } = "";
    [JsonPropertyName("desde")] public string Since { get; set; } = "";
    [JsonPropertyName("elemento")] public string Element { get; set; } = "";
    [JsonPropertyName("cor")] public string Color { get; set; } = "#7AA2F7";
    [JsonPropertyName("nivel")] public int Level { get; set; } = 1;
    [JsonPropertyName("raridade")] public int Rarity { get; set; } = 1;
    [JsonPropertyName("habilidade")] public string Ability { get; set; } = "";
    [JsonPropertyName("frase")] public string Catchphrase { get; set; } = "";
    [JsonPropertyName("combustivel")] public string Fuel { get; set; } = "";
    [JsonPropertyName("paciencia")] public int Patience { get; set; }
    [JsonPropertyName("conhecimento")] public int Knowledge { get; set; }
    [JsonPropertyName("sla")] public int Sla { get; set; }

    [JsonIgnore] public string Initials =>
        string.Concat(Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(p => char.ToUpperInvariant(p[0])));

    [JsonIgnore] public string RarityName => Math.Clamp(Rarity, 1, 5) switch
    {
        1 => "Comum", 2 => "Incomum", 3 => "Rara", 4 => "Épica", _ => "Lendária",
    };

    public static List<SupportMember> Load(string jsonPath)
    {
        if (!File.Exists(jsonPath)) return [];
        var list = JsonSerializer.Deserialize<List<SupportMember>>(File.ReadAllText(jsonPath),
            new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) ?? [];
        var dir = Path.GetDirectoryName(Path.GetFullPath(jsonPath))!;
        foreach (var m in list)
        {
            m.Rarity = Math.Clamp(m.Rarity, 1, 5);
            m.Patience = Math.Clamp(m.Patience, 0, 100);
            m.Knowledge = Math.Clamp(m.Knowledge, 0, 100);
            m.Sla = Math.Clamp(m.Sla, 0, 100);
            m.Photo = string.IsNullOrWhiteSpace(m.Photo) ? "" : Path.Combine(dir, m.Photo);
        }
        return list.Where(m => !string.IsNullOrWhiteSpace(m.Name)).ToList();
    }
}
