using System.ComponentModel;
using System.Reflection;
using Clara.Core.Automation;
using Clara.Core.Branding;
using Clara.Core.Config;
using Clara.Core.Intelligence;
using Clara.Core.Drivers;
using Clara.Core.Economy;
using Clara.Core.Humanizer;
using Clara.Core.Logging;
using Clara.Core.Matchmaking;
using Clara.Core.Primitives;
using Clara.Core.Scheduling;
using Clara.Core.Updating;
using Clara.Core.Vision;
using OpenCvSharp;
using Spectre.Console;
using Spectre.Console.Cli;
using Spectre.Console.Rendering;

var claraDir = InPlaceReleaseInstaller.ResolveClaraDirectory();
ClaraLog.Configure(claraDir);
InPlaceReleaseInstaller.CleanupStaleBackupFiles(claraDir);

AppDomain.CurrentDomain.UnhandledException += (_, e) =>
{
    ClaraLog.Fatal("Bootstrap", "UnhandledDomainException", e.ExceptionObject as Exception, ("isTerminating", e.IsTerminating));
    ClaraLog.Flush();
};

TaskScheduler.UnobservedTaskException += (_, e) =>
{
    ClaraLog.Error("Bootstrap", "UnobservedTaskException", e.Exception);
    e.SetObserved();
};

ClaraLog.Info(
    "Bootstrap",
    "Startup",
    ("exeDir", claraDir),
    ("cwd", Environment.CurrentDirectory),
    ("args", string.Join(" ", args)),
    ("os", Environment.OSVersion.VersionString),
    ("dotnet", Environment.Version.ToString()),
    ("interactiveStdin", !Console.IsInputRedirected));

var exitCode = 0;

try
{
    if (args.Length == 1 && (args[0] == "--version" || args[0] == "-v"))
    {
        ClaraBanner.Render(AnsiConsole.Console);
        exitCode = 0;
        return exitCode;
    }

    var app = BuildCommandApp();

    // Double-clicking clara.exe in Windows Explorer passes zero arguments; open the interactive menu instead of exiting immediately.
    if (args.Length == 0 && !Console.IsInputRedirected)
    {
        exitCode = await InteractiveLauncher.RunAsync(app);
        return exitCode;
    }

    if (args.Length == 0 || (args.Length == 1 && (args[0] == "--help" || args[0] == "-h")))
    {
        ClaraBanner.Render(AnsiConsole.Console);
    }

    exitCode = await app.RunAsync(args);
    return exitCode;
}
catch (Exception ex)
{
    ClaraLog.Fatal("Bootstrap", "FatalCrash", ex);
    AnsiConsole.MarkupLine("[red]Fatal error:[/] {0}", Markup.Escape(ex.Message));
    AnsiConsole.MarkupLine("[grey]Detailed stack trace saved to:[/] [yellow]{0}[/]", Markup.Escape(ClaraLog.ErrorLogPath));

    if (args.Length == 0 && !Console.IsInputRedirected)
    {
        AnsiConsole.MarkupLine("[grey]Press Enter to close...[/]");
        Console.ReadLine();
    }

    exitCode = 1;
    return exitCode;
}
finally
{
    ClaraLog.Info("Bootstrap", "Shutdown", ("exitCode", exitCode));
    ClaraLog.FlushAndShutdown();
}

static CommandApp BuildCommandApp()
{
    var app = new CommandApp();
    app.Configure(cfg =>
    {
        cfg.SetApplicationName(ClaraBrandInfo.CliCommand);
        cfg.SetApplicationVersion(ClaraBrandInfo.SemVer);

        cfg.SetExceptionHandler((ex, _) =>
        {
            ClaraLog.Error("CliCommand", "UnhandledCommandError", ex);
            AnsiConsole.MarkupLine("[red]Error:[/] {0}", Markup.Escape(ex.Message));
            AnsiConsole.MarkupLine("[grey]Error logged to:[/] [yellow]{0}[/]", Markup.Escape(ClaraLog.ErrorLogPath));
            return 1;
        });

        VillageCommands.Register(cfg);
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
            cal.AddCommand<CalibrateWizardCommand>("wizard")
                .WithDescription("Guided one-key calibration wizard that captures and auto-crops missing templates.");
        });

        cfg.AddCommand<TestOcrCommand>("test-ocr")
            .WithDescription("Run resource and builder OCR against a 1280x720 screenshot.");

        cfg.AddCommand<AnalyzeCommand>("analyze")
            .WithDescription("Replay or observe battle frames with local CPU inference and no game input.");

        cfg.AddCommand<SimulateCommand>("simulate")
            .WithDescription("Run an offline dry-run of the state machine, wall dump, and loot filter.");

        cfg.AddCommand<UpdateCommand>("update")
            .WithDescription("Check GitHub Releases and install newer CLARA versions in place.");

        cfg.AddCommand<VersionCommand>("version")
            .WithDescription("Display CLARA logo banner, acronym expansion, and active build version.");
    });

    return app;
}

internal static class ClaraRuntime
{
    public static string ExeDirectory => InPlaceReleaseInstaller.ResolveClaraDirectory();

    public static string ResolvePath(string path) =>
        ClaraPathResolver.ResolveRuntimePath(path, ExeDirectory);

    public static BotConfig LoadAnchoredConfig(string configOptionPath)
    {
        var resolvedPath = ResolvePath(configOptionPath);
        var loaded = BotConfigLoader.LoadOrCreateDefault(resolvedPath);
        return ClaraPathResolver.AnchorConfigDirectories(loaded, ExeDirectory);
    }

