using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Logging;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions.ObjectStorage;

namespace Reeve.Plugins.Matter;

public sealed partial class MatterKvStore
{
    public static string KeyFor(Guid instanceId) => $"matterjs/{instanceId:D}/store";

    public const int SchemaVersion = 1;

    private static readonly PutOptions SensitiveOptions = new(Sensitive: true);

    private readonly Guid _instanceId;
    private readonly string _objectKey;
    private readonly IObjectStorage? _storage;
    private readonly ILogger _logger;

    private readonly SemaphoreSlim _gate = new(1, 1);

    private StoreHead? _head;

    public MatterKvStore(Guid instanceId, IObjectStorage? storage, ILogger logger)
    {
        _instanceId = instanceId;
        _objectKey = KeyFor(instanceId);
        _storage = storage;
        _logger = logger;
    }

    public bool IsAvailable => _storage is not null;

    public async Task<MatterKvResponse> HandleAsync(MatterKvRequest request, CancellationToken ct = default)
    {
        if (_storage is null)
        {
            return Fail(request, MatterKvErrorCodes.StorageUnavailable,
                "The Matter plugin requires the 'storage' capability to persist the adapter's fabric state. " +
                "Grant 'storage' in the plugin's permissions and reload the plugin.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return request.Op switch
            {
                MatterKvOps.Load => await LoadAsync(request, ct).ConfigureAwait(false),
                MatterKvOps.Save => await SaveAsync(request, ct).ConfigureAwait(false),
                MatterKvOps.Check => await CheckAsync(request, ct).ConfigureAwait(false),
                _ => Fail(request, MatterKvErrorCodes.MalformedRequest, $"Unknown KV op '{request.Op}'."),
            };
        }
        catch (ObjectStorageMigrationInProgressException)
        {
            _logger.LogWarning("[MatterKvStore] Storage backend migration in progress; refusing the {Op} for now.",
                request.Op);
            return Fail(request, MatterKvErrorCodes.MigrationInProgress,
                "The host storage backend is migrating; retry shortly.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[MatterKvStore] {Op} failed.", request.Op);
            return Fail(request, MatterKvErrorCodes.Internal, ex.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<MatterKvResponse> LoadAsync(MatterKvRequest request, CancellationToken ct)
    {
        var envelope = await ReadAndRememberAsync(ct).ConfigureAwait(false);
        if (envelope is null)
        {
            _logger.LogInformation("[MatterKvStore] No adapter store yet; answering an empty load.");
            return new MatterKvResponse(request.RequestId, Success: true, Generation: 0);
        }

        var bytes = envelope.Store is { Length: > 0 } store ? store : null;
        if (_logger.IsEnabled(LogLevel.Information))
        {
            LogServedLoad(_logger, envelope.Generation, bytes?.Length ?? 0, envelope.WriterId);
        }

        return new MatterKvResponse(
            request.RequestId,
            Success: true,
            Generation: envelope.Generation,
            WriterId: envelope.WriterId,
            Store: bytes);
    }

    private async Task<MatterKvResponse> SaveAsync(MatterKvRequest request, CancellationToken ct)
    {
        if (request.Store is null)
        {
            return Fail(request, MatterKvErrorCodes.MalformedRequest, "A save must carry the store bytes.");
        }

        var current = await ReadHeadAsync(ct).ConfigureAwait(false);
        var currentGeneration = current?.Generation ?? 0;

        if (request.ExpectedGeneration != currentGeneration)
        {
            return Conflict(request, current);
        }

        var next = currentGeneration + 1;
        var envelope = new KvEnvelopeDto(SchemaVersion, next, request.WriterId, request.Store, DateTimeOffset.UtcNow);
        var serialized = Serialize(envelope, KvStoreJson.Default.KvEnvelopeDto);

        await _storage!.PutBytesAsync(_objectKey, serialized, SensitiveOptions, ct).ConfigureAwait(false);
        await RememberWriteAsync(next, request.WriterId, serialized.Length).ConfigureAwait(false);

        LogStoredAdapterStore(_logger, next, request.Store.Length, request.WriterId);

        return new MatterKvResponse(request.RequestId, Success: true, Generation: next, WriterId: request.WriterId);
    }

    private async Task<MatterKvResponse> CheckAsync(MatterKvRequest request, CancellationToken ct)
    {
        var current = await ReadHeadAsync(ct).ConfigureAwait(false);
        return request.ExpectedGeneration == (current?.Generation ?? 0)
            ? new MatterKvResponse(request.RequestId, Success: true, current?.Generation ?? 0, current?.WriterId ?? Guid.Empty)
            : Conflict(request, current);
    }

    private MatterKvResponse Conflict(MatterKvRequest request, StoreHead? current)
    {
        var currentGeneration = current?.Generation ?? 0;
        _logger.LogWarning(
            "[MatterKvStore] Refusing a {Op} from writer {Writer}: it expects generation {Expected}, " +
            "the store holds {Actual} written by {StoredWriter}.",
            request.Op, request.WriterId, request.ExpectedGeneration, currentGeneration, current?.WriterId);

        return new MatterKvResponse(
            request.RequestId,
            Success: false,
            Generation: currentGeneration,
            WriterId: current?.WriterId ?? Guid.Empty,
            ErrorCode: MatterKvErrorCodes.GenerationConflict,
            ErrorMessage: $"expected generation {request.ExpectedGeneration}, the store holds {currentGeneration}");
    }

    public async Task<MatterKvStoreStatus?> ReadStatusAsync(CancellationToken ct = default)
    {
        if (_storage is null) return null;

        var envelope = await ReadEnvelopeAsync(_objectKey, ct).ConfigureAwait(false);
        if (envelope is null) return null;

        return new MatterKvStoreStatus(
            envelope.Generation,
            envelope.WriterId,
            envelope.UpdatedUtc,
            StoreBytes: envelope.Store?.Length ?? 0);
    }

    private async Task<StoreHead?> ReadHeadAsync(CancellationToken ct)
    {
        var metadata = await _storage!.GetMetadataAsync(_objectKey, ct).ConfigureAwait(false);
        if (metadata is null)
        {
            _head = null;
            return null;
        }
        if (_head is { } head && head.Matches(metadata))
        {
            return head;
        }
        await ReadAndRememberAsync(ct, metadata).ConfigureAwait(false);
        return _head;
    }

    private async Task<KvEnvelopeDto?> ReadAndRememberAsync(CancellationToken ct, ObjectMetadata? metadata = null)
    {
        metadata ??= await _storage!.GetMetadataAsync(_objectKey, ct).ConfigureAwait(false);
        var envelope = await ReadEnvelopeAsync(_objectKey, ct).ConfigureAwait(false);
        _head = envelope is null || metadata is null
            ? null
            : new StoreHead(envelope.Generation, envelope.WriterId, metadata.SizeBytes, metadata.UpdatedUtc);
        return envelope;
    }

    private async Task RememberWriteAsync(long generation, Guid writerId, int writtenBytes)
    {
        try
        {
            var metadata = await _storage!.GetMetadataAsync(_objectKey, CancellationToken.None).ConfigureAwait(false);
            _head = metadata is null || metadata.SizeBytes != writtenBytes
                ? null
                : new StoreHead(generation, writerId, metadata.SizeBytes, metadata.UpdatedUtc);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[MatterKvStore] Could not read the metadata of the store just written.");
        }
    }

    private async Task<KvEnvelopeDto?> ReadEnvelopeAsync(string key, CancellationToken ct)
    {
        var bytes = await _storage!.GetBytesAsync(key, ct).ConfigureAwait(false);
        if (bytes is null || bytes.Length == 0)
        {
            return null;
        }

        var envelope = Deserialize(bytes, KvStoreJson.Default.KvEnvelopeDto);
        if (envelope is null)
        {
            throw new InvalidOperationException(
                $"The persisted Matter adapter store at '{key}' could not be deserialized. " +
                "It is NOT being overwritten; recover or delete it deliberately.");
        }
        if (envelope.Schema != SchemaVersion)
        {
            throw new InvalidOperationException(
                $"The persisted Matter adapter store has schema {envelope.Schema}; this plugin reads {SchemaVersion}.");
        }
        return envelope;
    }

    private static MatterKvResponse Fail(MatterKvRequest request, string code, string message) =>
        new(request.RequestId, Success: false, ErrorCode: code, ErrorMessage: message);

    private static byte[] Serialize<T>(T value, JsonTypeInfo<T> type) => JsonSerializer.SerializeToUtf8Bytes(value, type);

    private static T? Deserialize<T>(byte[] bytes, JsonTypeInfo<T> type)
    {
        try { return JsonSerializer.Deserialize(bytes, type); }
        catch (JsonException) { return default; }
    }

    private sealed record KvEnvelopeDto(
        int Schema,
        long Generation,
        Guid WriterId,
        byte[]? Store,
        DateTimeOffset UpdatedUtc);

    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonSerializable(typeof(KvEnvelopeDto))]
    private sealed partial class KvStoreJson : JsonSerializerContext { }

    private sealed record StoreHead(long Generation, Guid WriterId, long SizeBytes, DateTimeOffset UpdatedUtc)
    {
        public bool Matches(ObjectMetadata metadata)
            => metadata.SizeBytes == SizeBytes && metadata.UpdatedUtc == UpdatedUtc;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterKvStore] Served a load: generation {Generation}, {Bytes} bytes, last writer {WriterId}.")]
    private static partial void LogServedLoad(ILogger logger, long generation, int bytes, Guid writerId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterKvStore] Stored the adapter store: generation {Generation}, {Bytes} bytes, writer {WriterId}.")]
    private static partial void LogStoredAdapterStore(ILogger logger, long generation, int bytes, Guid writerId);
}

public sealed record MatterKvStoreStatus(
    long Generation,
    Guid WriterId,
    DateTimeOffset UpdatedUtc,
    int StoreBytes);
