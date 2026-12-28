using System.Net.Http;
using System.Text.Json;

namespace MuroPlayer;

public enum UpdateCheckStatus
{
    UpToDate,
    UpdateAvailable,
    OfflineOrError,
}

public sealed record UpdateCheckResult(
    UpdateCheckStatus Status,
    string? LatestVersion,
    string? ReleaseUrl,
    string? ErrorMessage = null);

/// <summary>
/// Тихая ручная проверка обновлений через GitHub Releases API (вызывается только по кнопке в окне «О нас»).
/// </summary>
public static class UpdateChecker
{
    private const string LatestReleaseApi = "https://api.github.com/repos/Bon-Jorik/MuroPlayer/releases/latest";
    private const string ReleasesPageUrl = "https://github.com/Bon-Jorik/MuroPlayer/releases";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("MuroPlayer/" + AboutWindow.GetAppVersion());
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    public static async Task<UpdateCheckResult> CheckAsync(string currentVersion, CancellationToken token)
    {
        try
        {
            using var resp = await Http.GetAsync(LatestReleaseApi, token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return new UpdateCheckResult(UpdateCheckStatus.OfflineOrError, null, ReleasesPageUrl, $"HTTP {(int)resp.StatusCode}");

            using var stream = await resp.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);

            string? tag = doc.RootElement.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() : null;
            string? url = doc.RootElement.TryGetProperty("html_url", out var urlProp) ? urlProp.GetString() : null;
            if (string.IsNullOrWhiteSpace(tag))
                return new UpdateCheckResult(UpdateCheckStatus.OfflineOrError, null, ReleasesPageUrl, "Пустой ответ API");

            string normalizedLatest = tag.Trim().TrimStart('v', 'V');
            string targetUrl = string.IsNullOrWhiteSpace(url) ? ReleasesPageUrl : url;

            return IsNewerVersion(currentVersion, normalizedLatest)
                ? new UpdateCheckResult(UpdateCheckStatus.UpdateAvailable, normalizedLatest, targetUrl)
                : new UpdateCheckResult(UpdateCheckStatus.UpToDate, normalizedLatest, targetUrl);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(UpdateCheckStatus.OfflineOrError, null, ReleasesPageUrl, ex.Message);
        }
    }

    /// <summary>Сравнивает две версии вида "1.2.0" / "v1.3.0" (игнорируя суффиксы после '-' или '+').</summary>
    public static bool IsNewerVersion(string current, string latest)
    {
        if (!TryParseSemVer(current, out var cur) || !TryParseSemVer(latest, out var lat))
            return false;
        return lat > cur;
    }

    private static bool TryParseSemVer(string raw, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw)) return false;
        string s = raw.Trim().TrimStart('v', 'V');
        int cut = s.IndexOfAny(['-', '+']);
        if (cut > 0) s = s[..cut];
        string[] parts = s.Split('.');
        if (parts.Length < 2 || parts.Length > 4) return false;
        if (!int.TryParse(parts[0], out int maj) || !int.TryParse(parts[1], out int min)) return false;
        int pat = parts.Length >= 3 && int.TryParse(parts[2], out int p) ? p : 0;
        int rev = parts.Length >= 4 && int.TryParse(parts[3], out int r) ? r : 0;
        if (maj < 0 || min < 0 || pat < 0 || rev < 0) return false;
        version = new Version(maj, min, pat, rev);
        return true;
    }
}