    public static string? ResolveCombatModelPath(string? cliAiModel, BotConfig config)
    {
        if (!string.IsNullOrWhiteSpace(cliAiModel))
            return cliAiModel;
        if (string.IsNullOrWhiteSpace(config.Combat.AiModelPath))
            return null;

        string[] candidates =
        [
            ResolvePath(config.Combat.AiModelPath),
            Path.Combine(ExeDirectory, "models", "village.onnx"),
            Path.Combine(Environment.CurrentDirectory, "models", "village.onnx")
        ];
        return candidates.FirstOrDefault(File.Exists);
    }
}

internal static class InteractiveLauncher
{
    public static async Task<int> RunAsync(CommandApp app)
    {
        ClaraBanner.Render(AnsiConsole.Console);
        ClaraLog.Info("Launcher", "OpenedInteractiveMenu", ("logPath", ClaraLog.MainLogPath));

        try
        {
            var initialConfig = ClaraRuntime.LoadAnchoredConfig("config/appsettings.json");
            if (initialConfig.AutoUpdate.Enabled)
            {
                var updated = await UpdateWorkflow.CheckPromptAndInstallAsync(
                    initialConfig,
                    explicitCommand: false,
                    checkOnly: false,
                    autoConfirmYes: false,
                    relaunchArgsOnInstall: []);
                if (updated)
                {
                    return 0;
                }
            }
        }
        catch (Exception ex)
        {
            ClaraLog.Warn("Launcher", "StartupUpdateCheckWarning", ("reason", ex.Message));
        }

        while (true)
        {
            var choice = AnsiConsole.Prompt(
                new SelectionPrompt<string>()
                    .Title("[bold gold1]Select CLARA action:[/]")
                    .HighlightStyle(new Style(Color.Gold1))
                    .AddChoices(
                        "1. Start Auto-Farming (clara run)",
                        "2. Check UI Template Calibration (clara calibrate check)",
                        "3. Guided 1-Enter Calibration Wizard (clara calibrate wizard)",
                        "4. Capture Clash of Clans Window (clara capture)",
                        "5. Check / Install Updates (clara update)",
                        "6. Run Offline State-Machine Simulation (clara simulate)",
                        "7. Exit",
                        "8. Background Farming (clara run --background)"));

            ClaraLog.Info("Launcher", "MenuSelection", ("choice", choice));

            string[] mappedArgs = choice[0] switch
            {
                '1' => ["run", "--skip-update-check"],
                '8' => ["run", "--background", "--skip-update-check"],
                '2' => ["calibrate", "check"],
                '3' => ["calibrate", "wizard"],
                '4' => ["capture"],
                '5' => ["update"],
                '6' => ["simulate", "--steps", "11"],
                _ => []
            };

            if (mappedArgs.Length == 0)
            {
                ClaraLog.Info("Launcher", "UserExitedMenu");
                return 0;
            }

            try
            {
                var code = await app.RunAsync(mappedArgs);
                ClaraLog.Info("Launcher", "ActionFinished", ("args", string.Join(" ", mappedArgs)), ("exitCode", code));
                if (code != 0)
                {
                    AnsiConsole.MarkupLine(
                        "[yellow]Command exited with code {0}. Log file:[/] [grey]{1}[/]",
                        code,
                        Markup.Escape(ClaraLog.MainLogPath));
                }
            }
            catch (Exception ex)
            {
                ClaraLog.Error("Launcher", "ActionException", ex, ("args", string.Join(" ", mappedArgs)));
                AnsiConsole.MarkupLine("[red]Error:[/] {0}", Markup.Escape(ex.Message));
                AnsiConsole.MarkupLine("[grey]Details saved to:[/] [yellow]{0}[/]", Markup.Escape(ClaraLog.ErrorLogPath));
            }

            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine("[grey]Press Enter to return to CLARA menu...[/]");
            Console.ReadLine();
        }
    }
}

