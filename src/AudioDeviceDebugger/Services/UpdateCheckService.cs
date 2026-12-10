using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace AudioDeviceDebugger.Services;

public enum UpdateCheckStatus
{
    UpToDate,
    UpdateAvailable,
    Error,
}

public sealed record UpdateCheckResult(
    UpdateCheckStatus Status,
    string CurrentVersion,
    string? LatestVersion,
    string? ReleaseUrl,
    string Message);

/// <summary>Reads current app/runtime version metadata and performs an opt-in manual GitHub Releases update check.</summary>
public static class UpdateCheckService
{
    public const string RepositoryUrl = "https://github.com/heironeous/WinAudioDebugTool";
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/heironeous/WinAudioDebugTool/releases/latest";

    private static readonly HttpClient SharedHttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(10),
    };

    /// <summary>Current app version string (e.g. "0.14.0"), stripped of any '+gitsha' metadata suffix.</summary>
    public static string CurrentVersion
    {
        get
        {
            var asm = typeof(UpdateCheckService).Assembly;
            string? info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(info))
            {
                int plus = info.IndexOf('+');
                return plus > 0 ? info[..plus] : info;
            }
            var ver = asm.GetName().Version;
            return ver is null ? "0.0.0" : $"{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}";
        }
    }

    public static string RuntimeSummary =>
        $".NET {Environment.Version} ({RuntimeInformation.ProcessArchitecture})";

    public static string OsSummary =>
        $"{RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})";

    /// <summary>
    /// Compares two semantic version strings (accepts leading 'v', 3 or 4 numeric components, and optional '-prerelease').
    /// Returns negative if <paramref name="current"/> is older than <paramref name="latest"/>, 0 if equal, positive if newer.
    /// </summary>
    public static int CompareVersions(string current, string latest)
    {
        var a = ParseVersion(current);
        var b = ParseVersion(latest);

        int c = a.Major.CompareTo(b.Major);
        if (c != 0) return c;
        c = a.Minor.CompareTo(b.Minor);
        if (c != 0) return c;
        c = a.Patch.CompareTo(b.Patch);
        if (c != 0) return c;

        // Release > prerelease for identical major.minor.patch.
        bool aPre = !string.IsNullOrEmpty(a.Prerelease);
        bool bPre = !string.IsNullOrEmpty(b.Prerelease);
        if (aPre != bPre) return aPre ? -1 : 1;
        return string.CompareOrdinal(a.Prerelease, b.Prerelease);
    }

    /// <summary>Parses a GitHub Releases API JSON payload and compares it against <paramref name="currentVersion"/>.</summary>
    public static UpdateCheckResult ParseLatestReleaseJson(string json, string currentVersion)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string? tag = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() : null;
            string? htmlUrl = root.TryGetProperty("html_url", out var urlEl) ? urlEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(tag))
            {
                return new UpdateCheckResult(UpdateCheckStatus.Error, currentVersion, null, null,
                    "Release metadata did not include a version tag.");
            }

            string normalizedLatest = tag.Trim().TrimStart('v', 'V');
            string normalizedCurrent = currentVersion.Trim().TrimStart('v', 'V');
            int cmp = CompareVersions(normalizedCurrent, normalizedLatest);
            if (cmp < 0)
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.UpdateAvailable,
                    normalizedCurrent,
                    normalizedLatest,
                    htmlUrl ?? $"{RepositoryUrl}/releases/latest",
                    $"Version v{normalizedLatest} is available (you are running v{normalizedCurrent}).");
            }

            return new UpdateCheckResult(
                UpdateCheckStatus.UpToDate,
                normalizedCurrent,
                normalizedLatest,
                htmlUrl ?? $"{RepositoryUrl}/releases/latest",
                $"You are up to date (v{normalizedCurrent}, latest release is v{normalizedLatest}).");
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(UpdateCheckStatus.Error, currentVersion, null, null,
                $"Couldn't parse release information: {ex.Message}");
        }
    }

    /// <summary>Opt-in manual update check against GitHub Releases. Never called automatically at startup.</summary>
    public static async Task<UpdateCheckResult> CheckForUpdatesAsync(
        string? currentVersion = null,
        CancellationToken cancellationToken = default)
    {
        string current = currentVersion ?? CurrentVersion;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApiUrl);
            req.Headers.UserAgent.ParseAdd($"AudioDeviceDebugger/{current}");
            req.Headers.Accept.ParseAdd("application/vnd.github+json");

            using var resp = await SharedHttpClient.SendAsync(req, cancellationToken);
            if (!resp.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(UpdateCheckStatus.Error, current, null, null,
                    $"GitHub returned HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase}).");
            }

            string json = await resp.Content.ReadAsStringAsync(cancellationToken);
            return ParseLatestReleaseJson(json, current);
        }
        catch (OperationCanceledException)
        {
            return new UpdateCheckResult(UpdateCheckStatus.Error, current, null, null, "Update check cancelled.");
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(UpdateCheckStatus.Error, current, null, null,
                $"Couldn't reach GitHub Releases: {ex.Message}");
        }
    }

    private static (int Major, int Minor, int Patch, string Prerelease) ParseVersion(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return (0, 0, 0, "");
        string s = raw.Trim().TrimStart('v', 'V');
        string prerelease = "";
        int dash = s.IndexOf('-');
        if (dash >= 0)
        {
            prerelease = s[(dash + 1)..];
            s = s[..dash];
        }
        string[] parts = s.Split('.');
        int major = parts.Length > 0 && int.TryParse(parts[0], out int ma) ? ma : 0;
        int minor = parts.Length > 1 && int.TryParse(parts[1], out int mi) ? mi : 0;
        int patch = parts.Length > 2 && int.TryParse(parts[2], out int pa) ? pa : 0;
        return (major, minor, patch, prerelease);
    }
}
