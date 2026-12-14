using System.ComponentModel;
using AutoFarmCoc.Core.Automation;
using AutoFarmCoc.Core.Config;
using AutoFarmCoc.Core.Drivers;
using AutoFarmCoc.Core.Economy;
using AutoFarmCoc.Core.Humanizer;
using AutoFarmCoc.Core.Matchmaking;
using AutoFarmCoc.Core.Primitives;
using AutoFarmCoc.Core.Scheduling;
using AutoFarmCoc.Core.Vision;
using OpenCvSharp;
using Spectre.Console;
using Spectre.Console.Cli;

var app = new CommandApp();
app.Configure(cfg =>
{
    cfg.SetApplicationName("autofarm");

    cfg.AddCommand<RunCommand>("run")
        .WithDescription("Start unattended farming on Google Play Games PC (press F10 or Ctrl+C to stop).");

    cfg.AddCommand<CaptureCommand>("capture")
        .WithDescription("Capture a normalized 1280x720 screenshot from the Clash of Clans window.");

    cfg.AddBranch("calibrate", cal =>
    {
        cal.SetDescription("Inspect or crop 1280x720 UI templates for screen detection.");
        cal.AddCommand<CalibrateCheckCommand>("check")
            .WithDescription("List required and optional PNG templates and their calibration status.");
        cal.AddCommand<CalibrateCropCommand>("crop")
            .WithDescription("Crop a region from a 1280x720 screenshot into assets/templates.");
    });

    cfg.AddCommand<TestOcrCommand>("test-ocr")
        .WithDescription("Run resource and builder OCR against a 1280x720 screenshot.");

    cfg.AddCommand<SimulateCommand>("simulate")
        .WithDescription("Run an offline dry-run of the state machine, wall dump, and loot filter.");
});

return await app.RunAsync(args);

public class BaseConfigSettings : CommandSettings
{
    [CommandOption("-c|--config <PATH>")]
    [Description("Path to BotConfig JSON file.")]
    [DefaultValue("config/appsettings.json")]
    public string ConfigPath { get; init; } = "config/appsettings.json";
}

public sealed class RunSettings : BaseConfigSettings
{
    [CommandOption("--max-steps <COUNT>")]
    [Description("Optional step cap (0 runs until stopped with F10 or Ctrl+C).")]
    [DefaultValue(0)]
    public int MaxSteps { get; init; }
}

