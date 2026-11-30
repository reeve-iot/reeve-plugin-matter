using System.Collections.Concurrent;
using System.Reflection;
using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Xunit;

namespace Reeve.Plugins.Matter.Tests.VendorPacks;

public sealed class VendorPackStateTests
{
    private const ulong SecondNode = 43;

    private static LightDevice? LastLight(MatterStateHarness h, string sourceId = AcmeDevice.LightSource) =>
        h.Sink.TypedStates.Where(s => s.SourceId == sourceId).Select(s => s.State).OfType<LightDevice>()
            .LastOrDefault();

    private static Task ReportEffectAsync(MatterStateHarness h, string value, ulong nodeId = AcmeDevice.NodeId) =>
        h.DeliverSubscribeEventAsync(nodeId, 2, AcmePack.EffectsCluster, AcmePack.ActiveEffect, value);

    [Fact]
    public async Task A_report_on_the_vendor_endpoint_becomes_the_lights_effect()
    {
        var h = await AcmeDevice.CommissionAsync();

        await ReportEffectAsync(h, "19");

        LastLight(h)!.Effect.Should().Be("fire");
    }

    [Fact]
    public async Task Any_value_of_a_multi_value_token_reads_back_as_that_token()
    {
        var h = await AcmeDevice.CommissionAsync();

        await ReportEffectAsync(h, "31");

        LastLight(h)!.Effect.Should().Be("twinkle");
    }

    [Fact]
    public async Task A_device_value_the_table_does_not_know_reads_null()
    {
        var h = await AcmeDevice.CommissionAsync();
        await ReportEffectAsync(h, "19");

        await ReportEffectAsync(h, "77");

        LastLight(h)!.Effect.Should().BeNull();
        h.Plugin.VendorRuntimeIssueCount.Should().Be(1);
    }

    [Fact]
    public async Task A_value_the_table_knows_raises_no_runtime_issue()
    {
        var h = await AcmeDevice.CommissionAsync();

        await ReportEffectAsync(h, "19");

        h.Plugin.VendorRuntimeIssueCount.Should().Be(0);
    }

    [Fact]
    public async Task The_standard_state_of_the_light_is_unchanged()
    {
        var h = await AcmeDevice.CommissionAsync();

        await ReportEffectAsync(h, "4");

        LastLight(h)!.IsOn.Should().BeTrue();
        LastLight(h)!.Effect.Should().Be("rainbow");
    }

    [Fact]
    public async Task Without_the_pack_the_same_report_moves_no_light_state()
    {
        var h = await AcmeDevice.CommissionAsync(loadPacks: false);
        var before = h.Sink.TypedStates.Count(s => s.SourceId == AcmeDevice.LightSource);

        await ReportEffectAsync(h, "19");

        h.Sink.TypedStates.Count(s => s.SourceId == AcmeDevice.LightSource).Should().Be(before);
    }

    [Fact]
    public async Task A_vendor_cluster_the_pack_binds_nothing_from_moves_no_light_state()
    {
        var h = await AcmeDevice.CommissionAsync();
        var before = h.Sink.TypedStates.Count(s => s.SourceId == AcmeDevice.LightSource);

        await h.DeliverSubscribeEventAsync(
            AcmeDevice.NodeId, 2, AcmePack.InfoCluster, AcmePack.ModelCode, "7");

        h.Sink.TypedStates.Count(s => s.SourceId == AcmeDevice.LightSource).Should().Be(before);
    }

    [Fact]
    public async Task A_redirected_report_is_not_also_published_under_the_vendor_endpoint()
    {
        var h = await AcmeDevice.CommissionAsync();

        await ReportEffectAsync(h, "19");

        h.Sink.TypedStates.Should().NotContain(s => s.SourceId == "42:2");
        h.Sink.RawStates.Should().NotContain(s => s.SourceId == "42:2");
    }

    [Fact]
    public async Task A_report_from_another_node_lands_on_that_nodes_own_light()
    {
        var h = await AcmeDevice.CommissionAsync();
        await AcmeDevice.CommissionNodeAsync(h, SecondNode);
        await ReportEffectAsync(h, "4");

        await ReportEffectAsync(h, "19", SecondNode);

        LastLight(h, $"{SecondNode}:1")!.Effect.Should().Be("fire");
        LastLight(h)!.Effect.Should().Be("rainbow");
    }

    [Fact]
    public async Task A_vendor_cluster_on_the_lights_own_endpoint_needs_no_redirect()
    {
        var h = await AcmeDevice.CommissionAsync(oneEndpoint: true);

        await h.DeliverSubscribeEventAsync(
            AcmeDevice.NodeId, 1, AcmePack.EffectsCluster, AcmePack.ActiveEffect, "19");

        LastLight(h)!.Effect.Should().Be("fire");
    }

