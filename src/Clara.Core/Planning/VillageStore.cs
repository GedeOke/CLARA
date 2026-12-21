using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace Clara.Core.Planning;

public record Forecast(string Id, long SavedAt, string Revision, Scenario Inputs, Comparison Result);

public record ReplayReport(Forecast Original, string Mode, string Revision, Scenario Inputs,
    Comparison Result, bool MatchesOriginal, long? ChangeInDelaySeconds);

public interface IForecastRepository
{
    Forecast Save(Scenario scenario);
    Forecast Explain(string id);
    IReadOnlyList<Forecast> History(string village);
}

public sealed partial class VillageStore : IDisposable, IForecastRepository
{
    private readonly SqliteConnection _connection;
    private readonly TimeProvider _clock;
    private bool _readOnly;
    private long Now => _clock.GetUtcNow().ToUnixTimeSeconds();

    public VillageStore(string? path = null, TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        path ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CLARA", "history.db");
        if (path != ":memory:") Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var existing = File.Exists(path) && new FileInfo(path).Length > 0;
        _connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Pooling = false, DefaultTimeout = 3
        }.ToString());
        try
        {
            _connection.Open();
            using var version = Command("PRAGMA user_version");
            var revision = (long)version.ExecuteScalar()!;
            if (revision > 1)
            {
                _readOnly = true;
                using var protect = Command("PRAGMA query_only=ON");
                protect.ExecuteNonQuery();
            }
            if (revision == 0)
            {
                if (existing)
                {
                    using var backup = new SqliteConnection(new SqliteConnectionStringBuilder
                    {
                        DataSource = path + "." + NewId() + ".bak", Pooling = false
                    }.ToString());
                    backup.Open();
                    _connection.BackupDatabase(backup);
                }
                Atomic(() =>
                {
                    using var init = Command("""
                        CREATE TABLE entries(
                            id TEXT PRIMARY KEY, village TEXT NOT NULL, kind TEXT NOT NULL,
                            effective INTEGER NOT NULL, recorded INTEGER NOT NULL, payload TEXT NOT NULL
                        );
                        CREATE INDEX timeline ON entries(village,kind,effective);
                        PRAGMA user_version=1;
                        """);
                    init.ExecuteNonQuery();
                });
            }
        }
        catch { Dispose(); throw; }
    }

    private static string NewId() => Guid.NewGuid().ToString("N");

    private SqliteCommand Command(string sql, params (string Name, object Value)[] parameters)
    {
        var cmd = _connection.CreateCommand();
        cmd.Transaction = _transaction;
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue(name, value);
        return cmd;
    }

    private SqliteTransaction? _transaction;

    private void Atomic(Action write)
    {
        if (_readOnly) throw new InvalidOperationException("Newer database schema. Upgrade Clara before writing.");
        using var tx = _connection.BeginTransaction();
        _transaction = tx;
        try { write(); tx.Commit(); }
        finally { _transaction = null; }
    }

    private void Append<T>(string id, string village, string kind, long time, T item)
    {
        using var cmd = Command("INSERT INTO entries VALUES ($id,$v,$k,$t,$now,$data)",
            ("$id", id), ("$v", village), ("$k", kind), ("$t", time), ("$now", Now),
            ("$data", JsonSerializer.Serialize(item, Scenario.Json)));
        cmd.ExecuteNonQuery();
    }

    private List<T> Read<T>(string village, string kind)
    {
        using var cmd = Command("""
            SELECT payload FROM entries WHERE village=$v AND kind=$k
            ORDER BY effective DESC, rowid DESC
            """, ("$v", village), ("$k", kind));
        using var reader = cmd.ExecuteReader();
        var items = new List<T>();
        while (reader.Read()) items.Add(JsonSerializer.Deserialize<T>(reader.GetString(0), Scenario.Json)!);
        return items;
    }

    public Forecast Save(Scenario scenario)
    {
        var forecast = new Forecast(NewId(), Now, Planner.Revision, scenario, Planner.Compare(scenario));
        Atomic(() =>
        {
            if (scenario.EvidenceIds is { Length: > 0 } ids)
            {
                var snapshot = Snapshot(scenario.VillageId, Math.Min(Now, scenario.AsOfUtc.ToUnixTimeSeconds()));
                if (ids.Length != 1 || snapshot.Selected == null || ids[0] != snapshot.Selected.Id)
                    throw new InvalidDataException("Expected the selected inventory ID for this village and scenario time.");
            }
            Append(forecast.Id, scenario.VillageId, "forecast", scenario.AsOfUtc.ToUnixTimeSeconds(), forecast);
        });
        return forecast;
    }

    public IReadOnlyList<Forecast> History(string village) => Read<Forecast>(village, "forecast");

    public Forecast Explain(string id)
    {
        using var cmd = Command("SELECT payload FROM entries WHERE id=$id AND kind='forecast'", ("$id", id));
        var json = cmd.ExecuteScalar() as string ?? throw new InvalidDataException("Forecast not found.");
        return JsonSerializer.Deserialize<Forecast>(json, Scenario.Json)!;
    }

    public ReplayReport Replay(string id, Scenario? replacement = null)
    {
        var original = Explain(id);
        var s = replacement ?? original.Inputs;
        if (s.VillageId != original.Inputs.VillageId || s.Currency != original.Inputs.Currency ||
            s.Target?.Id != original.Inputs.Target?.Id || s.Target?.Level != original.Inputs.Target?.Level)
            throw new InvalidDataException("Compare the same village, currency, target and level.");
        var result = Planner.Compare(s);
        return new(original, replacement == null && original.Revision == Planner.Revision ? "replay" : "comparison",
            Planner.Revision, s, result, result == original.Result, result.DelaySeconds - original.Result.DelaySeconds);
    }

    public void Delete(string village) => Atomic(() =>
    {
        using var cmd = Command("DELETE FROM entries WHERE village=$v", ("$v", village));
        cmd.ExecuteNonQuery();
    });

    public void Dispose() => _connection.Dispose();
}