public sealed class RunCommand : AsyncCommand<RunSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, RunSettings settings)
    {
        var config = BotConfigLoader.LoadOrCreateDefault(settings.ConfigPath);
        using var detector = new ScreenDetector(config.TemplatesDirectory, config.TemplateMatchThreshold);

        var missing = detector.GetMissingTemplates();
        if (missing.Count > 0)
        {
            AnsiConsole.MarkupLine("[red]Missing required UI templates in[/] [yellow]{0}[/]:", Markup.Escape(config.TemplatesDirectory));
            foreach (var file in missing)
            {
                AnsiConsole.MarkupLine("  - [yellow]{0}[/]", Markup.Escape(file));
            }

            AnsiConsole.MarkupLine(
                "Capture a baseline frame first with [green]autofarm capture[/], then crop templates with [green]autofarm calibrate crop[/].");
            return 2;
        }

        var humanizer = new InputHumanizer();
        var driver = new Win32GpgDriver(config, humanizer);
        var window = driver.FindWindowOrThrow();

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        using var hotkey = new Win32HotkeyMonitor(() => cts.Cancel());
        hotkey.Start();

        using var digitReader = new CocDigitReader(config.DigitsDirectory);
        var scheduler = new SessionScheduler(config.Session);
        var engine = new AutoFarmEngine(config, driver, detector, digitReader, humanizer, scheduler);

        AnsiConsole.MarkupLine(
            "[green]Attached to window[/] '{0}' ({1}x{2}). Global F10 kill-switch: [yellow]{3}[/].",
            Markup.Escape(window.Title),
            window.ClientScreenBounds.Width,
            window.ClientScreenBounds.Height,
            hotkey.IsRegistered ? "active" : "unavailable (use Ctrl+C)");

        var step = 0;
        EngineStepReport lastReport = new(EngineStepOutcome.UnknownScreenWaiting, GameScreen.Unknown, "Starting...");

        try
        {
            await AnsiConsole.Live(BuildDashboardTable(engine, lastReport, step))
                .AutoClear(false)
                .StartAsync(async liveCtx =>
                {
                    while (!cts.IsCancellationRequested)
                    {
                        lastReport = await engine.RunStepAsync(cts.Token);
                        step++;
                        liveCtx.UpdateTarget(BuildDashboardTable(engine, lastReport, step));
                        liveCtx.Refresh();

                        if (settings.MaxSteps > 0 && step >= settings.MaxSteps)
                        {
                            break;
                        }
                    }
                });
        }
        catch (OperationCanceledException)
        {
            AnsiConsole.MarkupLine("[yellow]Stopped by user interrupt (F10 / Ctrl+C).[/]");
        }

        return 0;
    }

    internal static Table BuildDashboardTable(AutoFarmEngine engine, EngineStepReport report, int stepCount)
    {
        var now = DateTimeOffset.UtcNow;
        var session = engine.GetSessionStatus();
        var res = engine.Stats.LastVillageResources;

        var table = new Table()
            .Border(TableBorder.Rounded)
            .Title("[bold yellow]AutoFarmCoc Live Status (F10 to Stop)[/]")
            .AddColumn("Metric")
            .AddColumn("Value");

        table.AddRow("Steps Executed", stepCount.ToString("N0"));
        table.AddRow("Detected Screen", Markup.Escape(report.DetectedScreen.ToString()));
        table.AddRow("Last Action", $"{report.Outcome}: {Markup.Escape(report.Detail)}");
        table.AddRow(
            "Session Phase",
            session.IsOnBreak
                ? $"[yellow]Break ({session.RemainingInPhase.TotalMinutes:F1}m left)[/]"
                : $"[green]Active ({session.RemainingInPhase.TotalMinutes:F1}m until break)[/]");
        table.AddRow(
            "Village Resources",
            $"G: {res.Gold:N0} | E: {res.Elixir:N0} | DE: {res.DarkElixir:N0} | Builders: {res.FreeBuilders}/{res.TotalBuilders}");
        table.AddRow(
            "Raids / Skips",
            $"Completed: {engine.Stats.RaidsCompleted} (Started: {engine.Stats.RaidsStarted}) | Skipped: {engine.Stats.BasesSkipped}");
        table.AddRow(
            "Economy Spend",
            $"Walls Dumped: {engine.Stats.WallsUpgraded} | Buildings Upgraded: {engine.Stats.BuildingsUpgraded} | Collectors: {engine.Stats.CollectorsTapped}");
        table.AddRow(
            "Loot Farmed",
            $"G: {engine.Stats.TotalGoldLooted:N0} ({engine.Stats.GoldPerHour(now):N0}/h) | E: {engine.Stats.TotalElixirLooted:N0} ({engine.Stats.ElixirPerHour(now):N0}/h) | DE: {engine.Stats.TotalDarkElixirLooted:N0}");
        table.AddRow(
            "Recovery",
            $"Popups: {engine.Stats.PopupsRecovered} | Watchdog Escapes: {engine.Stats.WatchdogRecoveries}");

        return table;
    }
}

public sealed class CaptureSettings : BaseConfigSettings
{
    [CommandOption("-o|--out <PATH>")]
    [Description("Output PNG path for the normalized 1280x720 screenshot.")]
    [DefaultValue("logs/capture.png")]
    public string OutputPath { get; init; } = "logs/capture.png";
}

