using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.ObjectStorage;

namespace Reeve.Plugins.Matter;

internal sealed partial class MatterCommissionCommandMarker(Guid instanceId, IPluginDistributedCache? cache, IObjectStorage? storage,
    TimeProvider time, ILogger logger)
{
    public static readonly TimeSpan Lifetime = MatterPlugin.CommissionAwaitTimeout + TimeSpan.FromMinutes(2);

    internal static readonly TimeSpan ClearBound = TimeSpan.FromSeconds(5);

    private const string CachePrefix = "commission-command:";

    private sealed record Entry(Guid CorrelationId, DateTimeOffset At);

    [JsonSerializable(typeof(Entry))]
    private sealed partial class CommissionCommandJson : JsonSerializerContext { }

    private string StoragePrefix => $"matter-flow-state/{instanceId:D}/commission-command/";

    private static string CommandKey(string flowId) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(flowId)))[..32];

    private static string EndedKey(string flowId) => CommandKey(flowId) + ".ended";

    public Task RecordAsync(string flowId, Guid correlationId, CancellationToken ct) =>
        WriteAsync(CommandKey(flowId), new Entry(correlationId, time.GetUtcNow()), "running commission", sweep: true, ct);

    public async Task<Guid?> ReadAsync(string flowId, CancellationToken ct) =>
        (await ReadEntryAsync(CommandKey(flowId), ct).ConfigureAwait(false))?.CorrelationId;

    public Task MarkEndedAsync(string flowId, CancellationToken ct) =>
        WriteAsync(EndedKey(flowId), new Entry(Guid.Empty, time.GetUtcNow()), "end of the flow", sweep: false, ct);

    public async Task<bool> WasEndedAsync(string flowId, CancellationToken ct) =>
        await ReadEntryAsync(EndedKey(flowId), ct).ConfigureAwait(false) is not null;

    public async Task ClearAsync(string flowId, Guid correlationId)
    {
        using var bound = new CancellationTokenSource(ClearBound, time);
        try
        {
            if (await ReadEntryAsync(CommandKey(flowId), bound.Token).ConfigureAwait(false) is not { } entry
                || entry.CorrelationId != correlationId) return;
            if (cache is not null) await cache.RemoveAsync(CachePrefix + CommandKey(flowId), bound.Token).ConfigureAwait(false);
            else if (storage is not null) await storage.DeleteAsync(StoragePrefix + CommandKey(flowId), bound.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogWarning("Could not clear the running commission for its flow ({ExceptionType}).", ex.GetType().Name);
        }
    }

    private async Task WriteAsync(string key, Entry entry, string what, bool sweep,
        CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(entry, CommissionCommandJson.Default.Entry);
        try
        {
            if (cache is not null) await cache.SetAsync(CachePrefix + key, json, Lifetime, ct).ConfigureAwait(false);
            else if (storage is not null)
            {
                await storage.PutBytesAsync(StoragePrefix + key, Encoding.UTF8.GetBytes(json), new PutOptions(Sensitive: false), ct)
                    .ConfigureAwait(false);
                if (sweep) await DropExpiredAsync(ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Could not record the {What} for its flow ({ExceptionType}).", what, ex.GetType().Name);
        }
    }

    private async Task<Entry?> ReadEntryAsync(string key, CancellationToken ct)
    {
        try
        {
            string? json;
            if (cache is not null) json = await cache.GetAsync(CachePrefix + key, ct).ConfigureAwait(false);
            else if (storage is not null)
                json = await storage.GetBytesAsync(StoragePrefix + key, ct).ConfigureAwait(false) is { } bytes
                    ? Encoding.UTF8.GetString(bytes) : null;
            else return null;
            return Parse(json);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Could not read the commission record for its flow ({ExceptionType}).", ex.GetType().Name);
            return null;
        }
    }

    private Entry? Parse(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try
        {
            var entry = JsonSerializer.Deserialize(json, CommissionCommandJson.Default.Entry);
            return entry is null || time.GetUtcNow() - entry.At > Lifetime ? null : entry;
        }
        catch (JsonException) { return null; }
    }

    private async Task DropExpiredAsync(CancellationToken ct)
    {
        if (storage is null) return;
        try
        {
            await foreach (var key in storage.ListKeysAsync(StoragePrefix, ct).ConfigureAwait(false))
            {
                var bytes = await storage.GetBytesAsync(key, ct).ConfigureAwait(false);
                if (Parse(bytes is null ? null : Encoding.UTF8.GetString(bytes)) is null)
                    await storage.DeleteAsync(key, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (logger.IsEnabled(LogLevel.Debug))
            {
                var exceptionType = ex.GetType().Name;
                LogSweepFailed(logger, exceptionType);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Could not sweep expired commission markers ({ExceptionType}).")]
    private static partial void LogSweepFailed(ILogger logger, string exceptionType);
}
