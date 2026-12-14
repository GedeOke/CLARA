using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using Clara.Core.Logging;

namespace Clara.Core.Updating;

public readonly record struct UpdateInstallReport(
    bool Success,
    string InstallDirectory,
    int FilesUpdated,
    bool DeferredExecutableSwapPending);

public sealed class InPlaceReleaseInstaller
{
    private readonly HttpClient _httpClient;

    public InPlaceReleaseInstaller(HttpClient? httpClient = null)
    {
        _httpClient = httpClient ?? GitHubReleaseUpdater.CreateDefaultClient(TimeSpan.FromMinutes(5));
    }

    public static string ResolveClaraDirectory()
    {
        var processDir = !string.IsNullOrWhiteSpace(Environment.ProcessPath)
            ? Path.GetDirectoryName(Environment.ProcessPath)
            : null;
        return Path.GetFullPath(string.IsNullOrWhiteSpace(processDir) ? AppContext.BaseDirectory : processDir);
    }

    public static void CleanupStaleBackupFiles(string installDirectory)
    {
        if (!Directory.Exists(installDirectory))
        {
            return;
        }

        foreach (var oldFile in Directory.EnumerateFiles(installDirectory, "*.old", SearchOption.TopDirectoryOnly))
        {
            try
            {
                File.Delete(oldFile);
            }
            catch (IOException)
            {
                // Older instance is still exiting; next startup will remove the backup.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    public async Task<UpdateInstallReport> DownloadAndInstallAsync(
        ReleaseUpdateInfo release,
        string installDirectory,
        string activeExecutableName = "clara.exe",
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var fullInstallDir = Path.GetFullPath(installDirectory);
        Directory.CreateDirectory(fullInstallDir);

        var stagingRoot = Path.Combine(Path.GetTempPath(), $"clara-stage-{Guid.NewGuid():N}");
        var archivePath = Path.Combine(stagingRoot, release.AssetName);
        var extractRoot = Path.Combine(stagingRoot, "extracted");
        Directory.CreateDirectory(extractRoot);

        try
        {
            ClaraLog.Info(
                "Installer",
                "DownloadStart",
                ("version", release.Version),
                ("asset", release.AssetName),
                ("installDir", fullInstallDir));

            await DownloadArchiveAsync(release.DownloadUrl, archivePath, release.AssetSizeBytes, progress, cancellationToken);
            VerifySha256IfPresent(archivePath, release.Sha256Hex);
            ExtractArchiveSafely(archivePath, extractRoot);

            var payloadRoot = ResolvePayloadRoot(extractRoot, activeExecutableName);
            var filesUpdated = 0;
            var deferredSwap = false;

            foreach (var sourceFile in Directory.EnumerateFiles(payloadRoot, "*", SearchOption.AllDirectories))
            {
                var relativePath = Path.GetRelativePath(payloadRoot, sourceFile);
                var normalizedRel = relativePath.Replace('\\', '/');
                var destinationPath = Path.Combine(fullInstallDir, relativePath);
                var destDir = Path.GetDirectoryName(destinationPath);
                if (!string.IsNullOrEmpty(destDir))
                {
                    Directory.CreateDirectory(destDir);
                }

                // Preserve user configuration and write incoming default beside it for reference.
                if (normalizedRel.Equals("config/appsettings.json", StringComparison.OrdinalIgnoreCase) &&
                    File.Exists(destinationPath))
                {
                    var defaultConfigCopy = Path.Combine(destDir!, "appsettings.default.json");
                    File.Copy(sourceFile, defaultConfigCopy, overwrite: true);
                    ClaraLog.Info("Installer", "PreservedUserConfig", ("path", destinationPath));
                    continue;
                }

                // Never overwrite user-cropped templates or custom OCR digit overrides.
                if ((normalizedRel.StartsWith("assets/templates/", StringComparison.OrdinalIgnoreCase) ||
                     normalizedRel.StartsWith("assets/digits/", StringComparison.OrdinalIgnoreCase)) &&
                    File.Exists(destinationPath))
                {
                    ClaraLog.Debug("Installer", "PreservedUserAsset", ("file", normalizedRel));
                    continue;
                }

                if (Path.GetFileName(destinationPath).Equals(activeExecutableName, StringComparison.OrdinalIgnoreCase) &&
                    File.Exists(destinationPath))
                {
                    if (!TrySwapRunningExecutable(sourceFile, destinationPath))
                    {
                        File.Copy(sourceFile, destinationPath + ".new", overwrite: true);
                        deferredSwap = true;
                        ClaraLog.Warn("Installer", "ScheduledDeferredExeSwap", ("exe", destinationPath));
                    }
                    else
                    {
                        ClaraLog.Info("Installer", "ExecutableSwappedInPlace", ("exe", destinationPath));
                    }

                    filesUpdated++;
                    continue;
                }

                File.Copy(sourceFile, destinationPath, overwrite: true);
                filesUpdated++;
            }

            ClaraLog.Info(
                "Installer",
                "InstallComplete",
                ("version", release.Version),
                ("filesUpdated", filesUpdated),
                ("deferredSwap", deferredSwap));

            return new UpdateInstallReport(true, fullInstallDir, filesUpdated, deferredSwap);
        }
        finally
        {
            if (Directory.Exists(stagingRoot))
            {
                try
                {
                    Directory.Delete(stagingRoot, recursive: true);
                }
                catch
                {
                }
            }
        }
    }

    public static void ScheduleDeferredSwapAndRelaunch(
        string installDirectory,
        string executableName,
        IReadOnlyList<string> forwardArgs,
        bool deferredSwapPending)
    {
        var exePath = Path.Combine(installDirectory, executableName);

        if (!deferredSwapPending)
        {
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                WorkingDirectory = installDirectory,
                UseShellExecute = false
            };
            foreach (var arg in forwardArgs)
            {
                psi.ArgumentList.Add(arg);
            }

            Process.Start(psi);
            return;
        }

        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var currentPid = Environment.ProcessId;
        var newPath = exePath + ".new";
        var quotedArgs = string.Join(" ", forwardArgs.Select(a => $"\"{a.Replace("\"", "\\\"")}\""));
        var script = $"Wait-Process -Id {currentPid} -Timeout 15 -ErrorAction SilentlyContinue; " +
                     $"Move-Item -LiteralPath '{newPath.Replace("'", "''")}' -Destination '{exePath.Replace("'", "''")}' -Force; " +
                     $"Start-Process -FilePath '{exePath.Replace("'", "''")}' -WorkingDirectory '{installDirectory.Replace("'", "''")}' -ArgumentList '{quotedArgs.Replace("'", "''")}'";

