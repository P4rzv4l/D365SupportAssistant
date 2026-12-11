// =============================================================================
//  QuickCharts.cs — Gráficos rápidos: agrega o resultado de um FetchXML
//  (contagem, soma ou média por uma coluna) e guarda os gráficos fixados no
//  dashboard local (DataDir/graficos.json, fora do git).
// =============================================================================

using System.Globalization;
using System.IO;
using System.Text.Json;

namespace D365Assistant.Core.Services.Tools;

public enum ChartMeasure { Count, Sum, Average }

public sealed record ChartPoint(string Label, double Value);

/// <summary>Um gráfico fixado no dashboard: a consulta e como agregar.</summary>
public sealed record ChartSpec(string Title, string Env, string FetchXml, string Group, string? Value, ChartMeasure Measure, bool ByValue = true);

public static class QuickCharts
{
    public const int MaxBars = 12;
    private const string Fv = "@OData.Community.Display.V1.FormattedValue";
    private static string FilePath => Path.Combine(Settings.AppPaths.DataDir, "graficos.json");

    /// <summary>
    /// Agrupa os registros pela coluna (rótulo formatado: nome do lookup, texto da opção)
    /// e mede cada grupo. byValue: maior primeiro e o resto em "Outros"; senão, na ordem da consulta.
    /// </summary>
    public static List<ChartPoint> Aggregate(IEnumerable<JsonElement> records, string group, string? value, ChartMeasure measure,
                                             bool byValue = true, int max = MaxBars)
    {
        var groups = new Dictionary<string, (double Sum, int N)>();
        var order = new List<string>();
        foreach (var r in records)
        {
            var label = Label(r, group);
            double v = 1;
            if (measure != ChartMeasure.Count)
            {
                if (value is null || Number(r, value) is not { } n) continue;
                v = n;
            }
            if (!groups.TryGetValue(label, out var g)) order.Add(label);
            groups[label] = (g.Sum + v, g.N + 1);
        }

        var points = order.Select(l => new ChartPoint(l, measure == ChartMeasure.Average ? groups[l].Sum / groups[l].N : groups[l].Sum)).ToList();
        if (!byValue) return points.Take(max).ToList();
        points = points.OrderByDescending(p => p.Value).ToList();
        if (points.Count <= max) return points;
        // média de "Outros" não faz sentido somando: corta sem o resto
        if (measure == ChartMeasure.Average) return points.Take(max).ToList();
        return [.. points.Take(max - 1), new ChartPoint($"Outros ({points.Count - max + 1})", points.Skip(max - 1).Sum(p => p.Value))];
    }

    /// <summary>Coluna como aparece na tabela ("parentcustomerid") ou como vem da API ("_parentcustomerid_value").</summary>
    private static JsonElement? Prop(JsonElement r, string col) =>
        r.TryGetProperty(col, out var v) ? v : r.TryGetProperty($"_{col}_value", out var l) ? l : null;

    private static string Label(JsonElement r, string col)
    {
        var name = r.TryGetProperty(col, out _) ? col : $"_{col}_value";
        if (r.TryGetProperty(name + Fv, out var f) && f.GetString() is { Length: > 0 } s) return s;
        return Prop(r, col) switch
        {
            { ValueKind: JsonValueKind.String } v when v.GetString() is { Length: > 0 } t => t,
            { ValueKind: JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False } v => v.GetRawText(),
            _ => "(vazio)",
        };
    }

    private static double? Number(JsonElement r, string col) => Prop(r, col) switch
    {
        { ValueKind: JsonValueKind.Number } v => v.GetDouble(),
        { ValueKind: JsonValueKind.String } v when double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => d,
        _ => null,
    };

    // ── Dashboard local ───────────────────────────────────────────────────────

    public static List<ChartSpec> LoadDashboard()
    {
        if (!File.Exists(FilePath)) return [];
        try { return JsonSerializer.Deserialize<List<ChartSpec>>(File.ReadAllText(FilePath)) ?? []; }
        catch (JsonException) { return []; }
    }

    public static void SaveDashboard(List<ChartSpec> charts)
    {
        Directory.CreateDirectory(Settings.AppPaths.DataDir);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(charts));
    }
}
