using System.Security.Cryptography;
using System.Text.Json;

namespace Clara.Core.Planning;

public record InventoryRow(int Data, int Level, int Count, long? ExpectedFinish);
public record Inventory(string Id, string Village, long Effective, InventoryRow[] Buildings, string Parser);
public record Resolution(string SelectedId, string[] Candidates, string[] AffectedForecasts);
public record SnapshotResult(string Status, Inventory? Selected, Inventory[] Candidates);

public sealed partial class VillageStore
{
    // The public export groups identical buildings. Rows are not stable instance IDs.
    public Inventory Import(string json)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || root.TryGetProperty("schema", out _) ||
            !root.TryGetProperty("tag", out var tag) || tag.ValueKind != JsonValueKind.String ||
            tag.GetString() is not { Length: > 1 } village || !village.StartsWith('#') ||
            !root.TryGetProperty("timestamp", out var at) || !at.TryGetInt64(out var time) ||
            time <= 0 || time > DateTimeOffset.MaxValue.ToUnixTimeSeconds() ||
            !root.TryGetProperty("buildings", out var buildings) || buildings.ValueKind != JsonValueKind.Array ||
            buildings.GetArrayLength() == 0)
            throw new InvalidDataException("Unsupported export. Expected tag, Unix timestamp and Home Village buildings.");

        var rows = new List<InventoryRow>();
        foreach (var item in buildings.EnumerateArray())
        {
            int Read(string field, int? fallback = null) =>
                item.TryGetProperty(field, out var fieldValue) ? fieldValue.GetInt32() :
                    fallback ?? throw new InvalidDataException($"Missing buildings[].{field}");
            int data = Read("data"), level = Read("lvl"), count = Read("cnt", 1), timer = Read("timer", 0);
            if (data <= 0 || level <= 0 || count <= 0 || timer < 0 || (timer > 0 && count != 1))
                throw new InvalidDataException("Invalid building identifier, level, count or timer.");
            rows.Add(new(data, level, count, timer == 0 ? null :
                DateTimeOffset.FromUnixTimeSeconds(time).AddSeconds(timer).ToUnixTimeSeconds()));
        }

        var canonical = rows.OrderBy(r => r.Data).ThenBy(r => r.Level).ThenBy(r => r.Count)
            .ThenBy(r => r.ExpectedFinish).ToArray();
        var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { village, time, source = "buildings", canonical })));
        var inventory = new Inventory(hash, village, time, rows.ToArray(), "buildings-v1");
        Atomic(() =>
        {
            using var exists = Command("SELECT payload FROM entries WHERE id=$id", ("$id", hash));
            if (exists.ExecuteScalar() is string previous)
                inventory = JsonSerializer.Deserialize<Inventory>(previous, Scenario.Json)!;
            else Append(hash, village, "inventory", time, inventory);
        });
        return inventory;
    }

    public SnapshotResult Snapshot(string village, long? asOf = null)
    {
        var latest = Read<Inventory>(village, "inventory").Where(i => i.Effective <= (asOf ?? Now))
            .GroupBy(i => i.Effective).FirstOrDefault()?.ToArray() ?? [];
        if (latest.Length == 0) return new("unknown", null, []);
        if (latest.Length == 1) return new("historical", latest[0], latest);
        var resolution = Read<Resolution>(village, "resolution").FirstOrDefault(r =>
            r.Candidates.SequenceEqual(latest.Select(i => i.Id)));
        var selected = latest.SingleOrDefault(i => i.Id == resolution?.SelectedId);
        return new(selected == null ? "conflict" : "confirmed", selected, latest);
    }

    public Resolution Resolve(string village, string selectedId)
    {
        Resolution? resolution = null;
        Atomic(() =>
        {
            var snapshot = Snapshot(village);
            var ids = snapshot.Candidates.Select(i => i.Id).ToArray();
            if (!ids.Contains(selectedId)) throw new InvalidDataException("Select an available inventory ID.");
            var affected = History(village).Where(f => (f.Inputs.EvidenceIds ?? [])
                .Any(id => ids.Contains(id) && id != selectedId)).Select(f => f.Id).ToArray();
            resolution = new(selectedId, ids, affected);
            Append(NewId(), village, "resolution", Now, resolution);
        });
        return resolution!;
    }
}
