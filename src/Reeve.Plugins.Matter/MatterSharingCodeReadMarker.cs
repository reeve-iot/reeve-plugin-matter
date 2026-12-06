using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.ObjectStorage;

namespace Reeve.Plugins.Matter;

internal sealed record MatterSharingCodeReadState(DateTimeOffset StartedAt, string? Outcome = null, bool CodeSpent = false);

internal sealed partial class MatterSharingCodeReadMarker(Guid instanceId, IPluginDistributedCache? cache, IObjectStorage? storage,
    TimeProvider time, ILogger logger)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(35);

    private string StoragePrefix => $"matter-flow-state/{instanceId:D}/sharing-code-read/";

    public bool IsAvailable => cache is not null || storage is not null;

    private static string Name(string flowId) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(flowId)))[..32];

    public async Task<MatterSharingCodeReadState?> ReadAsync(string flowId, CancellationToken ct)
    {
        string? json;
        if (cache is not null) json = await cache.GetAsync($"sharing-code-read:{Name(flowId)}", ct).ConfigureAwait(false);
        else if (storage is not null)
            json = await storage.GetBytesAsync(StoragePrefix + Name(flowId), ct).ConfigureAwait(false) is { } bytes
                ? Encoding.UTF8.GetString(bytes) : null;
        else return null;
        return Parse(json);
    }

    public async Task<bool> TryStartAsync(string flowId, DateTimeOffset startedAt, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(new MatterSharingCodeReadState(startedAt), MatterPluginJson.Default.MatterSharingCodeReadState);
        if (cache is not null)
            return await cache.TrySetAsync($"sharing-code-read:{Name(flowId)}", json, Lifetime, ct).ConfigureAwait(false);
        if (storage is null) return true;
        if (await ReadAsync(flowId, ct).ConfigureAwait(false) is not null) return false;
        await storage.PutBytesAsync(StoragePrefix + Name(flowId), Encoding.UTF8.GetBytes(json), new PutOptions(Sensitive: false), ct)
            .ConfigureAwait(false);
        await DropExpiredAsync(ct).ConfigureAwait(false);
        return true;
    }

    public async Task EndAsync(string flowId, MatterSharingCodeReadState state, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(state, MatterPluginJson.Default.MatterSharingCodeReadState);
        try
        {
            if (cache is not null) await cache.SetAsync($"sharing-code-read:{Name(flowId)}", json, Lifetime, ct).ConfigureAwait(false);
            else if (storage is not null)
                await storage.PutBytesAsync(StoragePrefix + Name(flowId), Encoding.UTF8.GetBytes(json), new PutOptions(Sensitive: false), ct)
                    .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Could not record the sharing-code read's outcome ({ExceptionType}).", ex.GetType().Name);
        }
    }

    private MatterSharingCodeReadState? Parse(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try
        {
            var state = JsonSerializer.Deserialize(json, MatterPluginJson.Default.MatterSharingCodeReadState);
            return state is null || time.GetUtcNow() - state.StartedAt > Lifetime ? null : state;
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

    [LoggerMessage(Level = LogLevel.Debug, Message = "Could not sweep expired sharing-code read markers ({ExceptionType}).")]
    private static partial void LogSweepFailed(ILogger logger, string exceptionType);
}
