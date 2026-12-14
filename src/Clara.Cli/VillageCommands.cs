using System.Text.Json;
using Clara.Core.Planning;
using Spectre.Console.Cli;

public static class VillageCommands
{
    public static void Register(IConfigurator cfg)
    {
        cfg.AddCommand<PlanCommand>("plan").WithDescription("Compare saving with buying a wall now.");
    }

    public static int Print<T>(T result)
    {
        Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
        return 0;
    }
}

public class PlanSettings : CommandSettings
{
    [CommandOption("--scenario <FILE>")]
    public required string ScenarioFile { get; init; }
}

public class PlanCommand : Command<PlanSettings>
{
    public override int Execute(CommandContext context, PlanSettings settings)
    {
        var scenario = Scenario.Parse(File.ReadAllText(settings.ScenarioFile));
        var comparison = Planner.Compare(scenario);
        return VillageCommands.Print(comparison);
    }
}