internal static class UpdateWorkflow
{
    public static async Task<bool> CheckPromptAndInstallAsync(
        BotConfig config,
        bool explicitCommand,
        bool checkOnly,
        bool autoConfirmYes,
        IReadOnlyList<string>? relaunchArgsOnInstall,
        CancellationToken cancellationToken = default)
    {
        using var checkHttp = GitHubReleaseUpdater.CreateDefaultClient(
            TimeSpan.FromSeconds(Math.Max(2, config.AutoUpdate.CheckTimeoutSeconds)));
        var updater = new GitHubReleaseUpdater(checkHttp);
        var check = await updater.CheckLatestAsync(config.AutoUpdate.Repository, ClaraBrandInfo.SemVer, cancellationToken);

        if (!check.IsUpdateAvailable || check.Release is not { } release)
        {
            if (explicitCommand)
            {
                AnsiConsole.MarkupLine("[green]{0}[/]", Markup.Escape(check.StatusMessage));
            }

            return false;
        }

        var installDir = ClaraRuntime.ExeDirectory;
        var sizeMb = release.AssetSizeBytes > 0 ? $"{release.AssetSizeBytes / 1024.0 / 1024.0:F1} MB" : "unknown size";

        var panelBody = new Rows(
            new Markup($"[bold gold1]New version available:[/] [grey]v{check.CurrentVersion}[/] -> [bold green]v{release.Version}[/]"),
            new Markup($"[grey]Package           :[/] {Markup.Escape(release.AssetName)} ({sizeMb})"),
            new Markup($"[grey]Install directory :[/] [yellow]{Markup.Escape(installDir)}[/]"),
            new Markup($"[grey]Release page      :[/] {Markup.Escape(release.ReleasePageUrl)}"));

        AnsiConsole.Write(
            new Panel(panelBody)
                .Header("[bold gold1] CLARA Update Notification [/]")
                .Border(BoxBorder.Rounded)
                .BorderColor(Color.Gold1));

        if (checkOnly)
        {
            return false;
        }

        bool confirmed;
        if (autoConfirmYes)
        {
            confirmed = true;
        }
        else if (Console.IsInputRedirected)
        {
            ClaraLog.Info("UpdateWorkflow", "SkippedNonInteractive", ("latest", release.Version));
            AnsiConsole.MarkupLine(
                "[yellow]Non-interactive terminal detected; skipping confirmation prompt. Run 'clara update --yes' to update unattended.[/]");
            return false;
        }
        else
        {
            confirmed = AnsiConsole.Confirm(
                $"Download and install CLARA v{release.Version} in [yellow]{Markup.Escape(installDir)}[/] now?",
                defaultValue: true);
        }

        ClaraLog.Info("UpdateWorkflow", "UserConfirmation", ("confirmed", confirmed), ("targetVersion", release.Version));
        if (!confirmed)
        {
            AnsiConsole.MarkupLine("[grey]Update skipped by user.[/]");
            return false;
        }

        var activeExe = !string.IsNullOrWhiteSpace(Environment.ProcessPath)
            ? Path.GetFileName(Environment.ProcessPath)
            : "clara.exe";

        using var downloadHttp = GitHubReleaseUpdater.CreateDefaultClient(TimeSpan.FromMinutes(5));
        var installer = new InPlaceReleaseInstaller(downloadHttp);
        UpdateInstallReport report = default;

        await AnsiConsole.Progress()
            .AutoClear(false)
            .StartAsync(async ctx =>
            {
                var task = ctx.AddTask($"[gold1]Downloading {Markup.Escape(release.AssetName)}[/]", maxValue: 100);
                var progress = new Progress<double>(p => task.Value = Math.Clamp(p * 100.0, 0.0, 100.0));
                report = await installer.DownloadAndInstallAsync(release, installDir, activeExe, progress, cancellationToken);
                task.Value = 100;
            });

        AnsiConsole.MarkupLine(
            "[green]Installed CLARA v{0}[/] in [yellow]{1}[/] ({2} files updated; user config and calibrated templates preserved).",
            release.Version,
            Markup.Escape(report.InstallDirectory),
            report.FilesUpdated);

        if (relaunchArgsOnInstall is not null)
        {
            var forwarded = relaunchArgsOnInstall.Count > 0
                ? relaunchArgsOnInstall.Concat(["--skip-update-check"]).ToList()
                : new List<string>();
            ClaraLog.Info("UpdateWorkflow", "RelaunchingUpdatedBinary", ("exe", activeExe), ("args", string.Join(" ", forwarded)));
            AnsiConsole.MarkupLine("[green]Relaunching updated CLARA v{0}...[/]", release.Version);
            InPlaceReleaseInstaller.ScheduleDeferredSwapAndRelaunch(
                report.InstallDirectory,
                activeExe,
                forwarded,
                report.DeferredExecutableSwapPending);
        }

        return true;
    }
}

internal static class ClaraBanner
{
    private const string EmbeddedLogoResource = "Clara.Branding.clara-cli.png";

    public static void Render(IAnsiConsole console)
    {
        var logoRenderable = TryBuildHalfBlockLogo(console.Profile.Capabilities.Ansi, width: 26, height: 24);
        var infoMarkup = new Rows(
            new Markup($"[bold gold1]{ClaraBrandInfo.Acronym}[/] [orchid1]v{Markup.Escape(ClaraBrandInfo.SemVer)}[/]"),
            new Markup($"[bold white]{Markup.Escape(ClaraBrandInfo.Expansion)}[/]"),
            new Text(string.Empty),
            new Markup("[grey]Target  :[/] Google Play Games PC (1280x720)"),
            new Markup("[grey]Economy :[/] See config/appsettings.json for wall and building rules"),
            new Markup("[grey]Combat  :[/] Collector ring + early loot-stall exit"),
            new Markup("[grey]Safety  :[/] Global [yellow]F10[/] kill-switch & session breaks"),
            new Markup($"[grey]Logs    :[/] {Markup.Escape(ClaraLog.MainLogPath)}"),
            new Markup($"[grey]Build   :[/] {Markup.Escape(ClaraBrandInfo.ShortInformationalVersion)} (.NET {Environment.Version})"));

        var infoPanel = new Panel(infoMarkup)
            .Border(BoxBorder.Rounded)
            .BorderColor(Color.Gold1)
            .Header($"[bold gold1] {ClaraBrandInfo.Acronym} [/]")
            .Padding(2, 0);

        if (logoRenderable is not null)
        {
            var layout = new Grid();
            layout.AddColumn(new GridColumn().NoWrap().PadRight(2));
            layout.AddColumn(new GridColumn());
            layout.AddRow(logoRenderable, infoPanel);
            console.Write(layout);
        }
        else
        {
            console.Write(infoPanel);
        }

        console.WriteLine();
    }

    private static IRenderable? TryBuildHalfBlockLogo(bool ansiSupported, int width, int height)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(EmbeddedLogoResource);
        if (stream is null)
        {
            return null;
        }

        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        var evenHeight = height % 2 == 0 ? height : height + 1;
        var grid = ClaraBrandInfo.DecodeLogoGrid(ms.ToArray(), width, evenHeight);

