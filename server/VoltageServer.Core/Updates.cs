using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace VoltageServer;

/// <summary>A newer Voltage Server release found on GitHub, with the file for this computer.</summary>
public sealed record UpdateInfo(
    string Version,
    string PageUrl,
    string Notes,
    string FileName,
    string DownloadUrl,
    long Size,
    string? Sha256,
    string? ChecksumsUrl);

/// <summary>
/// Checks the project's GitHub releases for a newer version and downloads its installer (Windows) or
/// archive (Mac, Linux). Only asked when the user clicks Check for updates: nothing is sent on its own. The request
/// goes to api.github.com and carries no data from this server, only "VoltageServer/&lt;version&gt;" as
/// its user agent. A download is used only if its SHA-256 matches the one GitHub (or the release's
/// SHA256SUMS.txt) lists for it.
/// </summary>
public static class Updates
{
    /// <summary>The GitHub repository the releases come from (owner/name).</summary>
    public const string Repository = "SanteriAT/Voltage-Server";

    public static string ReleasesPage => $"https://github.com/{Repository}/releases";

    /// <summary>The release file for this computer, as release.ps1 names it.</summary>
    public static string FileNameFor(string version) =>
        OperatingSystem.IsWindows()
            ? $"VoltageServer-Setup-{version}.exe"
            : OperatingSystem.IsLinux()
            ? $"VoltageServer-linux-{Arch}-{version}.tar.gz"
            : $"VoltageServer-mac-{Arch}-{version}.zip";

    private static string Arch => RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";

    private static HttpClient NewClient(string currentVersion, TimeSpan timeout)
    {
        var http = new HttpClient { Timeout = timeout };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("VoltageServer", currentVersion));
        return http;
    }

    /// <summary>
    /// Returns the newest release if it's newer than <paramref name="currentVersion"/>, or null when this
    /// is the newest. Throws <see cref="UpdateException"/> with a readable message when it can't tell.
    /// </summary>
    public static async Task<UpdateInfo?> CheckAsync(string currentVersion, CancellationToken ct = default, string repository = Repository)
    {
        if (!System.Version.TryParse(currentVersion, out var current))
            throw new UpdateException($"This build's version ({currentVersion}) can't be compared.");

        using var http = NewClient(currentVersion, TimeSpan.FromSeconds(20));
        using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repository}/releases/latest");
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        HttpResponseMessage res;
        try { res = await http.SendAsync(req, ct); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new UpdateException("Couldn't reach GitHub. Check the internet connection and try again.", ex);
        }
        using (res)
        {
            if (res.StatusCode == System.Net.HttpStatusCode.NotFound)
                throw new UpdateException("No releases have been published on GitHub yet.");
            if (!res.IsSuccessStatusCode)
                throw new UpdateException($"GitHub answered {(int)res.StatusCode} {res.ReasonPhrase}. Try again later.");

            using var doc = JsonDocument.Parse(await res.Content.ReadAsStreamAsync(ct));
            var root = doc.RootElement;
            var tag = root.GetProperty("tag_name").GetString() ?? "";
            var versionText = tag.TrimStart('v', 'V');
            if (!System.Version.TryParse(versionText, out var latest))
                throw new UpdateException($"The newest release on GitHub ({tag}) doesn't have a version number.");
            if (Normalize(latest) <= Normalize(current)) return null;

            var page = root.TryGetProperty("html_url", out var h) ? h.GetString() ?? ReleasesPage : ReleasesPage;
            var notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
            var wanted = FileNameFor(versionText);
            JsonElement? file = null;
            string? sums = null;
            foreach (var a in root.GetProperty("assets").EnumerateArray())
            {
                var name = a.GetProperty("name").GetString();
                if (string.Equals(name, wanted, StringComparison.OrdinalIgnoreCase)) file = a;
                else if (string.Equals(name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                    sums = a.GetProperty("browser_download_url").GetString();
            }
            if (file is not { } f)
                throw new UpdateException($"Version {versionText} is out, but its release has no {wanted} to download yet.", page);

            string? sha = null;
            if (f.TryGetProperty("digest", out var d) && d.GetString() is { } digest &&
                digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                sha = digest[7..].ToLowerInvariant();

            return new UpdateInfo(versionText, page, notes.Trim(), wanted,
                f.GetProperty("browser_download_url").GetString()!, f.GetProperty("size").GetInt64(), sha, sums);
        }
    }

    /// <summary>
    /// Downloads the update into <paramref name="folder"/> and checks its SHA-256. Returns the file's
    /// path. A file that doesn't match is deleted and an <see cref="UpdateException"/> thrown.
    /// </summary>
    public static async Task<string> DownloadAsync(UpdateInfo update, string currentVersion, string folder,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        using var http = NewClient(currentVersion, TimeSpan.FromMinutes(30));
        var expected = update.Sha256;
        if (expected == null && update.ChecksumsUrl != null)
        {
            try { expected = FindChecksum(await http.GetStringAsync(update.ChecksumsUrl, ct), update.FileName); }
            catch (HttpRequestException ex) { throw new UpdateException("Couldn't download the release's checksums. Try again later.", ex); }
        }
        if (expected == null)
            throw new UpdateException("GitHub doesn't list a checksum for this file, so it can't be checked. Download it from the release page instead.", update.PageUrl);

        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, update.FileName);
        var part = path + ".part";
        try
        {
            using (var res = await http.GetAsync(update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                if (!res.IsSuccessStatusCode)
                    throw new UpdateException($"The download failed: GitHub answered {(int)res.StatusCode} {res.ReasonPhrase}.");
                var total = res.Content.Headers.ContentLength ?? update.Size;
                await using var src = await res.Content.ReadAsStreamAsync(ct);
                await using var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None);
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buf = new byte[81920];
                long done = 0;
                int n;
                while ((n = await src.ReadAsync(buf, ct)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n), ct);
                    sha.AppendData(buf, 0, n);
                    done += n;
                    if (total > 0) progress?.Report(Math.Min(1.0, (double)done / total));
                }
                var actual = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
                if (actual != expected)
                    throw new UpdateException("The downloaded file doesn't match its checksum, so it wasn't used. Try again, or download it from the release page.", update.PageUrl);
            }
            File.Move(part, path, overwrite: true);
            return path;
        }
        catch (HttpRequestException ex)
        {
            throw new UpdateException("The download was interrupted. Check the internet connection and try again.", ex);
        }
        finally
        {
            try { if (File.Exists(part)) File.Delete(part); } catch { }
        }
    }

    /// <summary>Finds "&lt;sha256&gt;  &lt;name&gt;" (sha256sum format; the name may have a folder) for a file.</summary>
    public static string? FindChecksum(string sums, string fileName)
    {
        foreach (var raw in sums.Split('\n'))
        {
            var line = raw.Trim();
            var space = line.IndexOf(' ');
            if (space != 64) continue;
            var name = line[space..].Trim().TrimStart('*').Replace('\\', '/');
            if (string.Equals(name.Split('/')[^1], fileName, StringComparison.OrdinalIgnoreCase))
                return line[..64].ToLowerInvariant();
        }
        return null;
    }

    // 1.15 and 1.15.0 are the same version.
    private static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));
}

public sealed class UpdateException(string message, string? pageUrl = null, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>Where the user can download it by hand, if there is a release to point to.</summary>
    public string? PageUrl { get; } = pageUrl;

    public UpdateException(string message, Exception inner) : this(message, null, inner) { }
}
