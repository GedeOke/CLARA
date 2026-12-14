using Clara.Core.Config;

namespace Clara.Core.Logging;

public static class ClaraPathResolver
{
    public static string ResolveFromExeDirectory(string path, string exeDirectory)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return Path.GetFullPath(exeDirectory);
        }

        return Path.IsPathRooted(path)
            ? Path.GetFullPath(path)
            : Path.GetFullPath(Path.Combine(exeDirectory, path));
    }

    public static string ResolveRuntimePath(string path, string exeDirectory)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return Path.GetFullPath(exeDirectory);
        }

        if (Path.IsPathRooted(path))
        {
            return Path.GetFullPath(path);
        }

        var besideExe = Path.GetFullPath(Path.Combine(exeDirectory, path));
        if (File.Exists(besideExe) || Directory.Exists(besideExe))
        {
            return besideExe;
        }

        var inCwd = Path.GetFullPath(path);
        if (File.Exists(inCwd) || Directory.Exists(inCwd))
        {
            return inCwd;
        }

        return besideExe;
    }

    public static BotConfig AnchorConfigDirectories(BotConfig config, string exeDirectory) =>
        config with
        {
            TemplatesDirectory = ResolveRuntimePath(config.TemplatesDirectory, exeDirectory),
            DigitsDirectory = ResolveRuntimePath(config.DigitsDirectory, exeDirectory),
            LogsDirectory = ResolveRuntimePath(config.LogsDirectory, exeDirectory)
        };
}