        var rows = new List<IRenderable>(evenHeight / 2);
        for (var y = 0; y < evenHeight; y += 2)
        {
            var sb = new System.Text.StringBuilder(width * 32);
            for (var x = 0; x < width; x++)
            {
                var top = grid[y, x];
                var bot = grid[y + 1, x];
                if (ansiSupported)
                {
                    sb.Append($"[rgb({top.R},{top.G},{top.B}) on rgb({bot.R},{bot.G},{bot.B})]\u2580[/]");
                }
                else
                {
                    var lum = ((top.R + bot.R) * 299 + (top.G + bot.G) * 587 + (top.B + bot.B) * 114) / 2000;
                    var glyph = lum switch
                    {
                        >= 175 => '\u2588',
                        >= 120 => '\u2593',
                        >= 70 => '\u2592',
                        >= 32 => '\u2591',
                        _ => ' '
                    };
                    sb.Append(glyph);
                }
            }

            rows.Add(ansiSupported ? new Markup(sb.ToString()) : new Text(sb.ToString()));
        }

        return new Rows(rows);
    }
}

public sealed class VersionCommand : Command
{
    public override int Execute(CommandContext context, CancellationToken cancellationToken)
    {
        ClaraLog.Info("CliCommand", "Version");
        ClaraBanner.Render(AnsiConsole.Console);
        return 0;
    }
}

public class BaseConfigSettings : CommandSettings
{
    [CommandOption("-c|--config <PATH>")]
    [Description("Path to BotConfig JSON file.")]
    [DefaultValue("config/appsettings.json")]
    public string ConfigPath { get; init; } = "config/appsettings.json";
}

public sealed class UpdateSettings : BaseConfigSettings
{
    [CommandOption("--check-only")]
    [Description("Only check GitHub Releases and print availability without installing.")]
    [DefaultValue(false)]
    public bool CheckOnly { get; init; }

    [CommandOption("-y|--yes")]
    [Description("Confirm installation automatically without an interactive prompt.")]
    [DefaultValue(false)]
    public bool AutoYes { get; init; }
}

public sealed class UpdateCommand : AsyncCommand<UpdateSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, UpdateSettings settings, CancellationToken cancellationToken)
    {
        ClaraLog.Info("CliCommand", "Update", ("checkOnly", settings.CheckOnly), ("autoYes", settings.AutoYes));
        ClaraBanner.Render(AnsiConsole.Console);
        var config = ClaraRuntime.LoadAnchoredConfig(settings.ConfigPath);
        await UpdateWorkflow.CheckPromptAndInstallAsync(
            config,
            explicitCommand: true,
            checkOnly: settings.CheckOnly,
            autoConfirmYes: settings.AutoYes,
            relaunchArgsOnInstall: null);
        return 0;
    }
}

public sealed class RunSettings : BaseConfigSettings
{
    [CommandOption("--max-raids <COUNT>")]
    [Description("Stop at home after this many raids. Zero means unlimited.")]
    public int MaxRaids { get; init; }

    [CommandOption("--background")]
    [Description("Use passive capture and window messages only. Keep Clash open and unminimized.")]
    public bool Background { get; init; }

    [CommandOption("--record-frames")]
    [Description("Save PNGs of game captures under logs for replay. Requires --max-steps.")]
    public bool RecordFrames { get; init; }

    [CommandOption("--ai-model <PATH>")]
    [Description("Enable tactical analysis during farming using a local ONNX file.")]
    public string? AiModel { get; init; }

    [CommandOption("--cast-spells")]
    [Description("Opt in to experimental spell taps during active raids. Requires --ai-model.")]
    public bool CastSpells { get; init; }

    [CommandOption("--max-steps <COUNT>")]
    [Description("Optional step cap (0 runs until stopped with F10 or Ctrl+C).")]
    [DefaultValue(0)]
    public int MaxSteps { get; init; }

    [CommandOption("--skip-update-check")]
    [Description("Skip startup GitHub Release check (used automatically after self-update relaunch).")]
    [DefaultValue(false)]
    public bool SkipUpdateCheck { get; init; }
}

