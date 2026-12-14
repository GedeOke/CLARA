using Clara.Core.Logging;

namespace Clara.Tests.Logging;

public sealed class ClaraLogTests : IDisposable
{
    private readonly string _tempExeDir = Path.Combine(Path.GetTempPath(), $"clara-nlog-{Guid.NewGuid():N}");

    public ClaraLogTests()
    {
        Directory.CreateDirectory(_tempExeDir);
    }

    public void Dispose()
    {
        ClaraLog.FlushAndShutdown();
        if (Directory.Exists(_tempExeDir))
        {
            Directory.Delete(_tempExeDir, recursive: true);
        }
    }

    [Fact]
    public void Configure_WritesStructuredActionsToSiblingClaraLog_AndErrorsToClaraErrorLog()
    {
        ClaraLog.Configure(_tempExeDir);

        ClaraLog.Info(
            "AutoFarmEngine",
            "StepComplete",
            ("step", 7),
            ("gold", 9_500_000L),
            ("detail", "wall dump executed"));

        ClaraLog.Error(
            "Win32GpgDriver",
            "WindowNotFound",
            new InvalidOperationException("Google Play Games window missing"),
            ("windowTitle", "Clash of Clans"));

        ClaraLog.Flush();

        var mainLogPath = Path.Combine(_tempExeDir, "clara.log");
        var errorLogPath = Path.Combine(_tempExeDir, "clara.error.log");

        Assert.True(File.Exists(mainLogPath));
        Assert.True(File.Exists(errorLogPath));

        var mainText = ReadSharedText(mainLogPath);
        Assert.Contains("AutoFarmEngine | StepComplete", mainText);
        Assert.Contains("step=7", mainText);
        Assert.Contains("gold=9500000", mainText);
        Assert.Contains("detail=\"wall dump executed\"", mainText);
        Assert.Contains("Win32GpgDriver | WindowNotFound", mainText);

        var errorText = ReadSharedText(errorLogPath);
        Assert.DoesNotContain("StepComplete", errorText);
        Assert.Contains("Win32GpgDriver | WindowNotFound", errorText);
        Assert.Contains("InvalidOperationException: Google Play Games window missing", errorText);
    }

    private static string ReadSharedText(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var sr = new StreamReader(fs);
        return sr.ReadToEnd();
    }

    [Fact]
    public void ResolveFromExeDirectory_AnchorsRelativePathsToClaraExeFolder()
    {
        var resolved = ClaraPathResolver.ResolveFromExeDirectory("config/appsettings.json", _tempExeDir);
        Assert.Equal(Path.GetFullPath(Path.Combine(_tempExeDir, "config/appsettings.json")), resolved);

        var rootedInput = Path.Combine(_tempExeDir, "custom", "my.json");
        Assert.Equal(Path.GetFullPath(rootedInput), ClaraPathResolver.ResolveFromExeDirectory(rootedInput, _tempExeDir));
    }
}
