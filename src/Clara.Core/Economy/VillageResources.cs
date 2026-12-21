namespace Clara.Core.Economy;

public enum ResourceCurrency
{
    None,
    Gold,
    Elixir,
    DarkElixir
}

public readonly record struct VillageResources(
    long Gold,
    long Elixir,
    long DarkElixir,
    int FreeBuilders,
    int TotalBuilders,
    bool BothStoragesFull = false);
