using AutoFarmCoc.Core.Economy;

namespace AutoFarmCoc.Core.Automation;

public sealed class SessionStats
{
    public DateTimeOffset StartedAt { get; init; } = DateTimeOffset.UtcNow;
    public int RaidsStarted { get; set; }
    public int RaidsCompleted { get; set; }
    public int BasesSkipped { get; set; }
    public int WallsUpgraded { get; set; }
    public int BuildingsUpgraded { get; set; }
    public int CollectorsTapped { get; set; }
    public int PopupsRecovered { get; set; }
    public int WatchdogRecoveries { get; set; }
    public int StorageFullPauses { get; set; }
    public long TotalGoldLooted { get; set; }
    public long TotalElixirLooted { get; set; }
    public long TotalDarkElixirLooted { get; set; }
    public VillageResources LastVillageResources { get; set; }

    public double GoldPerHour(DateTimeOffset now)
    {
        var hours = Math.Max(1.0 / 3600.0, (now - StartedAt).TotalHours);
        return TotalGoldLooted / hours;
    }

    public double ElixirPerHour(DateTimeOffset now)
    {
        var hours = Math.Max(1.0 / 3600.0, (now - StartedAt).TotalHours);
        return TotalElixirLooted / hours;
    }
}
