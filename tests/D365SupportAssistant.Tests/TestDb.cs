using D365Assistant.Core.Models.Config;
using D365Assistant.Core.Services;
using Microsoft.Data.Sqlite;

namespace D365SupportAssistant.Tests;

/// <summary>Pasta temporária com banco SQLite isolado por teste.</summary>
public sealed class TestDb : IDisposable
{
    public string Dir { get; } = Path.Combine(Path.GetTempPath(), "d365-tests-" + Guid.NewGuid().ToString("N"));
    public string DbPath => Path.Combine(Dir, "test.db");

    public TestDb() => Directory.CreateDirectory(Dir);

    public StorageService CreateStorage()
    {
        var cfg = new AppSettings { Database = new DatabaseConfig { Path = DbPath } };
        var storage = new StorageService(cfg);
        storage.Initialize();
        return storage;
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(Dir, recursive: true); } catch { /* arquivo preso: ignora */ }
    }
}