public sealed class CaptureCommand : Command<CaptureSettings>
{
    public override int Execute(CommandContext context, CaptureSettings settings)
    {
        var config = BotConfigLoader.LoadOrCreateDefault(settings.ConfigPath);
        var driver = new Win32GpgDriver(config);
        var window = driver.FindWindowOrThrow();

        using var frame = driver.CaptureFrame();
        var outDir = Path.GetDirectoryName(settings.OutputPath);
        if (!string.IsNullOrEmpty(outDir))
        {
            Directory.CreateDirectory(outDir);
        }

        Cv2.ImWrite(settings.OutputPath, frame);
        AnsiConsole.MarkupLine(
            "[green]Captured[/] '{0}' (client {1}x{2} normalized to {3}x{4}) -> [yellow]{5}[/]",
            Markup.Escape(window.Title),
            window.ClientScreenBounds.Width,
            window.ClientScreenBounds.Height,
            frame.Cols,
            frame.Rows,
            Markup.Escape(settings.OutputPath));
        return 0;
    }
}

public sealed class CalibrateCheckCommand : Command<BaseConfigSettings>
{
    public override int Execute(CommandContext context, BaseConfigSettings settings)
    {
        var config = BotConfigLoader.LoadOrCreateDefault(settings.ConfigPath);
        Directory.CreateDirectory(config.TemplatesDirectory);
        Directory.CreateDirectory(config.DigitsDirectory);

        var table = new Table()
            .Border(TableBorder.Rounded)
            .Title("[bold]UI Template Calibration Status[/]")
            .AddColumn("Template File")
            .AddColumn("Role")
            .AddColumn("Status");

        foreach (var file in ScreenTemplateNames.CoreTemplates)
        {
            var exists = File.Exists(Path.Combine(config.TemplatesDirectory, file));
            table.AddRow(file, "Required", exists ? "[green]Ready[/]" : "[red]Missing[/]");
        }

        string[] optional =
        [
            ScreenTemplateNames.MaintenancePopup,
            ScreenTemplateNames.UnderAttackPopup,
            ScreenTemplateNames.CloudCancelButton,
            ScreenTemplateNames.CollectorGoldBubble,
            ScreenTemplateNames.CollectorElixirBubble,
            ScreenTemplateNames.CollectorDarkBubble
        ];

        foreach (var file in optional)
        {
            var exists = File.Exists(Path.Combine(config.TemplatesDirectory, file));
            table.AddRow(file, "Optional", exists ? "[green]Ready[/]" : "[grey]Not set[/]");
        }

        AnsiConsole.Write(table);

        var customDigits = Directory.GetFiles(config.DigitsDirectory, "*.png").Length;
        AnsiConsole.MarkupLine(
            "Custom digit glyph overrides in [yellow]{0}[/]: {1} file(s) (built-in glyph bank active by default).",
            Markup.Escape(config.DigitsDirectory),
            customDigits);
        return 0;
    }
}

public sealed class CalibrateCropSettings : BaseConfigSettings
{
    [CommandOption("-i|--image <PATH>")]
    [Description("Source 1280x720 screenshot PNG.")]
    public string ImagePath { get; init; } = string.Empty;

    [CommandOption("-n|--name <FILENAME>")]
    [Description("Target template filename (for example attack_btn.png).")]
    public string TemplateName { get; init; } = string.Empty;

    [CommandOption("-x|--left <PX>")]
    public int X { get; init; }

    [CommandOption("-y|--top <PX>")]
    public int Y { get; init; }

    [CommandOption("--width <PX>")]
    public int Width { get; init; }

    [CommandOption("--height <PX>")]
    public int Height { get; init; }
}

