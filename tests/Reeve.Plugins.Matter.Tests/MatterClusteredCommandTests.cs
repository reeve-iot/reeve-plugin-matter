using System.Collections.Concurrent;
using AwesomeAssertions;
using Reeve.Adapters.Protocol;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterClusteredCommandTests
{
    private const string Device = "9:1";

    private static string Area(int id, string name) =>
        $"{{\"0\":{id},\"1\":null,\"2\":{{\"0\":{{\"0\":\"{name}\",\"1\":null,\"2\":null}},\"1\":null}}}}";

    private static readonly string ServiceAreaJson =
        $"{{\"0\":[{Area(1, "Kitchen")},{Area(2, "Lounge")}]}}";

    private const string RunModeJson = """
    {"0":[{"0":"Idle","1":0,"2":[{"1":16384}]},{"0":"Clean","1":7,"2":[{"1":16385}]}],"1":0}
    """;

    private const string StaleRunModeJson = """
    {"0":[{"0":"Idle","1":0,"2":[{"1":16384}]},{"0":"Clean","1":3,"2":[{"1":16385}]}],"1":0}
    """;

    private static DeviceCommand Rooms(params string[] tokens) =>
        new(DeviceType.Vacuum, [DeviceCommandValue.TokenSet("vacuum.selectedAreas", tokens)]);

    private static MatterStateHarness Owner(SharedCache cache) =>
        Replica(cache, WorkloadSessionOwnership.Local, null);

    private static MatterStateHarness Replica(
        SharedCache cache, WorkloadSessionOwnership ownership, Guid? instanceId,
        Microsoft.Extensions.Logging.ILogger? logger = null)
    {
        var harness = MatterStateHarness.CreateWithManualTime(cache, instanceId: instanceId, logger: logger);
        MatterPluginTestSeam.InjectCommandSender(harness.Plugin, new OwnershipSender(harness.Adapter, ownership));
        return harness;
    }

    private static OwnershipSender SenderOf(MatterStateHarness harness) =>
        (OwnershipSender)MatterPluginTestSeam.CommandSender(harness.Plugin)!;

    [Fact]
    public async Task A_replica_that_does_not_observe_reads_what_it_translates_against()
    {
        var cache = new SharedCache();
        var other = Replica(cache, WorkloadSessionOwnership.Remote, null);
        other.Adapter.SetCluster(MatterClusterMapper.ClusterServiceArea, ServiceAreaJson);

        await other.Plugin.SendDeviceCommandAsync(Device, Rooms("Kitchen"), CancellationToken.None);

        other.Adapter.ReadRequests.Should().Contain(r => r.ClusterId == MatterClusterMapper.ClusterServiceArea);
        other.Adapter.InvokeRequests.Should().ContainSingle()
            .Which.CommandJson.Should().Be("{\"0\":[1]}");
        cache.Reads.Should().BeEmpty(
            "no command consults a cache any more; the state a replica cannot observe is read from the device");
    }

    [Fact]
    public async Task A_non_owner_does_not_vouch_for_what_a_report_left_on_it()
    {
        var cache = new SharedCache();
        var other = Replica(cache, WorkloadSessionOwnership.Remote, null);

        MatterPluginTestSeam.SeedAccumulatorCluster(
            other.Plugin, Device, MatterClusterMapper.ClusterRvcRunMode, StaleRunModeJson);
        other.Adapter.SetCluster(MatterClusterMapper.ClusterRvcRunMode, RunModeJson);

        await other.Plugin.SendDeviceCommandAsync(
            Device,
            new DeviceCommand(DeviceType.Vacuum,
                [new DeviceCommandValue("vacuum.command", CapabilityKind.Enum, TokenValue: "start")]),
            CancellationToken.None);

        other.Adapter.ReadRequests.Should().Contain(r => r.ClusterId == MatterClusterMapper.ClusterRvcRunMode,
            "a replica that does not observe vouches for nothing it holds");
        other.Adapter.InvokeRequests.Should().ContainSingle()
            .Which.CommandJson.Should().Be("{\"0\":7}", "the ordinal comes from the device, not the stale copy");
        cache.Reads.Should().BeEmpty();
    }

    [Fact]
    public async Task A_replica_the_host_cannot_place_keeps_vouching_for_its_own_state()
    {
        var cache = new SharedCache();
        var unplaced = Replica(cache, WorkloadSessionOwnership.Unknown, null);

        MatterPluginTestSeam.SeedAccumulatorCluster(
            unplaced.Plugin, Device, MatterClusterMapper.ClusterRvcRunMode, RunModeJson);

        await unplaced.Plugin.SendDeviceCommandAsync(
            Device,
            new DeviceCommand(DeviceType.Vacuum,
                [new DeviceCommandValue("vacuum.command", CapabilityKind.Enum, TokenValue: "start")]),
            CancellationToken.None);

        unplaced.Adapter.ReadRequests.Should().NotContain(
            r => r.ClusterId == MatterClusterMapper.ClusterRvcRunMode,
            "the run modes are in this replica's own accumulator, and Unknown still vouches for it");
        unplaced.Adapter.InvokeRequests.Should().ContainSingle()
            .Which.CommandJson.Should().Be("{\"0\":7}");
        cache.Reads.Should().BeEmpty();
    }

    [Fact]
    public async Task A_holed_replica_the_host_cannot_place_reads_what_it_translates_against()
    {
        var cache = new SharedCache();
        var unplaced = Replica(cache, WorkloadSessionOwnership.Unknown, null);

        MatterPluginTestSeam.SeedAccumulatorCluster(
            unplaced.Plugin, Device, MatterClusterMapper.ClusterRvcRunMode, StaleRunModeJson);
        unplaced.Adapter.SetCluster(MatterClusterMapper.ClusterRvcRunMode, RunModeJson);

        await unplaced.Plugin.OnObservationGapAsync(
            new AdapterObservationGap(
                new WorkloadInstanceRef(Guid.NewGuid(), MatterPlugin.AdapterWorkloadId),
                ObservationGapReason.OwnerIncomplete),
            CancellationToken.None);

        await unplaced.Plugin.SendDeviceCommandAsync(
            Device,
            new DeviceCommand(DeviceType.Vacuum,
                [new DeviceCommandValue("vacuum.command", CapabilityKind.Enum, TokenValue: "start")]),
            CancellationToken.None);

        unplaced.Adapter.ReadRequests.Should().NotBeEmpty(
            "a holed view vouches for nothing it holds, so the cluster the command consults has to be read");
        unplaced.Adapter.InvokeRequests.Should().ContainSingle()
            .Which.CommandJson.Should().Be("{\"0\":7}", "the device answers, not this replica's stale copy");
        cache.Reads.Should().BeEmpty();
    }

    [Fact]
    public async Task A_command_that_consults_nothing_asks_neither_the_host_nor_the_device()
    {
        var cache = new SharedCache();
        var other = Replica(cache, WorkloadSessionOwnership.Remote, null);

        await other.Plugin.SendDeviceCommandAsync(
            Device,
            new DeviceCommand(DeviceType.Light,
                [new DeviceCommandValue("light.isOn", CapabilityKind.Toggle, BoolValue: true)]),
            CancellationToken.None);

        other.Adapter.InvokeRequests.Should().ContainSingle();
        other.Adapter.ReadRequests.Should().BeEmpty();
        SenderOf(other).Probes.Should().Be(0, "ownership decides nothing for a command that consults nothing");
        cache.Reads.Should().BeEmpty();
    }

    [Fact]
    public async Task A_host_that_never_answers_who_owns_the_session_does_not_hang_the_command()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        MatterPluginTestSeam.InjectCommandSender(
            harness.Plugin,
            new OwnershipSender(harness.Adapter, WorkloadSessionOwnership.Remote) { Hangs = true });
        MatterPluginTestSeam.SeedAccumulatorCluster(
            harness.Plugin, Device, MatterClusterMapper.ClusterServiceArea, ServiceAreaJson);
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterServiceArea, ServiceAreaJson);

        var send = harness.Plugin.SendDeviceCommandAsync(Device, Rooms("Lounge"), CancellationToken.None);

        (await Task.WhenAny(send, Task.Delay(TimeSpan.FromSeconds(20)))).Should().BeSameAs(send,
            "the ownership call carries a budget of its own");
        await send;
        harness.Adapter.InvokeRequests.Should().ContainSingle().Which.CommandJson.Should().Be("{\"0\":[2]}");
    }

    [Fact]
    public async Task A_host_that_will_not_say_who_owns_the_session_is_reported_once_not_once_per_command()
    {
        var warnings = new WarningRecorder();
        var harness = MatterStateHarness.CreateWithManualTime(logger: warnings);
        MatterPluginTestSeam.InjectCommandSender(
            harness.Plugin,
            new OwnershipSender(harness.Adapter, WorkloadSessionOwnership.Remote) { Hangs = true });
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterServiceArea, ServiceAreaJson);

        for (var i = 0; i < 3; i++)
            await harness.Plugin.SendDeviceCommandAsync(Device, Rooms("Lounge"), CancellationToken.None);

        warnings.Matching("not answering who owns the adapter session").Should().Be(1);
    }

    private sealed class WarningRecorder : Microsoft.Extensions.Logging.ILogger
    {
        private readonly List<string> _warnings = [];

        public int Matching(string fragment) =>
            _warnings.Count(w => w.Contains(fragment, StringComparison.Ordinal));

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(
            Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId,
            TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            LoggedSecrets.Check(state);
            if (logLevel == Microsoft.Extensions.Logging.LogLevel.Warning)
                _warnings.Add(formatter(state, exception));
        }
    }

    private sealed class OwnershipSender(FakeMatterAdapter adapter, WorkloadSessionOwnership ownership)
        : IWorkloadCommandSender
    {
        private readonly FakeAdapterCommandSender _inner = new(adapter);
        private int _probes;

        public int Probes => Volatile.Read(ref _probes);

        public bool Hangs { get; init; }

        public async ValueTask<WorkloadSessionOwnership> GetSessionOwnershipAsync(string workloadId, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _probes);
            if (Hangs) await Task.Delay(Timeout.Infinite, ct);
            return ownership;
        }

        public ValueTask<WorkloadCommandDispatch> SendAdapterCommandAsync(
            string workloadId, AdapterCommand command, CancellationToken ct = default)
            => _inner.SendAdapterCommandAsync(workloadId, command, ct);

        public Task<WorkloadCommandAwaitResult> SendAdapterCommandAndAwaitAsync(
            string workloadId, AdapterCommand command, TimeSpan timeout, CancellationToken ct = default)
            => _inner.SendAdapterCommandAndAwaitAsync(workloadId, command, timeout, ct);
    }

    private sealed class SharedCache : IPluginDistributedCache
    {
        private readonly ConcurrentDictionary<string, string> _entries = new(StringComparer.Ordinal);

        public ConcurrentBag<string> Reads { get; } = new();

        public Task<string?> GetAsync(string key, CancellationToken ct)
        {
            Reads.Add(key);
            return Task.FromResult(_entries.TryGetValue(key, out var v) ? v : null);
        }

        public Task SetAsync(string key, string value, TimeSpan? ttl, CancellationToken ct)
        {
            _entries[key] = value;
            return Task.CompletedTask;
        }

        public Task<bool> TrySetAsync(string key, string value, TimeSpan? ttl, CancellationToken ct)
            => Task.FromResult(_entries.TryAdd(key, value));

        public Task RemoveAsync(string key, CancellationToken ct)
        {
            _entries.TryRemove(key, out _);
            return Task.CompletedTask;
        }

        public Task<string?> GetDeleteAsync(string key, CancellationToken ct)
            => Task.FromResult(_entries.TryRemove(key, out var v) ? v : null);
    }
}