public sealed class RunCommand : AsyncCommand<RunSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, RunSettings settings, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(settings.MaxRaids);
        ArgumentOutOfRangeException.ThrowIfNegative(settings.MaxSteps);
        if (settings.RecordFrames && settings.MaxSteps <= 0)
            throw new ArgumentException("--record-frames requires a positive --max-steps");
        ClaraLog.Info("CliCommand", "RunStart", ("config", settings.ConfigPath), ("maxSteps", settings.MaxSteps));
        ClaraBanner.Render(AnsiConsole.Console);

        var config = ClaraRuntime.LoadAnchoredConfig(settings.ConfigPath);
        var combatModelPath = ClaraRuntime.ResolveCombatModelPath(settings.AiModel, config);
        if (settings.CastSpells && combatModelPath == null)
            throw new ArgumentException("--cast-spells requires --ai-model or an available combat ONNX model.");

        if (config.AutoUpdate.Enabled && !settings.SkipUpdateCheck && !settings.Background)
        {
            var forwardArgs = new List<string> { "run", "--config", settings.ConfigPath };
            if (settings.MaxRaids > 0) forwardArgs.AddRange(["--max-raids", settings.MaxRaids.ToString()]);
            if (settings.RecordFrames) forwardArgs.Add("--record-frames");
            if (settings.AiModel != null) forwardArgs.AddRange(["--ai-model",Path.GetFullPath(settings.AiModel)]);
            if (settings.CastSpells) forwardArgs.Add("--cast-spells");
            if (settings.MaxSteps > 0)
            {
                forwardArgs.Add("--max-steps");
                forwardArgs.Add(settings.MaxSteps.ToString());
            }

            var updatedAndRelaunched = await UpdateWorkflow.CheckPromptAndInstallAsync(
                config,
                explicitCommand: false,
                checkOnly: false,
                autoConfirmYes: false,
                relaunchArgsOnInstall: forwardArgs);

            if (updatedAndRelaunched)
            {
                return 0;
            }
        }

        using var detector = new ScreenDetector(config.TemplatesDirectory, config.TemplateMatchThreshold);

        var missing = detector.GetMissingTemplates();
        if (missing.Count > 0)
        {
            ClaraLog.Warn(
                "RunCommand",
                "MissingRequiredTemplates",
                ("templatesDir", config.TemplatesDirectory),
                ("missing", string.Join(",", missing)));

            AnsiConsole.MarkupLine("[red]Missing required UI templates in[/] [yellow]{0}[/]:", Markup.Escape(config.TemplatesDirectory));
            foreach (var file in missing)
            {
                AnsiConsole.MarkupLine("  - [yellow]{0}[/]", Markup.Escape(file));
            }

            AnsiConsole.MarkupLine(
                "Capture a baseline frame first with [green]clara capture[/], then crop templates with [green]clara calibrate crop[/].");
            return 2;
        }

        var humanizer = new InputHumanizer();
        Action<Mat>? record = null;
        if (settings.RecordFrames)
        {
            var folder = Path.Combine(config.LogsDirectory,$"raid-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{Environment.ProcessId}");
            Directory.CreateDirectory(folder);
            Console.WriteLine($"Replay directory {folder}");
            int index = 0;
            record = frame =>
            {
                var file = Path.Combine(folder,$"raw{index++:D4}.png");
                if (!Cv2.ImWrite(file,frame)) throw new IOException("Could not record frame.");
                ClaraLog.Debug("RunCommand","FrameRecorded",("image",file));
            };
        }
        var driver = new Win32GpgDriver(config, humanizer) { FrameRecorder = record, Background = settings.Background };
        var window = driver.FindWindowOrThrow();

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        ConsoleCancelEventHandler cancelHandler = (_, e) =>
        {
            e.Cancel = true;
            ClaraLog.Warn("RunCommand", "CtrlCInterrupt");
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Run loop already exited while Ctrl+C was being dispatched.
            }
        };
        Console.CancelKeyPress += cancelHandler;

        try
        {
            using var hotkey = new Win32HotkeyMonitor(() => cts.Cancel());
            hotkey.Start();

            using var digitReader = new CocDigitReader(config.DigitsDirectory);
            var scheduler = new SessionScheduler(config.Session);
            var castSpells = settings.CastSpells || config.Combat.CastSpells;
            using var model = combatModelPath == null ? null : new VillageDetector(combatModelPath);
            if (model?.IsHomeModel == true)
                throw new ArgumentException("--ai-model expects a combat model. The home model loads automatically.");
            if (combatModelPath == null && !string.IsNullOrWhiteSpace(config.Combat.AiModelPath))
                ClaraLog.Warn("RunCommand", "CombatModelNotFound", ("configured", config.Combat.AiModelPath));
            var reviews = settings.RecordFrames ? new ReviewQueue(config.LogsDirectory) : null;
            var tactical = model == null ? null : new TacticalCombat(model,detector,digitReader,driver,castSpells) { Reviews = reviews };
            using var home = HomeVision.Load(Path.Combine(config.TemplatesDirectory, "..", "home.onnx"));
            var engine = new AutoFarmEngine(config, driver, detector, digitReader, humanizer, scheduler,
                tactical: tactical, maxRaids: settings.MaxRaids, home: home, reviews: reviews, analytics: config.LogsDirectory);

            ClaraLog.Info(
                "RunCommand",
                "AttachedToWindow",
                ("title", window.Title),
                ("width", window.ClientScreenBounds.Width),
                ("height", window.ClientScreenBounds.Height),
                ("f10Registered", hotkey.IsRegistered),
                ("tacticalModel", combatModelPath ?? "disabled"),
                ("castSpells", tactical != null && castSpells));

            AnsiConsole.MarkupLine(
                "[green]Attached to window[/] '{0}' ({1}x{2}). Global F10 kill-switch: [yellow]{3}[/]. Tactical AI: [yellow]{4}[/].",
                Markup.Escape(window.Title),
                window.ClientScreenBounds.Width,
                window.ClientScreenBounds.Height,
                hotkey.IsRegistered ? "active" : "unavailable (use Ctrl+C)",
                tactical == null ? "off" : (castSpells ? "on (auto-spells)" : "observe-only"));

            var step = 0;
            var progress = settings.Background ? new BackgroundProgress() : null;
            if (settings.Background) AnsiConsole.MarkupLine("[green]Background mode active. Foreground input disabled.[/]");
            EngineStepReport lastReport = new(EngineStepOutcome.UnknownScreenWaiting, GameScreen.Unknown, "Starting...");

            try
            {
                if (Console.IsOutputRedirected)
                {
                    while (!cts.IsCancellationRequested)
                    {
                        lastReport = await engine.RunStepAsync(cts.Token);
                        progress?.Check(lastReport.Outcome);
                        step++;
                        AnsiConsole.MarkupLine(
                            "[grey]Step {0}[/] [yellow]{1}[/] -> [green]{2}[/]: {3}",
                            step,
                            lastReport.DetectedScreen,
                            lastReport.Outcome,
                            Markup.Escape(lastReport.Detail));

                        if (lastReport.StopRun || (settings.MaxSteps > 0 && step >= settings.MaxSteps))
                        {
                            ClaraLog.Info("RunCommand", lastReport.StopRun ? lastReport.Outcome.ToString() : "ReachedMaxSteps", ("steps", step));
                            break;
                        }
                    }
                }
                else
                {
                    await AnsiConsole.Live(BuildDashboardTable(engine, lastReport, step))
                        .AutoClear(false)
                        .StartAsync(async liveCtx =>
                        {
                            while (!cts.IsCancellationRequested)
                            {
                                lastReport = await engine.RunStepAsync(cts.Token);
                                progress?.Check(lastReport.Outcome);
                                step++;
                                liveCtx.UpdateTarget(BuildDashboardTable(engine, lastReport, step));
                                liveCtx.Refresh();

                                if (lastReport.StopRun || (settings.MaxSteps > 0 && step >= settings.MaxSteps))
                                {
                                    ClaraLog.Info("RunCommand", lastReport.StopRun ? lastReport.Outcome.ToString() : "ReachedMaxSteps", ("steps", step));
                                    break;
                                }
                            }
                        });
                }
            }
            catch (OperationCanceledException)
            {
                ClaraLog.Info("RunCommand", "StoppedByUser", ("stepsCompleted", step));
                AnsiConsole.MarkupLine("[yellow]CLARA stopped by user interrupt (F10 / Ctrl+C).[/]");
            }

            return lastReport.StopRun && lastReport.Outcome != EngineStepOutcome.RaidLimitReached ? 3 : 0;
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
        }
    }

    internal static Table BuildDashboardTable(AutoFarmEngine engine, EngineStepReport report, int stepCount)
    {
        var now = DateTimeOffset.UtcNow;
        var session = engine.GetSessionStatus();
        var res = engine.Stats.LastVillageResources;

        var table = new Table()
            .Border(TableBorder.Rounded)
            .Title($"[bold gold1]{ClaraBrandInfo.Acronym} v{Markup.Escape(ClaraBrandInfo.SemVer)} Live Telemetry (F10 to Stop)[/]")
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
            res.ToString());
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
    [CommandOption("--background")]
    [Description("Capture without restoring the game or changing window focus.")]
    public bool Background { get; init; }

    [CommandOption("-o|--out <PATH>")]
    [Description("Output PNG path for the normalized 1280x720 screenshot.")]
    [DefaultValue("logs/capture.png")]
    public string OutputPath { get; init; } = "logs/capture.png";
}

