using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace WritingToolkit;

internal sealed record UpdateRelease(string Tag, Version Version, long Size, string Sha256)
{
    public string Page => $"https://github.com/muhamadsyafiee/spofix/releases/tag/{Tag}";
}

internal sealed class GitHubUpdateFeed
{
    private const string Repo = "muhamadsyafiee/spofix";
    private static readonly Uri Latest = new($"https://api.github.com/repos/{Repo}/releases/latest");
    private const long PackageLimit = 256 * 1024 * 1024;
    private static readonly (string Name, long Limit)[] InstallFiles =
    [
        ("Spofix.exe", 384 * 1024 * 1024),
        ("Install.ps1", 256 * 1024),
        ("BrowserExtension/manifest.json", 128 * 1024),
        ("BrowserExtension/background.js", 1024 * 1024),
        ("BrowserExtension/icon.png", 1024 * 1024)
    ];
    private static readonly HttpClient DefaultClient = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    private readonly HttpClient http;
    private readonly string assetName;

    internal GitHubUpdateFeed(HttpClient? http = null, Architecture? architecture = null)
    {
        this.http = http ?? DefaultClient;
        assetName = (architecture ?? RuntimeInformation.ProcessArchitecture) switch
        {
            Architecture.X64 => "Spofix-win-x64.zip",
            Architecture.Arm64 => "Spofix-win-arm64.zip",
            _ => ""
        };
    }

    internal async Task<UpdateRelease?> FindNewerAsync(Version installed, CancellationToken cancellation)
    {
        if (assetName.Length == 0)
            throw new InvalidOperationException("This Windows architecture does not have an update package.");
        using var request = Request(Latest);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        using var response = await http.SendAsync(request, cancellation);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();

        using var json = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(cancellation));
        var release = json.RootElement;
        string? tag = release.GetProperty("tag_name").GetString();
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean() ||
            !TryReadVersion(tag, out Version? version) || version! <= installed)
            return null;

        var match = release.GetProperty("assets").EnumerateArray().FirstOrDefault(asset =>
            asset.GetProperty("name").GetString() == assetName && asset.GetProperty("state").GetString() == "uploaded");
        if (match.ValueKind == JsonValueKind.Undefined)
            throw new InvalidOperationException($"Spofix {version} is published, but its Windows package is unavailable.");

        long size = match.GetProperty("size").GetInt64();
        string? digest = match.TryGetProperty("digest", out var value) ? value.GetString() : null;
        if (size is <= 0 or > PackageLimit ||
            digest is not { Length: 71 } || !digest.StartsWith("sha256:", StringComparison.Ordinal) ||
            !digest.AsSpan(7).ToArray().All(Uri.IsHexDigit) ||
            match.GetProperty("browser_download_url").GetString() != DownloadUri(tag!).AbsoluteUri)
            throw new InvalidOperationException("The published Windows package could not be verified.");

        return new(tag!, version!, size, digest[7..]);
    }

    internal async Task StageAsync(UpdateRelease release, string folder, IProgress<int> progress, CancellationToken cancellation)
    {
        string archive = Path.Combine(folder, "package.zip");
        using (var response = await OpenDownloadAsync(DownloadUri(release.Tag), cancellation))
        using (var checksum = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        {
            if (response.Content.Headers.ContentLength is long length && length != release.Size)
                throw new InvalidDataException("The update download size does not match GitHub.");
            using var input = await response.Content.ReadAsStreamAsync(cancellation);
            await using var output = new FileStream(archive, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                128 * 1024, FileOptions.Asynchronous);
            byte[] buffer = new byte[128 * 1024];
            long total = 0;
            int previousPercent = -1;
            int count;
            while ((count = await input.ReadAsync(buffer, cancellation)) > 0)
            {
                total += count;
                if (total > release.Size)
                    throw new InvalidDataException("The update download is larger than expected.");
                checksum.AppendData(buffer.AsSpan(0, count));
                await output.WriteAsync(buffer.AsMemory(0, count), cancellation);
                int percent = (int)(total * 100 / release.Size);
                if (percent != previousPercent)
                {
                    progress.Report(percent);
                    previousPercent = percent;
                }
            }
            if (total != release.Size || !CryptographicOperations.FixedTimeEquals(checksum.GetHashAndReset(), Convert.FromHexString(release.Sha256)))
                throw new InvalidDataException("The update checksum did not match GitHub.");
        }

        using (var zip = ZipFile.OpenRead(archive))
        {
            foreach (var (name, limit) in InstallFiles)
            {
                var matches = zip.Entries.Where(item => item.FullName.Replace('\\', '/') == name).ToArray();
                if (matches is not [{ Length: > 0 } entry] || entry.Length > limit)
                    throw new InvalidDataException("The update package is incomplete.");
                string destination = Path.Combine(folder, name);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                using var source = entry.Open();
                await using var destinationFile = new FileStream(destination, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, 128 * 1024, FileOptions.Asynchronous);
                byte[] buffer = new byte[128 * 1024];
                long left = entry.Length;
                int count;
                while ((count = await source.ReadAsync(buffer, cancellation)) > 0)
                {
                    left -= count;
                    if (left < 0)
                        throw new InvalidDataException("The update package has invalid file sizes.");
                    await destinationFile.WriteAsync(buffer.AsMemory(0, count), cancellation);
                }
                if (left != 0)
                    throw new InvalidDataException("The update package is incomplete.");
            }
        }
        File.Delete(archive);
    }

    private async Task<HttpResponseMessage> OpenDownloadAsync(Uri uri, CancellationToken cancellation)
    {
        for (int i = 0; i < 5; i++)
        {
            if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length > 0 ||
                uri.Host is not ("github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                throw new InvalidDataException("The update download redirected outside GitHub.");
            using var request = Request(uri);
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation);
            if (response.IsSuccessStatusCode)
                return response;
            Uri? redirect = response.Headers.Location;
            int status = (int)response.StatusCode;
            response.Dispose();
            if (status is not (301 or 302 or 303 or 307 or 308) || redirect is null)
                throw new HttpRequestException($"GitHub returned HTTP {status} for the update package.");
            uri = redirect.IsAbsoluteUri ? redirect : new Uri(uri, redirect);
        }
        throw new HttpRequestException("GitHub redirected the update download too many times.");
    }

    private Uri DownloadUri(string tag) => new($"https://github.com/{Repo}/releases/download/{tag}/{assetName}");

    private static HttpRequestMessage Request(Uri uri)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd("Spofix-Updates/1");
        return request;
    }

    private static bool TryReadVersion(string? tag, out Version? version)
    {
        version = null;
        return tag is { Length: > 1 } && tag[0] == 'v' && Version.TryParse(tag.AsSpan(1), out version) &&
               version.Build >= 0 && version.Revision == -1 && tag == $"v{version}";
    }
}
