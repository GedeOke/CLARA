using Clara.Core.Planning;
using Microsoft.Data.Sqlite;

namespace Clara.Tests.Planning;

public class HistoryTests
{
    [Fact]
    public void PersistsFrozenInputsAndIsolatesVillages()
    {
        var path = Path.GetTempFileName();
        try
        {
            var sample = PlannerTests.Sample;
            string id;
            using (var db = new VillageStore(path))
            {
                id = db.Save(sample).Id;
                db.Save(sample with { VillageId = "other" });
            }
            using var reopened = new VillageStore(path);
            Assert.Equal(id, Assert.Single(reopened.History("demo")).Id);
            Assert.Equal(14400L, reopened.Explain(id).Result.DelaySeconds);
            reopened.Delete("demo");
            Assert.Empty(reopened.History("demo"));
            Assert.Single(reopened.History("other"));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void NewerSchemaPreventsWrites()
    {
        var path = Path.GetTempFileName();
        using (var db = new VillageStore(path)) db.Save(PlannerTests.Sample);
        using (var conn = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "pragma user_version=99";
            cmd.ExecuteNonQuery();
        }
        using (var db = new VillageStore(path))
        {
            Assert.Single(db.History("demo"));
            Assert.Throws<InvalidOperationException>(() => db.Delete("demo"));
        }
        File.Delete(path);
    }
}