    [Fact]
    public async Task A_report_for_a_node_this_replica_has_not_planned_yet_lands_on_the_light()
    {
        var owner = await AcmeDevice.CommissionAsync();
        var taking = AcmeDevice.ReplicaOver(owner);
        await taking.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        await ReportEffectAsync(taking, "19");

        taking.Sink.TypedStates.Should().NotContain(s => s.SourceId == "42:2");
        taking.Sink.RawStates.Should().NotContain(s => s.SourceId == "42:2");
        await AcmeDevice.CommissionNodeAsync(taking, AcmeDevice.NodeId);
        LastLight(taking)!.Effect.Should().Be("fire");
    }

    [Fact]
    public async Task Planning_a_node_on_its_first_report_is_not_repeated_for_the_next_ones()
    {
        var storage = new InstrumentedObjectStorage(new FakeObjectStorage());
        var owner = await AcmeDevice.CommissionAsync(storage: storage);
        var taking = AcmeDevice.ReplicaOver(owner);
        await taking.Plugin.RunVendorPackTickAsync(CancellationToken.None);
        var key = MatterFabricStore.NodeKeyFor(taking.InstanceId, AcmeDevice.NodeId);

        var before = storage.ReadsOf(key);
        await ReportEffectAsync(taking, "19");
        var first = storage.ReadsOf(key) - before;
        await ReportEffectAsync(taking, "4");
        var second = storage.ReadsOf(key) - before - first;
        await ReportEffectAsync(taking, "31");
        var third = storage.ReadsOf(key) - before - first - second;

        second.Should().BeLessThan(first, "the plan the first report built is what the next ones read");
        third.Should().Be(second);
    }

    [Fact]
    public async Task A_re_plan_never_leaves_the_redirect_the_report_path_reads_missing()
    {
        var h = await AcmeDevice.CommissionAsync();
        var probe = WatchRedirectTable(h.Plugin, AcmeDevice.NodeId, 2, AcmePack.EffectsCluster);

        await h.Plugin.PlanForNodeAsync(AcmeDevice.NodeId, CancellationToken.None, refresh: true);

        probe.Observations.Should().NotBeEmpty("the re-plan must really have touched the redirect table");
        probe.Observations.Should().OnlyContain(target => target == AcmeDevice.LightSource);
    }

    private static RedirectProbe WatchRedirectTable(
        MatterPlugin plugin, ulong nodeId, ushort endpointId, uint clusterId)
    {
        var field = typeof(MatterPlugin).GetField(
            "_vendorStateTargets", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var current = (CheckpointMap<(ulong NodeId, ushort EndpointId, uint ClusterId), string>)
            field.GetValue(plugin)!;
        current.Should().ContainKey((nodeId, endpointId, clusterId),
            "the device must already be redirected, or the re-plan below measures nothing");
        var probe = new RedirectProbe(() => plugin.VendorStateTarget(nodeId, endpointId, clusterId));
        var watched = new CheckpointMap<(ulong, ushort, uint), string>(() => { }, probe);
        foreach (var entry in current) watched[entry.Key] = entry.Value;
        field.SetValue(plugin, watched);
        return probe;
    }

    private sealed class RedirectProbe(Func<string?> read)
        : IEqualityComparer<(ulong NodeId, ushort EndpointId, uint ClusterId)>
    {
        private bool _reading;

        public List<string?> Observations { get; } = [];

        public bool Equals(
            (ulong NodeId, ushort EndpointId, uint ClusterId) x,
            (ulong NodeId, ushort EndpointId, uint ClusterId) y)
        {
            Observe();
            return x.Equals(y);
        }

        public int GetHashCode((ulong NodeId, ushort EndpointId, uint ClusterId) key)
        {
            Observe();
            return key.GetHashCode();
        }

        private void Observe()
        {
            if (_reading) return;
            _reading = true;
            try { Observations.Add(read()); }
            finally { _reading = false; }
        }
    }

    [Fact]
    public async Task A_command_served_wholly_by_the_pack_reads_no_vendor_attribute_back()
    {
        var h = await AcmeDevice.CommissionAsync();
        h.Adapter.ReadRequests.Clear();

        await h.Plugin.SendDeviceCommandAsync(AcmeDevice.LightSource,
            DeviceCommand.Single(DeviceType.Light, DeviceCommandValue.OpenEnum("light.effect", "fire")),
            CancellationToken.None);

        h.Adapter.ReadRequests.Should().NotContain(r => r.ClusterId == AcmePack.EffectsCluster);
        LastLight(h)!.Effect.Should().BeNull();
        await ReportEffectAsync(h, "19");
        LastLight(h)!.Effect.Should().Be("fire");
    }
}
