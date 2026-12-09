using Microsoft.Data.Sqlite;

namespace D365SupportAssistant.Tests;

public class StorageServiceTests
{
    private static void InsertEntry(string dbPath, string startTime)
    {
        using var conn = new SqliteConnection($"Data Source={dbPath}");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"INSERT INTO time_entries (ticket_id,title,description,start_time,duration,is_active)
                            VALUES ('CAS-1','t','',@st,3600,0)";
        cmd.Parameters.AddWithValue("@st", startTime);
        cmd.ExecuteNonQuery();
    }

    [Fact]
    public void Lancamento_as_22h_em_UTC_menos_3_fica_no_mesmo_dia()
    {
        using var db = new TestDb();
        var storage = db.CreateStorage();
        // 22:30 em Brasília = 01:30 UTC do dia seguinte
        InsertEntry(db.DbPath, "2026-12-09T22:30:00.0000000-03:00");

        var dia9 = storage.GetEntriesByPeriod(new DateTime(2026, 12, 9), new DateTime(2026, 12, 9));
        var dia10 = storage.GetEntriesByPeriod(new DateTime(2026, 12, 10), new DateTime(2026, 12, 10));

        Assert.Single(dia9);
        Assert.Empty(dia10);
    }

    [Fact]
    public void Timer_iniciado_agora_aparece_nos_lancamentos_de_hoje()
    {
        using var db = new TestDb();
        var storage = db.CreateStorage();

        var id = storage.StartTimer("CAS-9", "Hoje");
        storage.StopTimer(id, 120);

        var hoje = storage.GetTodayEntries();
        Assert.Contains(hoje, e => e.Id == id && e.Seconds == 120);
        Assert.Equal(120, storage.GetTrackedSecondsForTicket("CAS-9"));
    }
}
