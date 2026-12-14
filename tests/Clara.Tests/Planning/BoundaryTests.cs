using System.Text.Json;
using Clara.Core.Planning;
using Microsoft.Data.Sqlite;

namespace Clara.Tests.Planning;

public class BoundaryTests
{
    [Fact]
    public void UnknownBalanceCannotBreakTie()
    {
        var result = Planner.Compare(PlannerTests.Sample with { Balance = 11000000, IncomePerHour = null });
        Assert.Null(result.Winner);
        Assert.Null(result.Save.FinalBalance);
    }

    [Fact]
    public void IncompleteBuilderIsInvalid()
    {
        var sample = PlannerTests.Sample;
        var json = JsonSerializer.Serialize(sample, Scenario.Json);
        Assert.Throws<JsonException>(() => Scenario.Parse(json.Replace("\"busySeconds\":0,", "")));
        Assert.Throws<JsonException>(() => Scenario.Parse(json.Replace(",\"wallsOnly\":false", "")));
    }

    [Fact]
    public void RejectsMissingInventoryReference()
    {
        using var db = new VillageStore(":memory:");
        Assert.Throws<InvalidDataException>(() => db.Save(PlannerTests.Sample with { EvidenceIds = [null!] }));
    }

    [Fact]
    public void MigrationFailurePreservesExistingEntries()
    {
        var path = Path.GetTempFileName();
        try
        {
            using (var conn = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "CREATE TABLE entries(value INTEGER); INSERT INTO entries VALUES(42);";
                cmd.ExecuteNonQuery();
            }
            Assert.Throws<SqliteException>(() => new VillageStore(path));
            using var check = new SqliteConnection($"Data Source={path};Pooling=False");
            check.Open();
            using var read = check.CreateCommand();
            read.CommandText = "SELECT value FROM entries";
            Assert.Equal(42L, read.ExecuteScalar());
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void FutureImportsCannotSupplyEarlierEvidence()
    {
        using var db = new VillageStore(":memory:");
        var inv = db.Import("""{"tag":"#D","timestamp":1759777929,"buildings":[{"data":1000021,"lvl":7}]}""");
        var s = PlannerTests.Sample with { VillageId = "#D", EvidenceIds = [inv.Id],
            AsOfUtc = DateTimeOffset.FromUnixTimeSeconds(inv.Effective) };
        var saved = db.Save(s);
        Assert.Throws<InvalidDataException>(() => db.Save(s with { AsOfUtc = s.AsOfUtc.AddSeconds(-1) }));
        Assert.Equal(saved.Result, Planner.Compare(db.Explain(saved.Id).Inputs));
    }
}
