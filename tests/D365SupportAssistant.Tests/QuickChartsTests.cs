using D365Assistant.Core.Services.Tools;
using System.Text.Json;

namespace D365SupportAssistant.Tests;

public class QuickChartsTests
{
    private static List<JsonElement> Recs(string json) => JsonDocument.Parse(json).RootElement.EnumerateArray().Select(e => e.Clone()).ToList();

    private const string Data = """
        [
          {"_ownerid_value":"g1","_ownerid_value@OData.Community.Display.V1.FormattedValue":"Ana","revenue":100},
          {"_ownerid_value":"g1","_ownerid_value@OData.Community.Display.V1.FormattedValue":"Ana","revenue":50},
          {"_ownerid_value":"g2","_ownerid_value@OData.Community.Display.V1.FormattedValue":"Bia","revenue":300},
          {"_ownerid_value":null,"revenue":null}
        ]
        """;

    [Fact]
    public void Count_UsesLookupLabelAndEmptyGroup()
    {
        var p = QuickCharts.Aggregate(Recs(Data), "ownerid", null, ChartMeasure.Count);
        Assert.Equal([new("Ana", 2), new("Bia", 1), new("(vazio)", 1)], p);
    }

    [Fact]
    public void SumAndAverage_SkipRowsWithoutNumber()
    {
        Assert.Equal([new("Bia", 300), new("Ana", 150)], QuickCharts.Aggregate(Recs(Data), "ownerid", "revenue", ChartMeasure.Sum));
        Assert.Equal([new("Bia", 300), new("Ana", 75)], QuickCharts.Aggregate(Recs(Data), "ownerid", "revenue", ChartMeasure.Average));
    }

    [Fact]
    public void ExtraGroupsFoldIntoOthers()
    {
        var recs = Recs("[" + string.Join(",", Enumerable.Range(1, 5).Select(i => $$"""{"c":"g{{i}}","v":{{i}}}""")) + "]");
        var p = QuickCharts.Aggregate(recs, "c", "v", ChartMeasure.Sum, max: 3);
        Assert.Equal([new("g5", 5), new("g4", 4), new("Outros (3)", 6)], p);
    }

    [Fact]
    public void QueryOrderKeepsRowOrder()
    {
        var p = QuickCharts.Aggregate(Recs(Data), "ownerid", null, ChartMeasure.Count, byValue: false);
        Assert.Equal(["Ana", "Bia", "(vazio)"], p.Select(x => x.Label));
    }
}
