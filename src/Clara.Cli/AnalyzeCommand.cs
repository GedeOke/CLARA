using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Clara.Core.Drivers;
using Clara.Core.Humanizer;
using Clara.Core.Intelligence;
using Clara.Core.Vision;
using OpenCvSharp;
using Spectre.Console.Cli;

public sealed class AnalyzeSettings : BaseConfigSettings
{
    [CommandOption("--model <PATH>"), Description("Local ONNX model with CLARA label metadata.")]
    public string Model { get; init; } = "";

    [CommandOption("--input <PATH>"), Description("One PNG or a folder of sequential PNG captures.")]
    public string? Input { get; init; }

    [CommandOption("--live"), Description("Observe Google Play Games without sending input.")]
    public bool Live { get; init; }

    [CommandOption("--limit <COUNT>"), DefaultValue(30)]
    public int Limit { get; init; } = 30;

    [CommandOption("--render"), Description("Save annotated frames and all four spatial maps.")]
    public bool Render { get; init; }

    [CommandOption("--interval <MS>"), DefaultValue(250), Description("Replay sample period or minimum live frame interval.")]
    public int Interval { get; init; } = 250;
}

public sealed class AnalyzeCommand : Command<AnalyzeSettings>
{
    public override int Execute(CommandContext context, AnalyzeSettings settings, CancellationToken cancellationToken)
    {
        if (settings.Live == (settings.Input != null) || settings.Limit is < 1 or > 10000 ||
            settings.Interval is < 1 or > 60000 || !File.Exists(settings.Model))
            throw new ArgumentException("Use --model FILE and either --input PATH or --live. Limit 1..10000, interval 1..60000.");
        var config = ClaraRuntime.LoadAnchoredConfig(settings.ConfigPath);
        var files = settings.Live ? [] : Directory.Exists(settings.Input)
            ? TacticalObserver.OrderFrames(Directory.EnumerateFiles(settings.Input!, "*.png"))
            : new[] { settings.Input! };
        if (!settings.Live && files.Length == 0) throw new ArgumentException("No PNG captures found.");
        using var model = new VillageDetector(settings.Model);
        using var digits = new CocDigitReader(config.DigitsDirectory);
        using var screens = new ScreenDetector(config.TemplatesDirectory, config.TemplateMatchThreshold);
        var driver = settings.Live ? new Win32GpgDriver(config,new InputHumanizer()) : null;
        var observer = new TacticalObserver(model.Detect, maxGapMs: Math.Max(3000, settings.Interval * 2L));
        var folder = Path.Combine(config.LogsDirectory, $"analysis-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{Environment.ProcessId}");
        Directory.CreateDirectory(folder);
        Console.WriteLine(folder);
        using var report = new StreamWriter(Path.Combine(folder,"frames.jsonl")) { AutoFlush = true };
        var times = new List<double>();
        int count = settings.Live ? settings.Limit : Math.Min(files.Length,settings.Limit);
        var clock = Stopwatch.StartNew();
        for (int i = 0; i < count; i++)
        {
            long start = clock.ElapsedMilliseconds;
            using var frame = driver?.CapturePassiveFrame() ?? Cv2.ImRead(files[i]);
            if (frame.Empty() || frame.Width != 1280 || frame.Height != 720)
                throw new InvalidDataException($"Frame {i} must be a readable 1280x720 image.");
            var screen = TacticalObserver.Classify(frame,screens);
            long timestamp = settings.Live ? start : (long)i * settings.Interval;
            var timer = Stopwatch.StartNew();
            var state = model.IsHomeModel
                ? new TacticalState(model.Detect(frame).Where(d => d.Confidence >= .8f)
                    .Select((d, j) => new Track(j, d, 1, 1, 0, 0)).ToArray(), [], [])
                : observer.Analyze(frame, screen, timestamp);
            var cards = screen is GameScreen.ActiveCombat or GameScreen.EnemyBaseScout
                ? SpellBar.Read(frame,screens,digits).ToArray() : [];
            state = state with { Recommendations = SpellBar.Plan(state,cards) };
            var elapsed = timer.Elapsed.TotalMilliseconds;
            if (screen is GameScreen.EnemyBaseScout or GameScreen.ActiveCombat) times.Add(elapsed);
            var entry = new {
                index = i, file = settings.Live ? null : Path.GetFileName(files[i]), timestamp,
                screen = screen.ToString(), analysisMs = elapsed, totalMs = clock.ElapsedMilliseconds - start,
                tracks = state.Tracks.Select(t => new {t.Id,t.Item.Label,t.Item.Confidence,t.StrongHits,
                    t.Item.Box.X,t.Item.Box.Y,t.Item.Box.Width,t.Item.Box.Height,t.Dx,t.Dy}),
                cards, state.Clusters, state.Recommendations
            };
            report.WriteLine(JsonSerializer.Serialize(entry));
            Console.WriteLine($"{i} {screen} tracks={state.Tracks.Length} groups={state.Clusters.Length} " +
                              $"options={state.Recommendations.Length} analysis={elapsed:F1}ms total={entry.totalMs}ms");
            if (settings.Render) observer.Render(frame,state,folder,i);
            if (settings.Live && i < count-1)
                Thread.Sleep((int)Math.Max(0,settings.Interval - (clock.ElapsedMilliseconds - start)));
        }
        if (times.Count > 0)
        {
            times.Sort();
            double Percentile(double p) => times[(int)Math.Ceiling(times.Count*p)-1];
            Console.WriteLine($"Battle analysis n={times.Count} p50={Percentile(.5):F1}ms p95={Percentile(.95):F1}ms");
        }
        return 0;
    }
}