public sealed class CalibrateCropCommand : Command<CalibrateCropSettings>
{
    public override int Execute(CommandContext context, CalibrateCropSettings settings)
    {
        if (!File.Exists(settings.ImagePath))
        {
            AnsiConsole.MarkupLine("[red]Image file not found:[/] {0}", Markup.Escape(settings.ImagePath));
            return 1;
        }

        if (string.IsNullOrWhiteSpace(settings.TemplateName) || settings.Width <= 0 || settings.Height <= 0)
        {
            AnsiConsole.MarkupLine("[red]Provide --name and positive --width / --height values.[/]");
            return 1;
        }

        var config = BotConfigLoader.LoadOrCreateDefault(settings.ConfigPath);
        using var src = Cv2.ImRead(settings.ImagePath, ImreadModes.Color);
        if (src.Empty())
        {
            AnsiConsole.MarkupLine("[red]Failed to decode image:[/] {0}", Markup.Escape(settings.ImagePath));
            return 1;
        }

        var x = Math.Clamp(settings.X, 0, src.Cols - 1);
        var y = Math.Clamp(settings.Y, 0, src.Rows - 1);
        var w = Math.Clamp(settings.Width, 1, src.Cols - x);
        var h = Math.Clamp(settings.Height, 1, src.Rows - y);

        Directory.CreateDirectory(config.TemplatesDirectory);
        var fileName = settings.TemplateName.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
            ? settings.TemplateName
            : $"{settings.TemplateName}.png";
        var destPath = Path.Combine(config.TemplatesDirectory, fileName);

        using var crop = new Mat(src, new Rect(x, y, w, h));
        Cv2.ImWrite(destPath, crop);

        AnsiConsole.MarkupLine(
            "[green]Saved template[/] [yellow]{0}[/] ({1}x{2} from {3},{4}).",
            Markup.Escape(destPath),
            w,
            h,
            x,
            y);
        return 0;
    }
}

public sealed class TestOcrSettings : BaseConfigSettings
{
    [CommandOption("-i|--image <PATH>")]
    [Description("Path to a 1280x720 screenshot to inspect.")]
    public string ImagePath { get; init; } = string.Empty;

    [CommandOption("--export-glyphs <DIR>")]
    [Description("Optional folder to export segmented binary digit masks for custom font overrides.")]
    public string? ExportGlyphsDir { get; init; }
}

public sealed class TestOcrCommand : Command<TestOcrSettings>
{
    public override int Execute(CommandContext context, TestOcrSettings settings)
    {
        if (!File.Exists(settings.ImagePath))
        {
            AnsiConsole.MarkupLine("[red]Image file not found:[/] {0}", Markup.Escape(settings.ImagePath));
            return 1;
        }

        var config = BotConfigLoader.LoadOrCreateDefault(settings.ConfigPath);
        using var frame = Cv2.ImRead(settings.ImagePath, ImreadModes.Color);
        if (frame.Empty())
        {
            AnsiConsole.MarkupLine("[red]Failed to decode image.[/]");
            return 1;
        }

        if (frame.Cols != config.CanonicalWidth || frame.Rows != config.CanonicalHeight)
        {
            Cv2.Resize(frame, frame, new OpenCvSharp.Size(config.CanonicalWidth, config.CanonicalHeight));
        }

        using var reader = new CocDigitReader(config.DigitsDirectory);
        var rois = config.Rois;

        using var vGoldMat = Slice(frame, rois.VillageGold);
        using var vElixirMat = Slice(frame, rois.VillageElixir);
        using var vDarkMat = Slice(frame, rois.VillageDarkElixir);
        using var vBuilderMat = Slice(frame, rois.VillageBuilderCount);

        using var eGoldMat = Slice(frame, rois.EnemyGold);
        using var eElixirMat = Slice(frame, rois.EnemyElixir);
        using var eDarkMat = Slice(frame, rois.EnemyDarkElixir);

        var builders = reader.ReadBuilderCounter(vBuilderMat);
        var village = new VillageResources(
            reader.ReadNumber(vGoldMat),
            reader.ReadNumber(vElixirMat),
            reader.ReadNumber(vDarkMat),
            builders?.FreeBuilders ?? 0,
            builders?.TotalBuilders ?? 5);

        var enemy = new EnemyLoot(
            reader.ReadNumber(eGoldMat),
            reader.ReadNumber(eElixirMat),
            reader.ReadNumber(eDarkMat));

        var econDecision = EconomyPlanner.Decide(village, config.Economy);
        var matchDecision = LootEvaluator.Evaluate(enemy, nextCount: 0, config.LootFilter);

        var table = new Table()
            .Border(TableBorder.Rounded)
            .Title("[bold]OCR Readout & Decision Preview[/]")
            .AddColumn("Region")
            .AddColumn("Parsed Value");

        table.AddRow("Village Gold", village.Gold.ToString("N0"));
        table.AddRow("Village Elixir", village.Elixir.ToString("N0"));
        table.AddRow("Village Dark Elixir", village.DarkElixir.ToString("N0"));
        table.AddRow("Village Builders", builders is null ? "Unreadable" : $"{builders.Value.FreeBuilders}/{builders.Value.TotalBuilders}");
        table.AddRow("Economy Decision", $"{econDecision.Kind} ({econDecision.Currency}): {Markup.Escape(econDecision.Reason)}");
        table.AddRow("Enemy Gold", enemy.Gold.ToString("N0"));
        table.AddRow("Enemy Elixir", enemy.Elixir.ToString("N0"));
        table.AddRow("Enemy Dark Elixir", enemy.DarkElixir.ToString("N0"));
        table.AddRow("Matchmaking Decision", $"{matchDecision.Kind}: {Markup.Escape(matchDecision.Reason)}");

        AnsiConsole.Write(table);

        if (!string.IsNullOrWhiteSpace(settings.ExportGlyphsDir))
        {
            var count = reader.ExportSegmentedGlyphs(eGoldMat, Path.Combine(settings.ExportGlyphsDir, "enemy_gold"));
            count += reader.ExportSegmentedGlyphs(vBuilderMat, Path.Combine(settings.ExportGlyphsDir, "builders"));
            AnsiConsole.MarkupLine("[green]Exported {0} normalized glyph mask(s) to[/] [yellow]{1}[/].", count, Markup.Escape(settings.ExportGlyphsDir));
        }

        return 0;
    }

