using Reeve.PluginAbstractions.Cluster;

namespace Reeve.Plugins.Matter.Tests.VendorPacks;

internal sealed class LeaseTable
{
    private readonly Dictionary<string, string> _holders = new(StringComparer.Ordinal);

    public IPluginConnectionOwnership For(string replica) => new ReplicaOwnership(this, replica);

    public string? Holder(string resource)
    {
        lock (_holders) return _holders.GetValueOrDefault(resource);
    }

    public void Revoke(string resource)
    {
        lock (_holders) _holders.Remove(resource);
    }

    private bool TryTake(string resource, string replica)
    {
        lock (_holders)
        {
            if (_holders.TryGetValue(resource, out var holder)) return holder == replica;
            _holders[resource] = replica;
            return true;
        }
    }

    private void Release(string resource, string replica)
    {
        lock (_holders)
        {
            if (_holders.GetValueOrDefault(resource) == replica) _holders.Remove(resource);
        }
    }

    private sealed class ReplicaOwnership(LeaseTable table, string replica) : IPluginConnectionOwnership
    {
        public bool IsMultiReplica => true;

        public Task<IPluginConnectionLease?> TryAcquireAsync(string resourceId, CancellationToken ct = default) =>
            Task.FromResult<IPluginConnectionLease?>(
                table.TryTake(resourceId, replica) ? new Lease(table, resourceId, replica) : null);
    }

    private sealed class Lease(LeaseTable table, string resource, string replica) : IPluginConnectionLease
    {
        public string ResourceId => resource;

        public Task<bool> IsStillOwnedAsync(CancellationToken ct = default) =>
            Task.FromResult(table.Holder(resource) == replica);

        public ValueTask DisposeAsync()
        {
            table.Release(resource, replica);
            return ValueTask.CompletedTask;
        }
    }
}

internal sealed class CountingOwnership : IPluginConnectionOwnership
{
    public bool IsMultiReplica => true;

    public int Acquisitions { get; private set; }

    public int OwnershipChecks { get; private set; }

    public int Disposals { get; private set; }

    public bool Owned { get; set; } = true;

    public bool ThrowOnCheck { get; set; }

    public Task<IPluginConnectionLease?> TryAcquireAsync(string resourceId, CancellationToken ct = default)
    {
        Acquisitions++;
        return Task.FromResult<IPluginConnectionLease?>(new CountingLease(this, resourceId));
    }

    private sealed class CountingLease(CountingOwnership owner, string resource) : IPluginConnectionLease
    {
        public string ResourceId => resource;

        public Task<bool> IsStillOwnedAsync(CancellationToken ct = default)
        {
            owner.OwnershipChecks++;
            if (owner.ThrowOnCheck) throw new InvalidOperationException("the advisory lock could not be read");
            return Task.FromResult(owner.Owned);
        }

        public ValueTask DisposeAsync()
        {
            owner.Disposals++;
            return ValueTask.CompletedTask;
        }
    }
}
