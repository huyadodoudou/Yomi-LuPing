using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace Yomi.Core;

public sealed record UpdateInfo(bool HasUpdate, string Current, string Latest, string ReleaseUrl);

/// <summary>
/// Manual update check against GitHub Releases. Only runs when the user picks
/// "检查更新" from the tray menu: no background polling, no telemetry, nothing
/// uploaded beyond the plain GET request itself.
/// </summary>
public static class UpdateChecker
{
    private const string LatestReleaseApi =
        "https://api.github.com/repos/huyadodoudou/Yomi-LuPing/releases/latest";
    private const string ReleasesPage =
        "https://github.com/huyadodoudou/Yomi-LuPing/releases";

    public static Version CurrentVersion
    {
        get
        {
            var version = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);
            return Normalize(version);
        }
    }

    /// <summary>Returns null when GitHub cannot be reached or the response is not usable.</summary>
    public static async Task<UpdateInfo?> CheckAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Yomi-Recorder");
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            using var response = await http.GetAsync(LatestReleaseApi, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                Logger.Warn($"Update check HTTP {(int)response.StatusCode}");
                return null;
            }
            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (!root.TryGetProperty("tag_name", out var tagElement) || tagElement.GetString() is not string tag)
                return null;
            var url = root.TryGetProperty("html_url", out var urlElement)
                ? urlElement.GetString() ?? ReleasesPage
                : ReleasesPage;
            if (url.Length == 0) url = ReleasesPage;
            if (!Version.TryParse(tag.TrimStart('v', 'V'), out var latest))
            {
                Logger.Warn("Update check: unexpected tag " + tag);
                return null;
            }

            var current = CurrentVersion;
            var hasUpdate = Normalize(latest) > current;
            Logger.Info($"Update check: current={current} latest={tag} hasUpdate={hasUpdate}");
            return new UpdateInfo(hasUpdate, current.ToString(), tag, url);
        }
        catch (Exception ex)
        {
            Logger.Warn("Update check failed: " + ex.Message);
            return null;
        }
    }

    private static Version Normalize(Version version) =>
        new(version.Major, version.Minor, Math.Max(0, version.Build));
}
