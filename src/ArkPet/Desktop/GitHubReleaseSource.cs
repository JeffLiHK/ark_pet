using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace ArkPet.Windows.Desktop;

internal static class GitHubReleaseSource
{
    internal const int MaxManifestSize = 16 * 1024;
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(30) };
    private static readonly HttpClient NoRedirectClient = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(30)
    };
    private static readonly JsonSerializerOptions ManifestJsonOptions = new(JsonSerializerDefaults.Web);
    private static long _apiRetryAfter;

    static GitHubReleaseSource()
    {
        Client.DefaultRequestHeaders.UserAgent.ParseAdd("ArkPet-Windows");
        NoRedirectClient.DefaultRequestHeaders.UserAgent.ParseAdd("ArkPet-Windows");
    }

    internal static async Task<string?> LoadReleaseNotesAsync(GitHubReleaseNotes notes, CancellationToken token)
    {
        if (notes.Body is not null)
        {
            return notes.Body;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        CancellationToken requestToken = timeout.Token;
        string? feedNotes = await TryLoadReleaseFeedNotesAsync(notes, requestToken);
        if (feedNotes is not null)
        {
            return feedNotes;
        }

        try
        {
            string tag = Uri.EscapeDataString(notes.Tag);
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"https://api.github.com/repos/{notes.Repository}/releases/tags/{tag}");
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            using HttpResponseMessage response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, requestToken);
            response.EnsureSuccessStatusCode();
            byte[]? payload = await ReadBoundedBytesAsync(response.Content, 1024 * 1024, requestToken);
            GitHubRelease? release = payload is null ? null : JsonSerializer.Deserialize<GitHubRelease>(payload, ManifestJsonOptions);
            return release?.Tag == notes.Tag ? release.Body : null;
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or OperationCanceledException)
        {
            return null;
        }
    }

    private static async Task<string?> TryLoadReleaseFeedNotesAsync(GitHubReleaseNotes notes, CancellationToken token)
    {
        try
        {
            using HttpResponseMessage response = await Client.GetAsync(
                $"https://github.com/{notes.Repository}/releases.atom", HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            byte[]? payload = await ReadBoundedBytesAsync(response.Content, 2 * 1024 * 1024, token);
            if (payload is null)
            {
                return null;
            }

            using var stream = new MemoryStream(payload);
            XNamespace atom = "http://www.w3.org/2005/Atom";
            string page = notes.Page.AbsoluteUri;
            string? html = XDocument.Load(stream).Root?.Elements(atom + "entry")
                .FirstOrDefault(entry => entry.Elements(atom + "link").Any(link => (string?)link.Attribute("href") == page))
                ?.Element(atom + "content")?.Value;
            if (string.IsNullOrWhiteSpace(html))
            {
                return null;
            }

            const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.NonBacktracking;
            string text = Regex.Replace(html, @"<li(?:\s[^>]*)?>", "• ", options);
            text = Regex.Replace(text, @"(?:</(?:p|li|h[1-6]|div)>|<br\s*/?>)\s*", "\n", options);
            text = WebUtility.HtmlDecode(Regex.Replace(text, "<[^>]+>", string.Empty, options)).Trim();
            return text.Length > 0 ? text : null;
        }
        catch (Exception error) when (error is HttpRequestException or IOException or XmlException or OperationCanceledException)
        {
            return null;
        }
    }

    internal static async Task<GitHubRelease?> GetLatestAsync(string repository, string manifestName,
        CancellationToken token, params string[] fallbackAssets)
    {
        ManifestResolution manifest = await TryGetLatestFromManifestAsync(repository, manifestName, token);
        if (manifest.Kind == ManifestResolutionKind.NoRelease)
        {
            return null;
        }
        if (manifest.Kind == ManifestResolutionKind.Resolved)
        {
            return manifest.Release;
        }

        if (fallbackAssets.Length > 0)
        {
            try
            {
                return await GetLatestFromReleasePageAsync(repository, manifest.Tag, fallbackAssets, token);
            }
            catch (Exception error) when (!token.IsCancellationRequested &&
                error is InvalidDataException or HttpRequestException &&
                Volatile.Read(ref _apiRetryAfter) <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            {
            }
        }

        return await GetLatestFromApiAsync(repository, token);
    }

    private static async Task<ManifestResolution> TryGetLatestFromManifestAsync(string repository, string manifestName,
        CancellationToken token)
    {
        string encodedManifest = Uri.EscapeDataString(manifestName);
        var latestUri = new Uri($"https://github.com/{repository}/releases/latest/download/{encodedManifest}");
        using var headRequest = new HttpRequestMessage(HttpMethod.Head, latestUri);
        using HttpResponseMessage redirect = await NoRedirectClient.SendAsync(headRequest, HttpCompletionOption.ResponseHeadersRead, token);
        if (redirect.StatusCode == HttpStatusCode.NotFound)
        {
            return ManifestResolution.NoRelease;
        }

        if (redirect.StatusCode is not (HttpStatusCode.MovedPermanently or HttpStatusCode.Found or
            HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect) ||
            redirect.Headers.Location is not { } location)
        {
            return ManifestResolution.Fallback(null);
        }

        Uri targetUri = location.IsAbsoluteUri ? location : new Uri(latestUri, location);
        if (targetUri is not { Scheme: "https", Host: "github.com", IsDefaultPort: true, UserInfo.Length: 0 })
        {
            return ManifestResolution.Fallback(null);
        }

        if (targetUri.AbsolutePath.Equals($"/{repository}/releases", StringComparison.OrdinalIgnoreCase))
        {
            return ManifestResolution.NoRelease;
        }

        string downloadPrefix = $"/{repository}/releases/download/";
        string downloadSuffix = $"/{encodedManifest}";
        if (!targetUri.AbsolutePath.StartsWith(downloadPrefix, StringComparison.OrdinalIgnoreCase) ||
            !targetUri.AbsolutePath.EndsWith(downloadSuffix, StringComparison.OrdinalIgnoreCase))
        {
            return ManifestResolution.Fallback(null);
        }

        int tagLength = targetUri.AbsolutePath.Length - downloadPrefix.Length - downloadSuffix.Length;
        if (tagLength <= 0)
        {
            return ManifestResolution.Fallback(null);
        }

        string encodedTag = targetUri.AbsolutePath.Substring(downloadPrefix.Length, tagLength);
        if (encodedTag.Contains('/'))
        {
            return ManifestResolution.Fallback(null);
        }

        string tag = Uri.UnescapeDataString(encodedTag);
        if (!IsReleaseTag(tag))
        {
            return ManifestResolution.Fallback(null);
        }

        using var manifestRequest = new HttpRequestMessage(HttpMethod.Get, targetUri);
        using HttpResponseMessage manifestResponse = await Client.SendAsync(manifestRequest, HttpCompletionOption.ResponseHeadersRead, token);
        if (!manifestResponse.IsSuccessStatusCode || manifestResponse.Content.Headers.ContentLength is > MaxManifestSize)
        {
            return ManifestResolution.Fallback(tag);
        }

        byte[]? manifestBytes = await ReadBoundedBytesAsync(manifestResponse.Content, MaxManifestSize, token);
        if (manifestBytes is null or { Length: 0 })
        {
            return ManifestResolution.Fallback(tag);
        }

        ReleaseManifestDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<ReleaseManifestDocument>(manifestBytes, ManifestJsonOptions);
        }
        catch (JsonException)
        {
            return ManifestResolution.Fallback(tag);
        }

        if (document is null ||
            (document.Tag is { Length: > 0 } manifestTag && !manifestTag.Equals(tag, StringComparison.OrdinalIgnoreCase)) ||
            (document.AssetVersion is { Length: > 0 } assetVersion && !$"v{assetVersion}".Equals(tag, StringComparison.OrdinalIgnoreCase)) ||
            document.Assets is not { Length: > 0 })
        {
            return ManifestResolution.Fallback(tag);
        }

        string escapedTag = Uri.EscapeDataString(tag);
        GitHubAsset[] assets = document.Assets
            .Where(asset => IsValidAssetName(asset.Name) && asset.Size > 0 && IsValidDigest(asset.Digest))
            .Select(asset => new GitHubAsset(asset.Name!, asset.Size, asset.Digest,
                $"https://github.com/{repository}/releases/download/{escapedTag}/{Uri.EscapeDataString(asset.Name!)}"))
            .ToArray();
        return assets.Length > 0
            ? ManifestResolution.Resolved(new GitHubRelease(tag, assets, manifestBytes))
            : ManifestResolution.Fallback(tag);
    }

    private static async Task<GitHubRelease?> GetLatestFromApiAsync(string repository, CancellationToken token)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repository}/releases/latest");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using HttpResponseMessage response = await Client.SendAsync(request, token);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        if (response.StatusCode == HttpStatusCode.TooManyRequests ||
            (response.StatusCode == HttpStatusCode.Forbidden &&
                (response.Headers.RetryAfter is not null ||
                    (response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining) && remaining.Contains("0")))))
        {
            long retryAfter = (response.Headers.RetryAfter?.Date ??
                now + (response.Headers.RetryAfter?.Delta ?? TimeSpan.FromMinutes(1))).ToUnixTimeSeconds();
            if (response.Headers.TryGetValues("X-RateLimit-Reset", out var resets) &&
                long.TryParse(resets.FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out long reset))
            {
                retryAfter = Math.Max(retryAfter, reset);
            }
            Volatile.Write(ref _apiRetryAfter, retryAfter);
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<GitHubRelease>(token) ??
            throw new InvalidDataException("GitHub 發行資料無法辨識。");
    }

    private static async Task<GitHubRelease?> GetLatestFromReleasePageAsync(string repository, string? knownTag,
        string[] assetNames, CancellationToken token)
    {
        string tag;
        if (knownTag is not null)
        {
            tag = knownTag;
        }
        else
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, $"https://github.com/{repository}/releases/latest");
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/html"));
            using HttpResponseMessage release = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if (release.StatusCode == HttpStatusCode.NotFound)
            {
                return null;
            }
            release.EnsureSuccessStatusCode();

            string tagPrefix = $"/{repository}/releases/tag/";
            if (release.RequestMessage?.RequestUri is not { Scheme: "https", Host: "github.com", IsDefaultPort: true } page ||
                !page.AbsolutePath.StartsWith(tagPrefix, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("無法從 GitHub 發行頁確認最新版本。");
            }
            tag = Uri.UnescapeDataString(page.AbsolutePath[tagPrefix.Length..]);
            if (!IsReleaseTag(tag))
            {
                throw new InvalidDataException("GitHub 發行頁的版本格式無法辨識。");
            }
        }

        string encodedTag = Uri.EscapeDataString(tag);
        using var assetsRequest = new HttpRequestMessage(HttpMethod.Get,
            $"https://github.com/{repository}/releases/expanded_assets/{encodedTag}");
        assetsRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/html"));
        using HttpResponseMessage assets = await Client.SendAsync(assetsRequest, token);
        assets.EnsureSuccessStatusCode();
        string markup = await assets.Content.ReadAsStringAsync(token);
        Match[] rows = Regex.Matches(markup, @"<li\b[^>]*>.*?</li>",
            RegexOptions.Singleline | RegexOptions.NonBacktracking).Cast<Match>().ToArray();
        GitHubAsset?[] packages = await Task.WhenAll(assetNames.Select(name => ReadAssetAsync(name)));
        if (packages.All(asset => asset is null))
        {
            throw new InvalidDataException("GitHub 發行頁沒有可驗證的附件。");
        }
        return new(tag, packages.OfType<GitHubAsset>().ToArray());

        async Task<GitHubAsset?> ReadAssetAsync(string name)
        {
            string path = $"/{repository}/releases/download/{encodedTag}/{Uri.EscapeDataString(name)}";
            Match? row = rows.FirstOrDefault(row => row.Value.Contains($"href=\"{path}\"", StringComparison.OrdinalIgnoreCase));
            if (row is null)
            {
                return null;
            }
            Match digest = Regex.Match(row.Value, @"\bvalue=""(sha256:[0-9a-fA-F]{64})""", RegexOptions.NonBacktracking);
            if (!digest.Success)
            {
                return null;
            }

            string url = "https://github.com" + path;
            try
            {
                using var head = new HttpRequestMessage(HttpMethod.Head, url);
                using HttpResponseMessage download = await Client.SendAsync(head, HttpCompletionOption.ResponseHeadersRead, token);
                return download.IsSuccessStatusCode && download.Content.Headers.ContentLength is > 0 and var size
                    ? new(name, size, digest.Groups[1].Value, url) : null;
            }
            catch (Exception error) when (!token.IsCancellationRequested &&
                error is HttpRequestException or OperationCanceledException)
            {
                // A missing optional attachment must not block the main package.
                return null;
            }
        }
    }

    private static async Task<byte[]?> ReadBoundedBytesAsync(HttpContent content, int maxBytes, CancellationToken token)
    {
        await using Stream stream = await content.ReadAsStreamAsync(token);
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[4096];
        int read;
        while ((read = await stream.ReadAsync(chunk, token)) > 0)
        {
            if (buffer.Length + read > maxBytes)
            {
                return null;
            }
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    private static bool IsReleaseTag(string tag) =>
        tag is { Length: > 1 } && (tag[0] is 'v' or 'V') && Version.TryParse(tag[1..], out _);

    private static bool IsValidAssetName(string? name) =>
        !string.IsNullOrWhiteSpace(name) &&
        name.IndexOfAny(['/', '\\']) < 0 &&
        name is not ("." or "..");

    private static bool IsValidDigest(string? digest) =>
        digest is { Length: 71 } &&
        digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) &&
        digest[7..].All(char.IsAsciiHexDigit);

    internal static ReleasePackage? FindPackage(string repository, GitHubRelease release, string name)
    {
        GitHubAsset? asset = release.Assets?.FirstOrDefault(asset => asset.Name == name);
        if (release.Tag is not { Length: > 0 } tag ||
            asset is not { Size: > 0 } ||
            !IsValidDigest(asset.Digest) ||
            !Uri.TryCreate(asset.Download, UriKind.Absolute, out Uri? uri) ||
            uri.Scheme != Uri.UriSchemeHttps || uri.Host != "github.com" || !uri.IsDefaultPort ||
            uri.UserInfo.Length != 0 ||
            !uri.AbsolutePath.Equals($"/{repository}/releases/download/{Uri.EscapeDataString(tag)}/{name}", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return new ReleasePackage(uri, Convert.FromHexString(asset.Digest![7..]), asset.Size);
    }

    internal static async Task DownloadAsync(ReleasePackage package, Stream destination, CancellationToken token,
        Action<int>? reportPercentage = null)
    {
        using var downloadTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        downloadTimeout.CancelAfter(TimeSpan.FromMinutes(15));
        CancellationToken downloadToken = downloadTimeout.Token;
        reportPercentage?.Invoke(0);
        using HttpResponseMessage response = await Client.GetAsync(package.DownloadUri, HttpCompletionOption.ResponseHeadersRead, downloadToken);
        response.EnsureSuccessStatusCode();
        await using Stream source = await response.Content.ReadAsStreamAsync(downloadToken);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[81920];
        long remaining = package.Size;
        int lastPercentage = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, downloadToken)) > 0)
        {
            remaining -= read;
            if (remaining < 0)
            {
                throw new InvalidDataException("下載檔案大小與 GitHub 發行資料不符。");
            }

            hash.AppendData(buffer, 0, read);
            await destination.WriteAsync(buffer.AsMemory(0, read), downloadToken);
            if (reportPercentage is not null)
            {
                int percentage = (int)((package.Size - remaining) * 100d / package.Size);
                if (percentage > lastPercentage)
                {
                    lastPercentage = percentage;
                    reportPercentage(percentage);
                }
            }
        }

        if (remaining != 0)
        {
            throw new InvalidDataException("檔案下載不完整。");
        }

        if (!CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), package.Sha256))
        {
            throw new InvalidDataException("下載檔案的 SHA-256 驗證失敗。");
        }
    }

    private enum ManifestResolutionKind
    {
        NoRelease,
        Fallback,
        Resolved
    }

    private readonly record struct ManifestResolution(ManifestResolutionKind Kind, GitHubRelease? Release, string? Tag)
    {
        internal static ManifestResolution NoRelease { get; } = new(ManifestResolutionKind.NoRelease, null, null);
        internal static ManifestResolution Fallback(string? tag) => new(ManifestResolutionKind.Fallback, null, tag);
        internal static ManifestResolution Resolved(GitHubRelease release) => new(ManifestResolutionKind.Resolved, release, release.Tag);
    }

    private sealed record ReleaseManifestDocument(string? Tag, string? AssetVersion, ReleaseManifestAsset[]? Assets);

    private sealed record ReleaseManifestAsset(string? Name, long Size, string? Digest);
}

internal sealed record ReleasePackage(Uri DownloadUri, byte[] Sha256, long Size);

internal sealed record GitHubRelease([property: JsonPropertyName("tag_name")] string? Tag, GitHubAsset[]? Assets,
    [property: JsonIgnore] byte[]? ManifestBytes = null, string? Body = null);

internal sealed record GitHubReleaseNotes(string Repository, string Tag, string? Body)
{
    internal Uri Page => new($"https://github.com/{Repository}/releases/tag/{Uri.EscapeDataString(Tag)}");
}

internal sealed record GitHubAsset(string Name, long Size, string? Digest,
    [property: JsonPropertyName("browser_download_url")] string? Download);
