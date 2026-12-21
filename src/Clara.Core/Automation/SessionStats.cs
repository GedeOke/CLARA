namespace Clara.Core.Automation;

public readonly record struct VillageHud(long? Gold, long? Elixir, long? DarkElixir,
    int? FreeBuilders, int? TotalBuilders)
{
    public override string ToString()
    {
        static string Display(long? value) => value?.ToString("N0") ?? "?";
        var builders = FreeBuilders.HasValue && TotalBuilders.HasValue ? $"{FreeBuilders}/{TotalBuilders}" : "?";
        return $"G: {Display(Gold)} | E: {Display(Elixir)} | DE: {Display(DarkElixir)} | Builders: {builders}";
    }
}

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
    public VillageHud LastVillageResources { get; set; }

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
