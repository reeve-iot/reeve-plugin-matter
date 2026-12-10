using System.Buffers;
using System.Globalization;
using System.Net;
using System.Security.Authentication;
using System.Text;
using System.Text.RegularExpressions;
using Reeve.PluginAbstractions;

namespace Reeve.Plugins.Matter.VendorPacks;

public abstract record VendorPackFetchResult
{
    public sealed record Fetched(VendorPackBundle Bundle, string? ETag, IReadOnlyList<string> Warnings) : VendorPackFetchResult;

    public sealed record NotModified : VendorPackFetchResult;

    public sealed record Failed(string Locator, string Error, VendorPackIssueLevel Level = VendorPackIssueLevel.Fetch)
        : VendorPackFetchResult
    {
        public VendorPackIssue ToIssue(string pack) => new(Level, pack, Locator, Error);
    }
}

public sealed partial class VendorPackFetcher(HttpClient http, TimeSpan? requestTimeout = null, TimeSpan? fetchTimeout = null)
{
    public const int MaxFileBytes = 1024 * 1024;
    public const int MaxPackBytes = 4 * 1024 * 1024;
    public const int MaxMessageChars = 300;
    public const int MaxETagChars = 256;
    public const string ManifestLocator = "pack.json";
    public const string SourceLocator = "source";
    public const string UnknownUrl = "(not an http(s) URL)";

    public const string Withheld =
        "the reason is withheld: a credential in the source URL is not supported, and a failure may quote it";
    public static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan DefaultFetchTimeout = TimeSpan.FromMinutes(2);

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private readonly TimeSpan _requestTimeout = requestTimeout ?? DefaultRequestTimeout;
    private readonly TimeSpan _fetchTimeout = fetchTimeout ?? DefaultFetchTimeout;

    [GeneratedRegex(@"(?<=//)[^/@\s]*@")] private static partial Regex UserInfoPattern();

    [GeneratedRegex("^(?:W/)?\"[\\x21\\x23-\\x7E]*\"\\z")] private static partial Regex EntityTagPattern();

    public static string? SafeETag(string? etag) =>
        etag is { Length: <= MaxETagChars } && EntityTagPattern().IsMatch(etag) ? etag : null;

    public async Task<VendorPackFetchResult> FetchAsync(string url, string? etag, CancellationToken ct)
    {
        if (!TryParseSource(url, out var configured))
            return Fail(url, SourceLocator, "the source is not an http:// or https:// URL", VendorPackIssueLevel.Source);
        var manifestUri = Anonymous(configured);

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(_fetchTimeout);
        var warnings = new List<string>();
        var at = ManifestLocator;
        try
        {
            if (await DownloadAsync(manifestUri, at, etag, MaxFileBytes, false, warnings, budget.Token).ConfigureAwait(false)
                is not { } manifestDownload)
                return new VendorPackFetchResult.NotModified();
            var used = manifestDownload.Body.Length;
            var manifest = Decode(manifestDownload.Body, at, VendorPackIssueLevel.Manifest);

            var issues = new List<VendorPackIssue>();
            if (VendorPackManifestReader.Read(ManifestLocator, manifest, issues, out var fault) is not { } parsed)
                return Fail(url, at, $"{at} is not a valid manifest: {fault}", VendorPackIssueLevel.Manifest);
            var files = new List<(string Path, Uri Uri)>();
            var claimed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var path in parsed.Zap)
            {
                if (Resolve(manifestUri, path) is not { } uri)
                    return Fail(url, path, $"{path} is outside the pack's directory", VendorPackIssueLevel.Manifest);
                if (!claimed.Add(uri.AbsoluteUri))
                    return Fail(url, path, $"{path} names a file an earlier entry already names",
                        VendorPackIssueLevel.Manifest);
                files.Add((path, uri));
            }

            var zap = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var (path, uri) in files)
            {
                at = path;
                var cap = Math.Min(MaxFileBytes, MaxPackBytes - used);
                var file = await DownloadAsync(uri, path, null, cap, cap < MaxFileBytes, warnings, budget.Token).ConfigureAwait(false);
                used += file!.Body.Length;
                zap[path] = Decode(file.Body, path, VendorPackIssueLevel.Fetch);
            }

