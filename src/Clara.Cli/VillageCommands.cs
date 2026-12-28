using OpenCvSharp;
using Clara.Core.Vision;
using Clara.Core.Config;
using Clara.Core.Primitives;
using System.Text.Json;
using Clara.Core.Planning;
using Spectre.Console.Cli;

public static class VillageCommands
{
    public static void Register(IConfigurator cfg)
    {
        cfg.AddCommand<OutcomeCommand>("outcome").WithDescription("Record a confirmed result from a local JSON file.");
        cfg.AddCommand<EvaluateCommand>("evaluate").WithDescription("Compare estimated and observed upgrade starts.");
        cfg.AddCommand<ImportCommand>("import").WithDescription("Import a saved village export.");
        cfg.AddCommand<SnapshotCommand>("snapshot").WithDescription("View or confirm an inventory snapshot.");
        cfg.AddCommand<InspectCommand>("inspect").WithDescription("Read village resources or enemy loot from a saved screenshot.");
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
    public override int Execute(CommandContext context, PlanSettings settings, CancellationToken cancellationToken)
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
    public override int Execute(CommandContext context, VillageSettings settings, CancellationToken cancellationToken)
    {
        using var db = settings.Open();
        return VillageCommands.Print(db.History(settings.Village));
    }
}

public class ForecastSettings : StoreSettings
{
    [CommandOption("--replay")]
    public bool Replay { get; init; }

    [CommandOption("--compare <FILE>")]
    public string? ComparisonFile { get; init; }

    [CommandOption("--forecast <ID>")]
    public required string Forecast { get; init; }
}

public class ExplainCommand : Command<ForecastSettings>
{
    public override int Execute(CommandContext context, ForecastSettings settings, CancellationToken cancellationToken)
    {
        using var db = settings.Open();
        if (settings.ComparisonFile != null)
            return VillageCommands.Print(db.Replay(settings.Forecast, Scenario.Parse(File.ReadAllText(settings.ComparisonFile))));
        if (settings.Replay) return VillageCommands.Print(db.Replay(settings.Forecast));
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
    public override int Execute(CommandContext context, ForgetSettings settings, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(settings.Village) || settings.Confirm != settings.Village)
            throw new InvalidDataException("Repeat the village ID with --confirm.");
        using var db = settings.Open();
        db.Delete(settings.Village);
        return VillageCommands.Print(new { deleted = settings.Village });
    }
}

public class ImportSettings : StoreSettings
{
    [CommandOption("--file <FILE>")]
    public required string FileName { get; init; }
}

public class ImportCommand : Command<ImportSettings>
{
    public override int Execute(CommandContext context, ImportSettings settings, CancellationToken cancellationToken)
    {
        using var db = settings.Open();
        return VillageCommands.Print(db.Import(File.ReadAllText(settings.FileName)));
    }
}

public class SnapshotSettings : VillageSettings
{
    [CommandOption("--select <ID>")]
    public string? Select { get; init; }
}

public class SnapshotCommand : Command<SnapshotSettings>
{
    public override int Execute(CommandContext context, SnapshotSettings settings, CancellationToken cancellationToken)
    {
        using var db = settings.Open();
        if (settings.Select != null) return VillageCommands.Print(db.Resolve(settings.Village, settings.Select));
        return VillageCommands.Print(db.Snapshot(settings.Village));
    }
}

public class InspectSettings : CommandSettings
{
    [CommandOption("--image <FILE>")]
    public required string Image { get; init; }

    [CommandOption("--crop")]
    public bool Crop { get; init; }