        Process.Start(new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -WindowStyle Hidden -Command \"{script}\"",
            WorkingDirectory = installDirectory,
            CreateNoWindow = true,
            UseShellExecute = false
        });
    }

    private static bool TrySwapRunningExecutable(string newBinaryPath, string activeExePath)
    {
        var backupPath = activeExePath + ".old";
        try
        {
            // Windows NTFS permits renaming an executing image while its handle is mapped.
            File.Move(activeExePath, backupPath, overwrite: true);
            File.Copy(newBinaryPath, activeExePath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private async Task DownloadArchiveAsync(
        string url,
        string destinationFile,
        long expectedBytes,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        using var response = await _httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        var totalLength = response.Content.Headers.ContentLength ?? (expectedBytes > 0 ? expectedBytes : -1L);
        await using var netStream = await response.Content.ReadAsStreamAsync(ct);
        await using var fileStream = new FileStream(destinationFile, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

        var buffer = new byte[81920];
        long downloaded = 0;
        int read;
        while ((read = await netStream.ReadAsync(buffer, ct)) > 0)
        {
            await fileStream.WriteAsync(buffer.AsMemory(0, read), ct);
            downloaded += read;
            if (totalLength > 0)
            {
                progress?.Report(Math.Clamp((double)downloaded / totalLength, 0.0, 1.0));
            }
        }

        progress?.Report(1.0);
    }

    private static void VerifySha256IfPresent(string archivePath, string? expectedSha256Hex)
    {
        if (string.IsNullOrWhiteSpace(expectedSha256Hex))
        {
            return;
        }

        using var fs = File.OpenRead(archivePath);
        var actualHex = Convert.ToHexStringLower(SHA256.HashData(fs));
        if (!actualHex.Equals(expectedSha256Hex.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"Downloaded archive SHA-256 mismatch (expected {expectedSha256Hex}, got {actualHex}).");
        }
    }

    private static void ExtractArchiveSafely(string archivePath, string extractRoot)
    {
        var fullExtractRoot = Path.GetFullPath(extractRoot);
        if (!fullExtractRoot.EndsWith(Path.DirectorySeparatorChar))
        {
            fullExtractRoot += Path.DirectorySeparatorChar;
        }

        using var archive = ZipFile.OpenRead(archivePath);
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name))
            {
                continue;
            }

            var targetPath = Path.GetFullPath(Path.Combine(fullExtractRoot, entry.FullName));
            if (!targetPath.StartsWith(fullExtractRoot, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Archive entry '{entry.FullName}' escaped extraction root.");
            }

            var parentDir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            entry.ExtractToFile(targetPath, overwrite: true);
        }
    }

    private static string ResolvePayloadRoot(string extractRoot, string activeExecutableName)
    {
        if (File.Exists(Path.Combine(extractRoot, activeExecutableName)))
        {
            return extractRoot;
        }

        var subDirs = Directory.GetDirectories(extractRoot);
        if (subDirs.Length == 1 && File.Exists(Path.Combine(subDirs[0], activeExecutableName)))
        {
            return subDirs[0];
        }

        return extractRoot;
    }
}
