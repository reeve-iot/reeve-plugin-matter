using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Reeve.PluginAbstractions.ObjectStorage;

namespace Reeve.Plugins.Matter;

internal sealed record MatterImportedThreadNetwork(string DatasetTlv, DateTimeOffset ImportedAtUtc,
    string Origin, Guid? ActorUserId, string NetworkName, string ExtendedPanId)
{
    public override string ToString() =>
        $"{nameof(MatterImportedThreadNetwork)} {{ ImportedAtUtc = {ImportedAtUtc}, Origin = {Origin}, "
        + $"ActorUserId = {ActorUserId}, NetworkName = {NetworkName}, ExtendedPanId = {ExtendedPanId}, DatasetTlv = ***REDACTED*** }}";
}

internal enum MatterImportedThreadNetworkReadStatus { Missing, Readable, Unreadable, StorageUnavailable }
internal sealed record MatterImportedThreadNetworkRead(MatterImportedThreadNetworkReadStatus Status,
    MatterImportedThreadNetwork? Network);

internal sealed partial class MatterImportedThreadNetworkStore(Guid instanceId, IObjectStorage? storage,
    Reeve.PluginAbstractions.IPluginDataProtector protector, ILogger logger)
{
    private readonly string _key = $"{MatterFabricStore.PrefixFor(instanceId)}thread-network";
    public string Key => _key;

    public async Task<MatterImportedThreadNetworkRead> ReadAsync(CancellationToken ct)
    {
        if (storage is null) return StorageUnavailable();
        byte[]? bytes;
        try
        {
            if (!await storage.ExistsAsync(_key, ct).ConfigureAwait(false))
                return new(MatterImportedThreadNetworkReadStatus.Missing, null);
            bytes = await storage.GetBytesAsync(_key, ct).ConfigureAwait(false);
            if (bytes is null) return Unreadable();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not read the stored imported Thread network.");
            return StorageUnavailable();
        }

        try
        {
            var stored = JsonSerializer.Deserialize(bytes, ImportedThreadNetworkJson.Default.Stored);
            if (stored is null) return Unreadable();
            var tlv = Convert.ToHexString(protector.Unprotect(Convert.FromBase64String(stored.ProtectedDataset)));
            return new(MatterImportedThreadNetworkReadStatus.Readable,
                new MatterImportedThreadNetwork(tlv, stored.ImportedAtUtc, stored.Origin,
                    stored.ActorUserId, stored.NetworkName, stored.ExtendedPanId));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return Unreadable(); }
    }

    private MatterImportedThreadNetworkRead Unreadable()
    {
        logger.LogWarning("The stored imported Thread network cannot be decoded; it can be removed with the Forget action.");
        return new(MatterImportedThreadNetworkReadStatus.Unreadable, null);
    }

    private static MatterImportedThreadNetworkRead StorageUnavailable() =>
        new(MatterImportedThreadNetworkReadStatus.StorageUnavailable, null);

    public async Task DeleteAsync(CancellationToken ct)
    {
        if (storage is not null) await storage.DeleteAsync(_key, ct).ConfigureAwait(false);
    }

    public Task WriteAsync(MatterImportedThreadNetwork network, CancellationToken ct)
    {
        if (storage is null) throw new InvalidOperationException("Plugin object storage is unavailable.");
        var protectedDataset = protector.Protect(Convert.FromHexString(network.DatasetTlv));
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Stored(Convert.ToBase64String(protectedDataset),
            network.ImportedAtUtc, network.Origin, network.ActorUserId, network.NetworkName, network.ExtendedPanId),
            ImportedThreadNetworkJson.Default.Stored);
        return storage.PutBytesAsync(_key, bytes, new PutOptions(Sensitive: true), ct);
    }

    private sealed record Stored(string ProtectedDataset, DateTimeOffset ImportedAtUtc, string Origin,
        Guid? ActorUserId, string NetworkName, string ExtendedPanId);

    [JsonSerializable(typeof(Stored))]
    private sealed partial class ImportedThreadNetworkJson : JsonSerializerContext { }
}