public sealed class CaptureCommand : Command<CaptureSettings>
{
    public override int Execute(CommandContext context, CaptureSettings settings, CancellationToken cancellationToken)
    {
        var config = ClaraRuntime.LoadAnchoredConfig(settings.ConfigPath);
        var outputPath = ClaraPathResolver.ResolveFromExeDirectory(settings.OutputPath, ClaraRuntime.ExeDirectory);
        ClaraLog.Info("CliCommand", "CaptureStart", ("outputPath", outputPath));

        var driver = new Win32GpgDriver(config) { Background = settings.Background };
        var window = driver.FindWindowOrThrow();

        using var frame = driver.CaptureFrame();
        var outDir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(outDir))
        {
            Directory.CreateDirectory(outDir);
        }

        Cv2.ImWrite(outputPath, frame);
        ClaraLog.Info(
            "CliCommand",
            "CaptureSaved",
            ("windowTitle", window.Title),
            ("clientW", window.ClientScreenBounds.Width),
            ("clientH", window.ClientScreenBounds.Height),
            ("outputPath", outputPath));

        AnsiConsole.MarkupLine(
            "[green]Captured[/] '{0}' (client {1}x{2} normalized to {3}x{4}) -> [yellow]{5}[/]",
            Markup.Escape(window.Title),
            window.ClientScreenBounds.Width,
            window.ClientScreenBounds.Height,
            frame.Cols,
            frame.Rows,
            Markup.Escape(outputPath));
        return 0;
    }
}

