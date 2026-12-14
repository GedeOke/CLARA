using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Clara.Core.Config;
using Clara.Core.Updating;

namespace Clara.Tests.Updating;

public sealed class AutoUpdaterTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"clara-upd-test-{Guid.NewGuid():N}");

    public AutoUpdaterTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void SemVerVersion_ComparesNumericComponentsCorrectly()
    {
        Assert.True(SemVerVersion.TryParse("v1.10.0", out var v110));
        Assert.True(SemVerVersion.TryParse("1.2.9+abc1234", out var v129));
        Assert.True(SemVerVersion.TryParse("1.1.0", out var v110Base));

        Assert.True(v110 > v129);
        Assert.True(v129 > v110Base);
        Assert.Equal("1.10.0", v110.ToString());
    }

    [Fact]
    public void BotConfigValidate_RejectsInvalidAutoUpdateRepository()
    {
        var invalid = new BotConfig
        {
            AutoUpdate = new AutoUpdateConfig { Enabled = true, Repository = "invalid-repo-format" }
        };

        Assert.Throws<ArgumentException>(() => invalid.Validate());
    }

    [Fact]
    public async Task CheckLatestAsync_DetectsNewerWinX64ReleaseAndParsesDigest()
    {
        const string json = """
        {
          "tag_name": "v1.2.0",
          "html_url": "https://github.com/GedeOke/CLARA/releases/tag/v1.2.0",
          "body": "Added snow village OCR filter",
          "draft": false,
          "prerelease": false,
          "assets": [
            {
              "name": "CLARA-v1.2.0-win-x64.zip",
              "browser_download_url": "https://example.test/CLARA-v1.2.0-win-x64.zip",
              "size": 69153377,
              "digest": "sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"
            }
          ]
        }
        """;

        using var http = new HttpClient(new StubHttpHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            }));

        var updater = new GitHubReleaseUpdater(http);
        var result = await updater.CheckLatestAsync("GedeOke/CLARA", "1.1.0");

        Assert.True(result.IsUpdateAvailable);
        Assert.NotNull(result.Release);
        Assert.Equal("1.2.0", result.Release.Value.Version.ToString());
        Assert.Equal("CLARA-v1.2.0-win-x64.zip", result.Release.Value.AssetName);
        Assert.Equal("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", result.Release.Value.Sha256Hex);
    }

    [Fact]
    public async Task CheckLatestAsync_ReturnsNoUpdate_WhenCurrentMatchesOrNetworkFails()
    {
        const string sameVersionJson = """
        {
          "tag_name": "v1.1.0",
          "draft": false,
          "prerelease": false,
          "assets": [
            {
              "name": "CLARA-v1.1.0-win-x64.zip",
              "browser_download_url": "https://example.test/CLARA-v1.1.0-win-x64.zip",
              "size": 1024
            }
          ]
        }
        """;

        using var sameHttp = new HttpClient(new StubHttpHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(sameVersionJson, Encoding.UTF8, "application/json")
            }));

        var upToDate = await new GitHubReleaseUpdater(sameHttp).CheckLatestAsync("GedeOke/CLARA", "1.1.0");
        Assert.False(upToDate.IsUpdateAvailable);

        using var offlineHttp = new HttpClient(new StubHttpHandler(_ => throw new HttpRequestException("Offline")));
        var offline = await new GitHubReleaseUpdater(offlineHttp).CheckLatestAsync("GedeOke/CLARA", "1.1.0");
        Assert.False(offline.IsUpdateAvailable);
        Assert.Contains("Offline", offline.StatusMessage);
    }

    [Fact]
    public async Task DownloadAndInstallAsync_SwapsExecutableInClaraDirectoryAndPreservesUserConfigAndTemplates()
    {
        var installDir = Path.Combine(_tempDir, "clara-app");
        Directory.CreateDirectory(Path.Combine(installDir, "config"));
        Directory.CreateDirectory(Path.Combine(installDir, "assets", "templates"));

        var existingExe = Path.Combine(installDir, "clara.exe");
        var userConfig = Path.Combine(installDir, "config", "appsettings.json");
        var userTemplate = Path.Combine(installDir, "assets", "templates", "attack_btn.png");

        await File.WriteAllTextAsync(existingExe, "OLD-BINARY-V1.1.0");
        await File.WriteAllTextAsync(userConfig, "{ \"minGold\": 999999 }");
        await File.WriteAllTextAsync(userTemplate, "USER-CALIBRATED-TEMPLATE");

        var zipBytes = BuildReleaseZipBytes(
            ("clara.exe", "NEW-BINARY-V1.2.0"),
            ("VERSION", "1.2.0"),
            ("README.md", "# CLARA v1.2.0"),
            ("config/appsettings.json", "{ \"minGold\": 600000 }"),
            ("assets/templates/attack_btn.png", "DEFAULT-PACKAGED-TEMPLATE"),
            ("assets/branding/clara-logo.png", "UPDATED-LOGO"));

        var sha256 = Convert.ToHexStringLower(SHA256.HashData(zipBytes));

        using var http = new HttpClient(new StubHttpHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(zipBytes)
            }));

        var release = new ReleaseUpdateInfo(
            new SemVerVersion(1, 2, 0),
            "CLARA-v1.2.0-win-x64.zip",
            "https://example.test/CLARA-v1.2.0-win-x64.zip",
            zipBytes.Length,
            sha256,
            "https://github.com/GedeOke/CLARA/releases/tag/v1.2.0",
            "Release notes");

        var installer = new InPlaceReleaseInstaller(http);
        var report = await installer.DownloadAndInstallAsync(release, installDir, activeExecutableName: "clara.exe");

        Assert.True(report.Success);
        Assert.Equal("NEW-BINARY-V1.2.0", await File.ReadAllTextAsync(existingExe));
        Assert.True(File.Exists(Path.Combine(installDir, "clara.exe.old")));
        Assert.Equal("OLD-BINARY-V1.1.0", await File.ReadAllTextAsync(Path.Combine(installDir, "clara.exe.old")));

        // User config and calibrated templates must remain untouched.
        Assert.Equal("{ \"minGold\": 999999 }", await File.ReadAllTextAsync(userConfig));
        Assert.True(File.Exists(Path.Combine(installDir, "config", "appsettings.default.json")));
        Assert.Equal("USER-CALIBRATED-TEMPLATE", await File.ReadAllTextAsync(userTemplate));
        Assert.Equal("1.2.0", (await File.ReadAllTextAsync(Path.Combine(installDir, "VERSION"))).Trim());

        InPlaceReleaseInstaller.CleanupStaleBackupFiles(installDir);
        Assert.False(File.Exists(Path.Combine(installDir, "clara.exe.old")));
    }

    [Fact]
    public async Task DownloadAndInstallAsync_RejectsTamperedArchiveWhenSha256Mismatches()
    {
        var installDir = Path.Combine(_tempDir, "tampered-app");
        Directory.CreateDirectory(installDir);
        var existingExe = Path.Combine(installDir, "clara.exe");
        await File.WriteAllTextAsync(existingExe, "SAFE-BINARY");

        var zipBytes = BuildReleaseZipBytes(("clara.exe", "TAMPERED-BINARY"));

        using var http = new HttpClient(new StubHttpHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(zipBytes)
            }));

        var release = new ReleaseUpdateInfo(
            new SemVerVersion(1, 2, 0),
            "CLARA-v1.2.0-win-x64.zip",
            "https://example.test/CLARA-v1.2.0-win-x64.zip",
            zipBytes.Length,
            "ffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff",
            "https://github.com/GedeOke/CLARA/releases/tag/v1.2.0",
            string.Empty);

        var installer = new InPlaceReleaseInstaller(http);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            installer.DownloadAndInstallAsync(release, installDir, activeExecutableName: "clara.exe"));

        Assert.Equal("SAFE-BINARY", await File.ReadAllTextAsync(existingExe));
    }

    private static byte[] BuildReleaseZipBytes(params (string EntryPath, string Content)[] entries)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (entryPath, content) in entries)
            {
                var entry = archive.CreateEntry(entryPath);
                using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
                writer.Write(content);
            }
        }

        return ms.ToArray();
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
