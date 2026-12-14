using System.Text.Json;
using System.Text.Json.Serialization;

namespace Clara.Core.Planning;

public record Builder([property: JsonRequired] long BusySeconds, [property: JsonRequired] bool WallsOnly);
public record Building(string Id, int Level, long? Cost, long? DurationSeconds, long? PrerequisiteWaitSeconds);
public record WallOption(bool? Eligible, long? Cost);
public record Scenario(int Schema, string VillageId, DateTimeOffset AsOfUtc, string Currency,
    long? Balance, long? Capacity, long? Reserve, long? IncomePerHour, Builder[]? Builders,
    Building? Target, WallOption? Wall, long HorizonSeconds = 604800,
    long? LowIncomePerHour = null, long? HighIncomePerHour = null, string[]? EvidenceIds = null)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        PropertyNameCaseInsensitive = false,
        NumberHandling = JsonNumberHandling.Strict,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true
    };

    public static Scenario Parse(string text)
    {
        var value = JsonSerializer.Deserialize<Scenario>(text, Json) ?? throw new InvalidDataException("Missing scenario.");
        value.Validate();
        return value;
    }

    public void Validate()
    {
        static void Require(bool valid, string field)
        {
            if (!valid) throw new InvalidDataException($"Invalid or missing {field}.");
        }
        Require(Schema == 1, "schema (expected 1)");
        Require(!string.IsNullOrWhiteSpace(VillageId), "villageId");
        Require(AsOfUtc != default && AsOfUtc.Offset == TimeSpan.Zero && AsOfUtc.Ticks % TimeSpan.TicksPerSecond == 0, "asOfUtc");
        Require(Currency is "Gold" or "Elixir", "currency");
        Require(Balance is not < 0 && !(Balance > Capacity), "balance");
        Require(Capacity is not <= 0, "capacity");
        Require(Reserve is not < 0, "reserve");
        Require(IncomePerHour is not < 0, "incomePerHour");
        Require((LowIncomePerHour == null && HighIncomePerHour == null) ||
            (LowIncomePerHour >= 0 && HighIncomePerHour >= LowIncomePerHour), "income range");
        Require(HorizonSeconds > 0, "horizonSeconds");
        Require(EvidenceIds == null || EvidenceIds.All(id => !string.IsNullOrWhiteSpace(id)), "evidenceIds");
        Require(Builders == null || Builders.Length > 0 && Builders.All(b => b is { BusySeconds: >= 0 }), "builders");
        Require(Target == null || (!string.IsNullOrWhiteSpace(Target.Id) && Target.Level > 0), "target.id or level");
        Require(Target?.Cost is not < 0, "target.cost");
        Require(Target?.DurationSeconds is not < 0, "target.durationSeconds");
        Require(Target?.PrerequisiteWaitSeconds is not < 0, "target.prerequisiteWaitSeconds");
        Require(Wall?.Cost is not < 0, "wall.cost");
    }
}