public sealed class CalibrateCheckCommand : Command<BaseConfigSettings>
{
    public override int Execute(CommandContext context, BaseConfigSettings settings, CancellationToken cancellationToken)
    {
        var config = ClaraRuntime.LoadAnchoredConfig(settings.ConfigPath);
        Directory.CreateDirectory(config.TemplatesDirectory);
        Directory.CreateDirectory(config.DigitsDirectory);

        var table = new Table()
            .Border(TableBorder.Rounded)
            .Title($"[bold gold1]{ClaraBrandInfo.Acronym} UI Template Calibration Status[/]")
            .AddColumn("Template File")
            .AddColumn("Role")
            .AddColumn("Status");

        var readyRequired = 0;
        foreach (var file in ScreenTemplateNames.CoreTemplates)
        {
            var exists = File.Exists(Path.Combine(config.TemplatesDirectory, file));
            if (exists)
            {
                readyRequired++;
            }

            table.AddRow(file, "Required", exists ? "[green]Ready[/]" : "[red]Missing[/]");
        }

        string[] optional =
        [
            ScreenTemplateNames.SurrenderButton,
            ScreenTemplateNames.PickRewardBanner,
            ScreenTemplateNames.DisconnectPopup,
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
        ClaraLog.Info(
            "CliCommand",
            "CalibrateCheck",
            ("templatesDir", config.TemplatesDirectory),
            ("readyRequired", readyRequired),
            ("totalRequired", ScreenTemplateNames.CoreTemplates.Count),
            ("customDigits", customDigits));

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
    public override int Execute(CommandContext context, CalibrateCropSettings settings, CancellationToken cancellationToken)
    {
        var imagePath = ClaraRuntime.ResolvePath(settings.ImagePath);
        if (!File.Exists(imagePath))
        {
            ClaraLog.Warn("CalibrateCrop", "ImageNotFound", ("path", imagePath));
            AnsiConsole.MarkupLine("[red]Image file not found:[/] {0}", Markup.Escape(imagePath));
            return 1;
        }

        if (string.IsNullOrWhiteSpace(settings.TemplateName) || settings.Width <= 0 || settings.Height <= 0)
        {
            AnsiConsole.MarkupLine("[red]Provide --name and positive --width / --height values.[/]");
            return 1;
        }

        var config = ClaraRuntime.LoadAnchoredConfig(settings.ConfigPath);
        using var src = Cv2.ImRead(imagePath, ImreadModes.Color);
        if (src.Empty())
        {
            ClaraLog.Warn("CalibrateCrop", "ImageDecodeFailed", ("path", imagePath));
            AnsiConsole.MarkupLine("[red]Failed to decode image:[/] {0}", Markup.Escape(imagePath));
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

        ClaraLog.Info("CalibrateCrop", "TemplateSaved", ("dest", destPath), ("x", x), ("y", y), ("w", w), ("h", h));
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

public sealed class CalibrateWizardCommand : Command<BaseConfigSettings>
{
    private readonly record struct WizardTarget(
        string TemplateFile,
        string ScreenPrompt,
        Rect2D CanonicalCrop);

    public override int Execute(CommandContext context, BaseConfigSettings settings, CancellationToken cancellationToken)
    {
        var config = ClaraRuntime.LoadAnchoredConfig(settings.ConfigPath);
        Directory.CreateDirectory(config.TemplatesDirectory);
        var driver = new Win32GpgDriver(config);

        WizardTarget[] targets =
        [
            new(ScreenTemplateNames.AttackButton, "Home Village (yellow Battle sword button visible bottom-left)", new(108, 620, 74, 78)),
            new(ScreenTemplateNames.FindMatchButton, "Battle Menu (yellow Find a Match button visible on left card)", new(152, 492, 162, 28)),
            new(ScreenTemplateNames.ArmyAttackButton, "My Army Modal (green Attack! button visible bottom-right)", new(1004, 606, 186, 38)),
            new(ScreenTemplateNames.BuilderMenuHeader, "Buildings & Heroes Drawer (tap Build bottom-right)", new(1036, 56, 164, 32)),
            new(ScreenTemplateNames.WallUpgradeRow, "Buildings & Heroes Drawer with 'Wall x ...' row visible", new(1016, 544, 48, 22)),
            new(ScreenTemplateNames.NextBaseButton, "Enemy Scout Screen (yellow Next button visible bottom-right)", new(1126, 518, 114, 52)),
            new(ScreenTemplateNames.EndBattleButton, "Enemy Scout Screen (red End Battle button visible bottom-left)", new(96, 536, 118, 36)),
            new(ScreenTemplateNames.ReturnHomeButton, "Battle Summary Screen (green Return Home button bottom-center)", new(570, 610, 140, 42)),
            new(ScreenTemplateNames.UpgradeGoldButton, "Wall Selected in Village (Gold upgrade button visible at bottom bar)", new(675, 588, 72, 44)),
            new(ScreenTemplateNames.UpgradeElixirButton, "Wall Selected in Village (Elixir upgrade button visible at bottom bar)", new(775, 588, 72, 44))
        ];

        var missingTargets = targets
            .Where(t => !File.Exists(Path.Combine(config.TemplatesDirectory, t.TemplateFile)))
            .ToList();

        if (missingTargets.Count == 0)
        {
            AnsiConsole.MarkupLine("[green]All core templates are already calibrated in[/] [yellow]{0}[/].", Markup.Escape(config.TemplatesDirectory));
            return 0;
        }

        AnsiConsole.MarkupLine(
            "[bold gold1]CLARA Guided Calibration Wizard[/] ({0} missing template(s)). Switch to each screen in Clash of Clans and press Enter.",
            missingTargets.Count);

        foreach (var target in missingTargets)
        {
            AnsiConsole.MarkupLine(
                "\n[yellow]Next:[/] {0} -> [bold]{1}[/]",
                Markup.Escape(target.ScreenPrompt),
                Markup.Escape(target.TemplateFile));

            if (!AnsiConsole.Confirm("Capture this template now? (Choose No to skip)", defaultValue: true))
            {
                continue;
            }

            using var frame = driver.CaptureFrame();
            var r = target.CanonicalCrop;
            using var crop = new Mat(frame, new Rect(r.X, r.Y, r.Width, r.Height));
            var dest = Path.Combine(config.TemplatesDirectory, target.TemplateFile);
            Cv2.ImWrite(dest, crop);
            ClaraLog.Info("CalibrateWizard", "CapturedTemplate", ("file", target.TemplateFile), ("dest", dest));
            AnsiConsole.MarkupLine("[green]Saved[/] [yellow]{0}[/].", Markup.Escape(dest));
        }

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
    public override int Execute(CommandContext context, TestOcrSettings settings, CancellationToken cancellationToken)
    {
        var imagePath = ClaraRuntime.ResolvePath(settings.ImagePath);
        if (!File.Exists(imagePath))
        {
            ClaraLog.Warn("TestOcr", "ImageNotFound", ("path", imagePath));
            AnsiConsole.MarkupLine("[red]Image file not found:[/] {0}", Markup.Escape(imagePath));
            return 1;
        }

        var config = ClaraRuntime.LoadAnchoredConfig(settings.ConfigPath);
        using var frame = Cv2.ImRead(imagePath, ImreadModes.Color);
        if (frame.Empty())
        {
            ClaraLog.Warn("TestOcr", "ImageDecodeFailed", ("path", imagePath));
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

        using var detector = new ScreenDetector(config.TemplatesDirectory, config.TemplateMatchThreshold);
        var screen = detector.Detect(frame).Screen;
        var table = new Table()
            .Border(TableBorder.Rounded)
            .Title($"[bold gold1]{ClaraBrandInfo.Acronym} OCR Readout & Decision Preview[/]")
            .AddColumn("Region")
            .AddColumn("Parsed Value");
        table.AddRow("Screen", screen.ToString());

        long? Counter(string name, Mat crop, bool enemy = false, bool tinted = false)
        {
            var result = reader.InspectCounter(crop, screen, enemy, tinted);
            table.AddRow(name, result.Value?.ToString("N0") ?? result.Status);
            return result.Value;
        }

        if (screen == GameScreen.HomeVillage)
        {
            var gold = Counter("Village Gold", vGoldMat);
            var elixir = Counter("Village Elixir", vElixirMat);
            var dark = Counter("Village Dark Elixir", vDarkMat);
            var builders = reader.ReadBuilderCounter(vBuilderMat);
            table.AddRow("Village Builders", builders is { } b ? $"{b.FreeBuilders}/{b.TotalBuilders}" : "Unreadable");
            if (gold is long g && elixir is long e && dark is long d && builders is { } count)
            {
                var village = new VillageResources(g, e, d, count.FreeBuilders, count.TotalBuilders,
                    StorageBars.BothFull(vGoldMat, vElixirMat, g, e));
                var decision = EconomyPlanner.Decide(village, config.Economy);
                table.AddRow("Economy Decision", $"{decision.Kind} ({decision.Currency}): {Markup.Escape(decision.Reason)}");
            }
        }
        else if (screen is GameScreen.EnemyBaseScout or GameScreen.ActiveCombat)
        {
            var gold = Counter("Enemy Gold", eGoldMat, true, true);
            var elixir = Counter("Enemy Elixir", eElixirMat, true, true);
            var dark = Counter("Enemy Dark Elixir", eDarkMat, true);
            if (screen == GameScreen.EnemyBaseScout && gold is long g && elixir is long e && dark is long d)
            {
                var decision = LootEvaluator.Evaluate(new EnemyLoot(g, e, d), 0, config.LootFilter);
                table.AddRow("Matchmaking Decision", $"{decision.Kind}: {Markup.Escape(decision.Reason)}");
            }
        }
        else
        {
            table.AddRow("Counters", "Unavailable on this screen");
        }
        ClaraLog.Info("TestOcr", "ScreenReadout", ("screen", screen));
        AnsiConsole.Write(table);

        if (!string.IsNullOrWhiteSpace(settings.ExportGlyphsDir))
        {
            var exportRoot = ClaraPathResolver.ResolveFromExeDirectory(settings.ExportGlyphsDir, ClaraRuntime.ExeDirectory);
            var count = reader.ExportSegmentedGlyphs(vGoldMat, Path.Combine(exportRoot, "village_gold"));
            count += reader.ExportSegmentedGlyphs(vElixirMat, Path.Combine(exportRoot, "village_elixir"));
            count += reader.ExportSegmentedGlyphs(vDarkMat, Path.Combine(exportRoot, "village_dark"));
            count += reader.ExportSegmentedGlyphs(vBuilderMat, Path.Combine(exportRoot, "builders"));
            count += reader.ExportSegmentedGlyphs(eGoldMat, Path.Combine(exportRoot, "enemy_gold"));
            ClaraLog.Info("TestOcr", "ExportedGlyphs", ("count", count), ("dir", exportRoot));
            AnsiConsole.MarkupLine("[green]Exported {0} normalized glyph mask(s) to[/] [yellow]{1}[/].", count, Markup.Escape(exportRoot));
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
    public override async Task<int> ExecuteAsync(CommandContext context, SimulateSettings settings, CancellationToken cancellationToken)
    {
        ClaraLog.Info("CliCommand", "SimulateStart", ("steps", settings.Steps));
        ClaraBanner.Render(AnsiConsole.Console);

        var baseConfig = ClaraRuntime.LoadAnchoredConfig(settings.ConfigPath);
        var tempTemplates = Path.Combine(Path.GetTempPath(), $"clara-sim-{Guid.NewGuid():N}");

        try
        {
            var simConfig = baseConfig with
            {
                TemplatesDirectory = tempTemplates,
                Economy = baseConfig.Economy with { MaxWallsPerDrainSession = 1, RequireBothStoragesFullForWalls = true },
                Combat = baseConfig.Combat with { EarlyEndBattleIdleSeconds = 2 }
            };

            using var simDriver = new SimulatedDeviceDriver(tempTemplates, simConfig.Rois);
            using var detector = new ScreenDetector(tempTemplates, simConfig.TemplateMatchThreshold);
            // Simulator renders synthetic OpenCV Hershey digits, so use the built-in glyph bank rather than CoC font overrides.
            using var digitReader = new CocDigitReader();
            var engine = new AutoFarmEngine(
                simConfig,
                simDriver,
                detector,
                digitReader,
                new InputHumanizer(new Random(2026)),
                new SessionScheduler(simConfig.Session, new Random(2026)));

            var logTable = new Table()
                .Border(TableBorder.Simple)
                .Title($"[bold gold1]{ClaraBrandInfo.Acronym} Offline FSM Dry-Run Simulation[/]")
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
            ClaraLog.Info(
                "CliCommand",
                "SimulateComplete",
                ("steps", totalSteps),
                ("raids", engine.Stats.RaidsCompleted),
                ("walls", engine.Stats.WallsUpgraded),
                ("buildings", engine.Stats.BuildingsUpgraded));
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