            return new VendorPackFetchResult.Fetched(new VendorPackBundle(manifest, zap), manifestDownload.ETag, warnings);
        }
        catch (FetchFaultException fault)
        {
            ct.ThrowIfCancellationRequested();
            return Fail(url, fault.Locator, fault.Message, fault.Level);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && budget.IsCancellationRequested)
        {
            return Fail(url, at, $"the pack took longer than {Seconds(_fetchTimeout)} s to fetch (at {at})");
        }
        catch (Exception ex)
        {
            ct.ThrowIfCancellationRequested();
            return Fail(url, at, Describe(ex, at));
        }
    }

    internal static Uri? Resolve(Uri manifest, string path)
    {
        if (path.Length == 0 || path.EndsWith('/')
            || path.Any(c => c is '\\' or '%' or '?' or '#' or ';' || char.IsWhiteSpace(c) || char.IsControl(c)))
            return null;
        var home = new Uri(Anonymous(manifest), "./");
        if (!Uri.TryCreate(home, path, out var target)) return null;
        return target.Scheme == home.Scheme && target.IdnHost == home.IdnHost && target.Port == home.Port
            && target.UserInfo.Length == 0 && target.Query.Length == 0 && target.Fragment.Length == 0
            && target.AbsolutePath.Length > home.AbsolutePath.Length && !target.AbsolutePath.EndsWith('/')
            && target.AbsolutePath.StartsWith(home.AbsolutePath, StringComparison.Ordinal)
                ? target
                : null;
    }

    internal static bool TryParseSource(string url, out Uri uri) =>
        Uri.TryCreate(url, UriKind.Absolute, out uri!) && uri.Scheme is "http" or "https";

    public static string SafeUrl(string url)
    {
        if (!TryParseSource(url, out var uri)) return UnknownUrl;
        try
        {
            var host = uri.HostNameType == UriHostNameType.IPv6 ? $"[{uri.IdnHost}]" : uri.IdnHost;
            var port = uri.IsDefaultPort ? "" : $":{uri.Port}";
            return Clean($"{uri.Scheme}://{host}{port}/{uri.GetComponents(UriComponents.Path, UriFormat.UriEscaped)}");
        }
        catch (UriFormatException)
        {
            return UnknownUrl;
        }
    }

    public static string WithoutCredentials(string text, string url)
    {
        url = url.Trim();
        if (CarriesCredential(url)) return Withheld;
        if (url.Length > 0) text = text.Replace(url, SafeUrl(url), StringComparison.Ordinal);
        return UserInfoPattern().Replace(text, "***@");
    }

    public static bool CarriesCredential(string url)
    {
        url = url.Trim();
        return TryParseSource(url, out var uri)
            ? uri.Query.Length > 0 || uri.UserInfo.Length > 0
            : url.Contains('?', StringComparison.Ordinal) || url.Contains('@', StringComparison.Ordinal);
    }

    private sealed record Download(byte[] Body, string? ETag);

    private sealed class FetchFaultException(string locator, string message, VendorPackIssueLevel level = VendorPackIssueLevel.Fetch)
        : Exception(message)
    {
        public string Locator { get; } = locator;

        public VendorPackIssueLevel Level { get; } = level;
    }

    private static Uri Anonymous(Uri uri) =>
        uri.UserInfo.Length == 0 ? uri : new UriBuilder(uri) { UserName = string.Empty, Password = string.Empty }.Uri;

    private static string Origin(Uri uri) => uri.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped);

    private async Task<Download?> DownloadAsync(
        Uri uri, string locator, string? etag, int cap, bool packLimited, List<string> warnings, CancellationToken budget)
    {
        using var perRequest = CancellationTokenSource.CreateLinkedTokenSource(budget);
        perRequest.CancelAfter(_requestTimeout);
        try
        {
            var conditional = SafeETag(etag);
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            if (conditional is not null) request.Headers.TryAddWithoutValidation("If-None-Match", conditional);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, perRequest.Token)
                .ConfigureAwait(false);
            if (conditional is not null && response.StatusCode == HttpStatusCode.NotModified) return null;
            if (!response.IsSuccessStatusCode) throw new FetchFaultException(locator, $"{locator} answered {(int)response.StatusCode}");
            if (response.RequestMessage?.RequestUri is { } landed && Origin(landed) != Origin(uri))
            {
                // An https source says the operator wants the pack as its server sent it. Plain http after a redirect can be
                // rewritten by anyone on the path, and a pack decides which commands a canonical control sends.
                if (uri.Scheme == Uri.UriSchemeHttps && landed.Scheme != Uri.UriSchemeHttps)
                    throw new FetchFaultException(locator, Clean(
                        $"{locator} was redirected from https to plain http ({SafeUrl(landed.AbsoluteUri)}); "
                        + "the pack is refused because plain http can be altered in transit"));
                warnings.Add(Clean($"{locator} was served from another origin: {SafeUrl(landed.AbsoluteUri)}"));
            }

            var body = await ReadCappedAsync(response, locator, cap, packLimited, perRequest.Token).ConfigureAwait(false);
            return new Download(body, SafeETag(response.Headers.ETag?.ToString()));
        }
        catch (OperationCanceledException) when (perRequest.IsCancellationRequested && !budget.IsCancellationRequested)
        {
            throw new FetchFaultException(locator, $"{locator} did not answer in time");
        }
    }

    private static async Task<byte[]> ReadCappedAsync(
        HttpResponseMessage response, string locator, int cap, bool packLimited, CancellationToken ct)
    {
        string TooLarge() => packLimited
            ? $"the pack is larger than {MaxPackBytes} bytes; {locator} does not fit"
            : $"{locator} is larger than {MaxFileBytes} bytes";

        if (response.Content.Headers.ContentLength > cap) throw new FetchFaultException(locator, TooLarge());
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var body = new MemoryStream();
        var chunk = ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            int read;
            while ((read = await stream.ReadAsync(chunk.AsMemory(0, (int)Math.Min(chunk.Length, cap + 1L - body.Length)), ct)
                       .ConfigureAwait(false)) > 0)
            {
                await body.WriteAsync(chunk.AsMemory(0, read), ct).ConfigureAwait(false);
                if (body.Length > cap) throw new FetchFaultException(locator, TooLarge());
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
        }
        return body.ToArray();
    }

    private static string Decode(byte[] bytes, string locator, VendorPackIssueLevel level)
    {
        var text = bytes.AsSpan();
        if (text.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) text = text[3..];
        try
        {
            return StrictUtf8.GetString(text);
        }
        catch (DecoderFallbackException)
        {
            throw new FetchFaultException(locator, $"{locator} is not valid UTF-8 text", level);
        }
    }

    private static string Describe(Exception ex, string at)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            if (e is AuthenticationException auth) return $"{at}: the https certificate did not validate: {auth.Message}";
            if (e is PluginEgressNotAllowedException egress) return $"{at}: the plugin may not reach host '{egress.Host}'";
        }
        var messages = new List<string>();
        for (var e = ex; e is not null && messages.Count < 3; e = e.InnerException)
            if (!messages.Contains(e.Message)) messages.Add(e.Message);
        return $"{at} could not be fetched: {string.Join(": ", messages)}";
    }

    private static VendorPackFetchResult.Failed Fail(
        string url, string locator, string message, VendorPackIssueLevel level = VendorPackIssueLevel.Fetch) =>
        new(locator, Clean(WithoutCredentials(message, url)), level);

    private static string Clean(string text) => ManifestJson.Clip(text, MaxMessageChars, MaxMessageChars);

    private static string Seconds(TimeSpan span) => span.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);
}