    [CommandOption("--digits <DIR>")]
    public string? Digits { get; init; }
}

public class InspectCommand : Command<InspectSettings>
{
    public override int Execute(CommandContext context, InspectSettings settings, CancellationToken cancellationToken)
    {
        using var image = Cv2.ImRead(settings.Image, ImreadModes.Color);
        if (image.Empty()) throw new InvalidDataException("Unreadable image.");
        using var reader = new CocDigitReader(settings.Digits ?? ClaraRuntime.ResolvePath("assets/digits"));
        if (settings.Crop) return VillageCommands.Print(reader.Inspect(image));
        var layout = new RoiLayoutConfig();
        using var detector = new ScreenDetector(ClaraRuntime.ResolvePath("assets/templates"));
        using var frame = new Mat(720, 1280, MatType.CV_8UC3, Scalar.Black);
        if (image.Width * 9 == image.Height * 16)
            Cv2.Resize(image, frame, frame.Size());
        else if (detector.TryFindTemplate(image, ScreenTemplateNames.EndBattleButton, out var anchor) &&
                 detector.TryFindTemplate(image, ScreenTemplateNames.NextBaseButton, out var next) &&
                 Math.Abs(next.Bounds.X - anchor.Bounds.X - 1024) <= 16)
        {
            // Cropped scouts can omit the Google Play Games title bar and sidebar.
            var offset = new Point(98 - anchor.Bounds.X, 564 - anchor.Bounds.Y);
            if (offset.X is < 0 or > 100 || offset.Y is < 0 or > 65)
                throw new InvalidDataException("Unsupported scout crop.");
            using var src = new Mat(image, new Rect(0, 0, Math.Min(image.Width, frame.Width - offset.X),
                Math.Min(image.Height, frame.Height - offset.Y)));
            using var dst = new Mat(frame, new Rect(offset, src.Size()));
            src.CopyTo(dst);
        }
        else throw new InvalidDataException("Expected a 16:9 screenshot, a scout with both buttons or --crop.");
        var screen = detector.Detect(frame).Screen;
        object Read(Rect2D area, bool enemy = false, bool tinted = false)
        {
            using var crop = new Mat(frame, new Rect(area.X, area.Y, area.Width, area.Height));
            return new { area, reading = reader.InspectCounter(crop, screen, enemy, tinted) };
        }
        var area = layout.VillageBuilderCount;
        using var builderCrop = new Mat(frame, new Rect(area.X, area.Y, area.Width, area.Height));
        var builders = screen == GameScreen.HomeVillage ? reader.ReadBuilderCounter(builderCrop) : null;
        var enemyLoot = screen is GameScreen.EnemyBaseScout or GameScreen.ActiveCombat
            ? new
            {
                gold = Read(layout.EnemyGold, true, true),
                elixir = Read(layout.EnemyElixir, true, true),
                dark = Read(layout.EnemyDarkElixir, true)
            }
            : null;
        var deployment = screen == GameScreen.EnemyBaseScout ? new
        {
            candidateDrops = DeploymentVision.OutsideBoundary(frame),
            cardCounts = Enumerable.Range(0, 10).Select(i => DeploymentVision.ReadCard(frame,
                layout.ArmyBarFirstSlot with { X = layout.ArmyBarFirstSlot.X + i * layout.ArmySlotStepX },
                reader, detector)).ToArray()
        } : null;
        return VillageCommands.Print(new { reader = "glyph-iou-v3", deployment, enemyLoot, builders, screen = screen.ToString(), gold = Read(layout.VillageGold),
            elixir = Read(layout.VillageElixir), dark = Read(layout.VillageDarkElixir) });
    }
}

public class OutcomeCommand : Command<ImportSettings>
{
    public override int Execute(CommandContext context, ImportSettings settings, CancellationToken cancellationToken)
    {
        var outcome = JsonSerializer.Deserialize<Outcome>(File.ReadAllText(settings.FileName), Scenario.Json)
            ?? throw new InvalidDataException("Missing outcome.");
        using var db = settings.Open();
        db.Record(outcome);
        return VillageCommands.Print(new { recorded = outcome.ForecastId });
    }
}

public class EvaluateCommand : Command<VillageSettings>
{
    public override int Execute(CommandContext context, VillageSettings settings, CancellationToken cancellationToken)
    {
        using var db = settings.Open();
        return VillageCommands.Print(db.Evaluate(settings.Village));
    }
}
