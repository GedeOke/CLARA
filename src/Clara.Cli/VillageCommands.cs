using System.Text.Json;
using Clara.Core.Planning;
using Spectre.Console.Cli;

public static class VillageCommands
{
    public static void Register(IConfigurator cfg)
    {
        cfg.AddCommand<HistoryCommand>("history").WithDescription("Read a village's saved forecasts.");
        cfg.AddCommand<ExplainCommand>("explain").WithDescription("Show a frozen forecast and its inputs.");
        cfg.AddCommand<ForgetCommand>("forget").WithDescription("Delete a village locally with explicit confirmation.");
        cfg.AddCommand<PlanCommand>("plan").WithDescription("Compare saving with buying a wall now.");
    }

    public static int Print<T>(T result)
    {
        Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
        return 0;
    }
}

public class PlanSettings : StoreSettings
{
    [CommandOption("--save")]
    public bool Save { get; init; }

    [CommandOption("--scenario <FILE>")]
    public required string ScenarioFile { get; init; }
}

public class PlanCommand : Command<PlanSettings>
{
    public override int Execute(CommandContext context, PlanSettings settings)
    {
        var scenario = Scenario.Parse(File.ReadAllText(settings.ScenarioFile));
        if (settings.Save)
        {
            using var db = settings.Open();
            return VillageCommands.Print(db.Save(scenario));
        }
        var comparison = Planner.Compare(scenario);
        return VillageCommands.Print(comparison);
    }
}

public class StoreSettings : CommandSettings
{
    [CommandOption("--db <FILE>")]
    public string? Database { get; init; }
    public VillageStore Open() => new(Database);
}

public class VillageSettings : StoreSettings
{
    [CommandOption("--village <ID>")]
    public required string Village { get; init; }
}

public class HistoryCommand : Command<VillageSettings>
{
    public override int Execute(CommandContext context, VillageSettings settings)
    {
        using var db = settings.Open();
        return VillageCommands.Print(db.History(settings.Village));
    }
}

public class ForecastSettings : StoreSettings
{
    [CommandOption("--forecast <ID>")]
    public required string Forecast { get; init; }
}

public class ExplainCommand : Command<ForecastSettings>
{
    public override int Execute(CommandContext context, ForecastSettings settings)
    {
        using var db = settings.Open();
        return VillageCommands.Print(db.Explain(settings.Forecast));
    }
}

public class ForgetSettings : VillageSettings
{
    [CommandOption("--confirm <ID>")]
    public required string Confirm { get; init; }
}

public class ForgetCommand : Command<ForgetSettings>
{
    public override int Execute(CommandContext context, ForgetSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.Village) || settings.Confirm != settings.Village)
            throw new InvalidDataException("Repeat the village ID with --confirm.");
        using var db = settings.Open();
        db.Delete(settings.Village);
        return VillageCommands.Print(new { deleted = settings.Village });
    }
}