    private static Mat Slice(Mat src, Rect2D r)
    {
        var x = Math.Clamp(r.X, 0, src.Cols);
        var y = Math.Clamp(r.Y, 0, src.Rows);
        var w = Math.Clamp(r.Width, 0, src.Cols - x);
        var h = Math.Clamp(r.Height, 0, src.Rows - y);
        return w > 0 && h > 0 ? new Mat(src, new Rect(x, y, w, h)) : new Mat();
    }
}

public sealed class SimulateSettings : BaseConfigSettings
{
    [CommandOption("-s|--steps <COUNT>")]
    [Description("Number of FSM steps to simulate.")]
    [DefaultValue(11)]
    public int Steps { get; init; } = 11;
}

public sealed class SimulateCommand : AsyncCommand<SimulateSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, SimulateSettings settings)
    {
        var baseConfig = BotConfigLoader.LoadOrCreateDefault(settings.ConfigPath);
        var tempTemplates = Path.Combine(Path.GetTempPath(), $"autofarm-sim-{Guid.NewGuid():N}");

        try
        {
            var simConfig = baseConfig with
            {
                TemplatesDirectory = tempTemplates,
                Combat = baseConfig.Combat with { EarlyEndBattleIdleSeconds = 2 }
            };

            using var simDriver = new SimulatedDeviceDriver(tempTemplates, simConfig.Rois);
            using var detector = new ScreenDetector(tempTemplates, simConfig.TemplateMatchThreshold);
            using var digitReader = new CocDigitReader(simConfig.DigitsDirectory);
            var engine = new AutoFarmEngine(
                simConfig,
                simDriver,
                detector,
                digitReader,
                new InputHumanizer(new Random(2026)),
                new SessionScheduler(simConfig.Session, new Random(2026)));

            var logTable = new Table()
                .Border(TableBorder.Simple)
                .Title("[bold]Offline FSM Dry-Run Simulation[/]")
                .AddColumn("Step")
                .AddColumn("Screen")
                .AddColumn("Outcome")
                .AddColumn("Detail");

            EngineStepReport report = default;
            var totalSteps = Math.Max(1, settings.Steps);
            for (var i = 1; i <= totalSteps; i++)
            {
                report = await engine.RunStepAsync();
                logTable.AddRow(
                    i.ToString(),
                    report.DetectedScreen.ToString(),
                    report.Outcome.ToString(),
                    Markup.Escape(report.Detail));
            }

            AnsiConsole.Write(logTable);
            AnsiConsole.Write(RunCommand.BuildDashboardTable(engine, report, totalSteps));
            return 0;
        }
        finally
        {
            if (Directory.Exists(tempTemplates))
            {
                Directory.Delete(tempTemplates, recursive: true);
            }
        }
    }
}
