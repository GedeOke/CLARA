using System.Net.Http.Headers;
using System.Text.Json;
using Clara.Core.Logging;

namespace Clara.Core.Updating;

public readonly record struct ReleaseUpdateInfo(
    SemVerVersion Version,
    string AssetName,
    string DownloadUrl,
    long AssetSizeBytes,
    string? Sha256Hex,
    string ReleasePageUrl,
    string ReleaseNotes);

public readonly record struct UpdateCheckResult(
    bool IsUpdateAvailable,
    SemVerVersion CurrentVersion,
    ReleaseUpdateInfo? Release,
    string StatusMessage);

public sealed class GitHubReleaseUpdater
{
    private readonly HttpClient _httpClient;

    public GitHubReleaseUpdater(HttpClient? httpClient = null)
    {
        _httpClient = httpClient ?? CreateDefaultClient(TimeSpan.FromSeconds(5));
    }

    public static HttpClient CreateDefaultClient(TimeSpan timeout)
    {
        var client = new HttpClient { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("CLARA-Updater", "1.0"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    public async Task<UpdateCheckResult> CheckLatestAsync(
        string repository,
        string currentSemVer,
        CancellationToken cancellationToken = default)
    {
        if (!SemVerVersion.TryParse(currentSemVer, out var current))
        {
            return new UpdateCheckResult(false, default, null, $"Invalid current version '{currentSemVer}'.");
        }

        var endpoint = $"https://api.github.com/repos/{repository.Trim()}/releases/latest";
        ClaraLog.Info("AutoUpdater", "CheckStart", ("repo", repository), ("current", current), ("url", endpoint));

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
            if (_httpClient.DefaultRequestHeaders.UserAgent.Count == 0)
            {
                request.Headers.UserAgent.Add(new ProductInfoHeaderValue("CLARA-Updater", current.ToString()));
            }

            using var response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                ClaraLog.Warn("AutoUpdater", "CheckHttpStatus", ("statusCode", (int)response.StatusCode));
                return new UpdateCheckResult(
                    false,
                    current,
                    null,
                    $"GitHub API returned HTTP {(int)response.StatusCode}.");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var root = doc.RootElement;

            var isDraft = root.TryGetProperty("draft", out var draftProp) && draftProp.GetBoolean();
            var isPrerelease = root.TryGetProperty("prerelease", out var preProp) && preProp.GetBoolean();
            if (isDraft || isPrerelease)
            {
                return new UpdateCheckResult(false, current, null, "Latest release is draft or prerelease.");
            }

            var tagName = root.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() : null;
            if (!SemVerVersion.TryParse(tagName, out var latest))
            {
                return new UpdateCheckResult(false, current, null, "Latest release tag is not valid SemVer.");
            }

            if (latest <= current)
            {
                ClaraLog.Info("AutoUpdater", "UpToDate", ("current", current), ("latest", latest));
                return new UpdateCheckResult(false, current, null, $"Up to date (v{current}).");
            }

            var asset = SelectWindowsX64ZipAsset(root);
            if (asset is null)
            {
                ClaraLog.Warn("AutoUpdater", "MissingWinX64Asset", ("latest", latest));
                return new UpdateCheckResult(
                    false,
                    current,
                    null,
                    $"Release v{latest} found without a win-x64 .zip asset.");
            }

            var releaseUrl = root.TryGetProperty("html_url", out var urlProp)
                ? urlProp.GetString() ?? string.Empty
                : string.Empty;
            var notes = root.TryGetProperty("body", out var bodyProp)
                ? bodyProp.GetString() ?? string.Empty
                : string.Empty;

            var info = new ReleaseUpdateInfo(
                latest,
                asset.Value.Name,
                asset.Value.DownloadUrl,
                asset.Value.Size,
                asset.Value.Sha256Hex,
                releaseUrl,
                notes);

            ClaraLog.Info(
                "AutoUpdater",
                "UpdateAvailable",
                ("current", current),
                ("latest", latest),
                ("asset", asset.Value.Name),
                ("bytes", asset.Value.Size),
                ("hasSha256", !string.IsNullOrEmpty(asset.Value.Sha256Hex)));

            return new UpdateCheckResult(true, current, info, $"Update available: v{current} -> v{latest}.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            ClaraLog.Warn("AutoUpdater", "CheckSkipped", ("reason", ex.Message));
            return new UpdateCheckResult(false, current, null, $"Update check skipped: {ex.Message}");
        }
    }

    private static (string Name, string DownloadUrl, long Size, string? Sha256Hex)? SelectWindowsX64ZipAsset(JsonElement root)
    {
        if (!root.TryGetProperty("assets", out var assetsProp) || assetsProp.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var item in assetsProp.EnumerateArray())
        {
            var name = item.TryGetProperty("name", out var nameProp) ? nameProp.GetString() : null;
            var url = item.TryGetProperty("browser_download_url", out var urlProp) ? urlProp.GetString() : null;
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url))
            {
                continue;
            }

            if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
                !name.Contains("win-x64", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var size = item.TryGetProperty("size", out var sizeProp) && sizeProp.TryGetInt64(out var parsedSize)
                ? parsedSize
                : 0L;

            string? sha256 = null;
            if (item.TryGetProperty("digest", out var digestProp) && digestProp.ValueKind == JsonValueKind.String)
            {
                var rawDigest = digestProp.GetString();
                if (!string.IsNullOrWhiteSpace(rawDigest) &&
                    rawDigest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                {
                    sha256 = rawDigest["sha256:".Length..].Trim();
                }
            }

            return (name, url, size, sha256);
        }

        return null;
    }
}
