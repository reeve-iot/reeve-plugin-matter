using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Reeve.PluginAbstractions.ObjectStorage;

namespace Reeve.Plugins.Matter.VendorPacks;

public sealed record VendorPackBundle(string Manifest, SortedDictionary<string, string> Zap);

public sealed record VendorPackPointer(
    string Url, string? BundleHash, string? ETag, DateTimeOffset? FetchedAtUtc, DateTimeOffset LastAttemptUtc,
    string? LastError, VendorPackIssueLevel? LastErrorLevel = null);

public sealed partial class VendorPackStore(IObjectStorage storage)
{
    private static readonly VendorPackJson Json = new(new JsonSerializerOptions(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });

    public const string BundlePrefix = "vendor-packs/bundles/";

    public const string SourcePrefix = "vendor-packs/sources/";

    public static string BundleKey(string hash) => $"{BundlePrefix}{hash}.json";

    public static string PointerKey(string url) => $"{SourcePrefix}{SourceId(url)[..32]}.json";

    public async Task<string> PutBundleAsync(VendorPackBundle bundle, CancellationToken ct)
    {
        var ordinal = bundle with { Zap = new SortedDictionary<string, string>(bundle.Zap, StringComparer.Ordinal) };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(ordinal, Json.VendorPackBundle);
        var hash = Sha256(bytes);
        var key = BundleKey(hash);
        var existing = await storage.GetBytesAsync(key, ct).ConfigureAwait(false);
        if (existing is null || Sha256(existing) != hash)
            await storage.PutBytesAsync(key, bytes, ct: ct).ConfigureAwait(false);
        return hash;
    }

    public Task<bool> DeleteBundleAsync(string hash, CancellationToken ct) => storage.DeleteAsync(BundleKey(hash), ct);

    public async Task<bool> TryReclaimBundleAsync(string hash, CancellationToken ct)
    {
        await foreach (var key in storage.ListKeysAsync(SourcePrefix, ct).ConfigureAwait(false))
        {
            var bytes = await storage.GetBytesAsync(key, ct).ConfigureAwait(false);
            if (bytes is not null && Deserialize(bytes, Json.StoredPointer) is { BundleHash: { } named }
                && string.Equals(named, hash, StringComparison.Ordinal))
                return false;
        }
        return await DeleteBundleAsync(hash, ct).ConfigureAwait(false);
    }

    public async Task<VendorPackBundle?> GetBundleAsync(string hash, CancellationToken ct)
    {
        var bytes = await storage.GetBytesAsync(BundleKey(hash), ct).ConfigureAwait(false);
        if (bytes is null || Sha256(bytes) != hash) return null;
        if (Deserialize(bytes, Json.StoredBundle) is not { Manifest: { } manifest, Zap: { } stored }) return null;
        var zap = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, xml) in stored)
        {
            if (xml is null) return null;
            zap[name] = xml;
        }
        return new VendorPackBundle(manifest, zap);
    }

    public async Task<VendorPackPointer?> GetPointerAsync(string url, CancellationToken ct)
    {
        var bytes = await storage.GetBytesAsync(PointerKey(url), ct).ConfigureAwait(false);
        var stored = bytes is null ? null : Deserialize(bytes, Json.StoredPointer);
        return stored is not null && stored.Source == SourceId(url)
            ? new VendorPackPointer(url, stored.BundleHash, VendorPackFetcher.SafeETag(stored.ETag),
                stored.FetchedAtUtc, stored.LastAttemptUtc, StoredLastError(stored.LastError, url),
                StoredLevel(stored.LastErrorLevel))
            : null;
    }

    public Task PutPointerAsync(VendorPackPointer pointer, CancellationToken ct)
    {
        var stored = new StoredPointer(SourceId(pointer.Url), pointer.BundleHash,
            VendorPackFetcher.SafeETag(pointer.ETag), pointer.FetchedAtUtc, pointer.LastAttemptUtc,
            StoredLastError(pointer.LastError, pointer.Url),
            pointer.LastError is null ? null : pointer.LastErrorLevel?.ToString());
        return storage.PutBytesAsync(PointerKey(pointer.Url), JsonSerializer.SerializeToUtf8Bytes(stored, Json.StoredPointer), ct: ct);
    }

    private static T? Deserialize<T>(byte[] bytes, JsonTypeInfo<T> type) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize(bytes, type);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string SourceId(string url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return Sha256(Encoding.UTF8.GetBytes(url.Trim()));
    }

    public const int MaxLastErrorChars = 512;

    private static string? StoredLastError(string? lastError, string url) =>
        string.IsNullOrEmpty(lastError)
            ? lastError
            : ManifestJson.Clip(VendorPackFetcher.WithoutCredentials(lastError, url), MaxLastErrorChars,
                MaxLastErrorChars);

    private static VendorPackIssueLevel? StoredLevel(string? level) =>
        level is not null && !char.IsAsciiDigit(level.FirstOrDefault())
        && !level.Contains(',', StringComparison.Ordinal)
        && Enum.TryParse<VendorPackIssueLevel>(level, out var parsed) && Enum.IsDefined(parsed)
            ? parsed
            : null;

    private static string Sha256(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private sealed record StoredBundle(string? Manifest, Dictionary<string, string?>? Zap);

    private sealed record StoredPointer(
        string? Source, string? BundleHash, string? ETag, DateTimeOffset? FetchedAtUtc, DateTimeOffset LastAttemptUtc,
        string? LastError, string? LastErrorLevel = null);

    [JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
    [JsonSerializable(typeof(VendorPackBundle))]
    [JsonSerializable(typeof(StoredBundle))]
    [JsonSerializable(typeof(StoredPointer))]
    private sealed partial class VendorPackJson : JsonSerializerContext { }
}
