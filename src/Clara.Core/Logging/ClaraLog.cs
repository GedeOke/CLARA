using System.Globalization;
using System.Text;
using Clara.Core.Branding;
using Clara.Core.Updating;
using NLog;
using NLog.Config;
using NLog.Targets;

namespace Clara.Core.Logging;

public static class ClaraLog
{
    private static readonly Logger Logger = LogManager.GetLogger("CLARA");
    private static readonly object Sync = new();

    public static string SessionId { get; } = Guid.NewGuid().ToString("N")[..8];
    public static string ActiveDirectory { get; private set; } = string.Empty;
    public static string MainLogPath => string.IsNullOrEmpty(ActiveDirectory) ? "clara.log" : Path.Combine(ActiveDirectory, "clara.log");
    public static string ErrorLogPath => string.IsNullOrEmpty(ActiveDirectory) ? "clara.error.log" : Path.Combine(ActiveDirectory, "clara.error.log");

    public static void Configure(string? targetDirectory = null)
    {
        var dir = string.IsNullOrWhiteSpace(targetDirectory)
            ? InPlaceReleaseInstaller.ResolveClaraDirectory()
            : Path.GetFullPath(targetDirectory);

        Directory.CreateDirectory(dir);

        lock (Sync)
        {
            ActiveDirectory = dir;
            var config = new LoggingConfiguration();

            const string layout =
                "${date:format=yyyy-MM-dd HH\\:mm\\:ss.fff} | ${level:uppercase=true:padding=-5} | " +
                "v=${event-properties:ver} | sid=${event-properties:sid} | pid=${processid} | " +
                "${message}${onexception:inner=${newline}EX=${exception:format=tostring}}";

            var allTarget = new FileTarget("clara_all")
            {
                FileName = Path.Combine(dir, "clara.log").Replace('\\', '/'),
                ArchiveFileName = Path.Combine(dir, "clara.{#}.log").Replace('\\', '/'),
                ArchiveAboveSize = 10 * 1024 * 1024,
                MaxArchiveFiles = 5,
                Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                AutoFlush = true,
                KeepFileOpen = false,
                Layout = layout
            };

            var errTarget = new FileTarget("clara_err")
            {
                FileName = Path.Combine(dir, "clara.error.log").Replace('\\', '/'),
                ArchiveFileName = Path.Combine(dir, "clara.error.{#}.log").Replace('\\', '/'),
                ArchiveAboveSize = 5 * 1024 * 1024,
                MaxArchiveFiles = 3,
                Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                AutoFlush = true,
                KeepFileOpen = false,
                Layout = layout
            };

            config.AddTarget(allTarget);
            config.AddTarget(errTarget);
            config.AddRule(LogLevel.Debug, LogLevel.Fatal, allTarget);
            config.AddRule(LogLevel.Warn, LogLevel.Fatal, errTarget);

            LogManager.Configuration = config;
            LogManager.ReconfigExistingLoggers();
        }
    }

    public static void Debug(string component, string action, params (string Key, object? Value)[] fields) =>
        Write(LogLevel.Debug, component, action, exception: null, fields);

    public static void Info(string component, string action, params (string Key, object? Value)[] fields) =>
        Write(LogLevel.Info, component, action, exception: null, fields);

    public static void Warn(string component, string action, params (string Key, object? Value)[] fields) =>
        Write(LogLevel.Warn, component, action, exception: null, fields);

    public static void Error(string component, string action, Exception? exception, params (string Key, object? Value)[] fields) =>
        Write(LogLevel.Error, component, action, exception, fields);

    public static void Fatal(string component, string action, Exception? exception, params (string Key, object? Value)[] fields) =>
        Write(LogLevel.Fatal, component, action, exception, fields);

    public static void Flush() => LogManager.Flush(TimeSpan.FromSeconds(2));

    public static void FlushAndShutdown()
    {
        try
        {
            LogManager.Flush(TimeSpan.FromSeconds(2));
            LogManager.Shutdown();
        }
        catch
        {
        }
    }

    private static void Write(
        LogLevel level,
        string component,
        string action,
        Exception? exception,
        (string Key, object? Value)[] fields)
    {
        if (LogManager.Configuration is null || !Logger.IsEnabled(level))
        {
            return;
        }

        var message = BuildStructuredMessage(component, action, fields);
        var evt = new LogEventInfo(level, Logger.Name, message)
        {
            Exception = exception
        };
        evt.Properties["ver"] = ClaraBrandInfo.SemVer;
        evt.Properties["sid"] = SessionId;
        Logger.Log(evt);
    }

    private static string BuildStructuredMessage(
        string component,
        string action,
        (string Key, object? Value)[] fields)
    {
        if (fields.Length == 0)
        {
            return $"{component} | {action}";
        }

        var sb = new StringBuilder(96);
        sb.Append(component).Append(" | ").Append(action).Append(" | ");

        for (var i = 0; i < fields.Length; i++)
        {
            if (i > 0)
            {
                sb.Append(' ');
            }

            var (key, val) = fields[i];
            sb.Append(key).Append('=').Append(FormatValue(val));
        }

        return sb.ToString();
    }

    private static string FormatValue(object? value)
    {
        if (value is null)
        {
            return "null";
        }

        return value switch
        {
            bool b => b ? "true" : "false",
            double d => d.ToString("F3", CultureInfo.InvariantCulture),
            float f => f.ToString("F3", CultureInfo.InvariantCulture),
            IFormattable formattable and (int or long or uint or ulong or short or byte or decimal) =>
                formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => QuoteIfNeeded(value.ToString() ?? string.Empty)
        };
    }

    private static string QuoteIfNeeded(string raw)
    {
        if (raw.Length == 0)
        {
            return "\"\"";
        }

        var sanitized = raw.Replace('\r', ' ').Replace('\n', ' ');
        var needsQuotes = false;
        foreach (var ch in sanitized)
        {
            if (char.IsWhiteSpace(ch) || ch is '"' or '=' or '|')
            {
                needsQuotes = true;
                break;
            }
        }

        return needsQuotes ? $"\"{sanitized.Replace("\"", "\\\"")}\"" : sanitized;
    }
}
