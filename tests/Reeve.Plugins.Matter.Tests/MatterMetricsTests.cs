using System;
using System.Diagnostics.Metrics;
using AwesomeAssertions;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterMetricsTests
{
    private static List<(string Instrument, double Value, IReadOnlyDictionary<string, object?> Tags)> Capture(
        string meterName, Action act)
    {
        var captured = new List<(string, double, IReadOnlyDictionary<string, object?>)>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (inst, l) =>
        {
            if (inst.Meter.Name == meterName) l.EnableMeasurementEvents(inst);
        };
        listener.SetMeasurementEventCallback<long>((inst, val, tags, _) =>
            captured.Add((inst.Name, val, tags.ToArray().ToDictionary(t => t.Key, t => t.Value))));
        listener.SetMeasurementEventCallback<double>((inst, val, tags, _) =>
            captured.Add((inst.Name, val, tags.ToArray().ToDictionary(t => t.Key, t => t.Value))));
        listener.Start();
        act();
        listener.Dispose();
        return captured;
    }

    private static string UniqueMeterName() => $"Reeve.Plugins.Matter.Test.{Guid.NewGuid():N}";

    [Fact]
    public void RecordCommission_EmitsOutcomeTaggedCounter()
    {
        var name = UniqueMeterName();
        var metrics = new MatterMetrics(name);
        var m = Capture(name, () => metrics.Commission(success: true));
        var e = m.Should().ContainSingle(x => x.Instrument == "reeve_matter_commissioning_total").Subject;
        e.Value.Should().Be(1);
        e.Tags["outcome"].Should().Be("success");
    }

    [Fact]
    public void RecordCommandLatency_EmitsHistogram_WithOpAndResultTags()
    {
        var name = UniqueMeterName();
        var metrics = new MatterMetrics(name);
        var m = Capture(name, () => metrics.CommandLatency("invoke", success: false, ms: 42.5));
        var e = m.Should().ContainSingle(x => x.Instrument == "reeve_matter_command_latency_ms").Subject;
        e.Value.Should().Be(42.5);
        e.Tags["op"].Should().Be("invoke");
        e.Tags["result"].Should().Be("fail");
    }

    [Fact]
    public void RecordStateEmitted_EmitsOnlineTaggedCounter()
    {
        var name = UniqueMeterName();
        var metrics = new MatterMetrics(name);
        var m = Capture(name, () => metrics.StateEmitted(online: true));
        var e = m.Should().ContainSingle(x => x.Instrument == "reeve_matter_state_emitted_total").Subject;
        e.Tags["online"].Should().Be("true");
    }

    [Fact]
    public void DisposingOneInstancesMeter_LeavesAnotherInstanceExportingThroughTheSdk()
    {
        var name = UniqueMeterName();
        var exported = new List<Metric>();
        using var provider = Sdk.CreateMeterProviderBuilder()
            .AddMeter(name)
            .AddInMemoryExporter(exported)
            .Build();
        var first = new MatterMetrics(name, instanceId: Guid.NewGuid().ToString());
        var second = new MatterMetrics(name, instanceId: Guid.NewGuid().ToString());
        first.StateEmitted(true);
        second.StateEmitted(true);
        provider.ForceFlush();
        exported.Clear();

        first.Dispose();
        provider.ForceFlush();
        exported.Clear();
        second.StateEmitted(true);
        provider.ForceFlush();

        exported.Should().Contain(m => m.Name == "reeve_matter_state_emitted_total",
            "the host's SDK merges meters of equal identity, so a second instance's disposal must not end this one's stream");
        second.Dispose();
    }

    [Fact]
    public void TwoInstancesOfOnePlugin_HaveDistinctMeterIdentities()
    {
        var name = UniqueMeterName();
        using var a = new MatterMetrics(name, instanceId: "a");
        using var b = new MatterMetrics(name, instanceId: "b");

        a.Meter.Tags.Should().NotBeEquivalentTo(b.Meter.Tags);
        a.Meter.Name.Should().Be(b.Meter.Name, "the host subscribes by name and must still match both");
    }

    [Fact]
    public async Task APluginThatRecordsAStateEmission_PublishesItThroughItsOwnMeter()
    {
        var harness = MatterStateHarness.CreateWithTime();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": false}""");
        var meter = harness.Plugin.Metrics!.Meter;
        var names = new List<string>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (inst, l) => { if (ReferenceEquals(inst.Meter, meter)) l.EnableMeasurementEvents(inst); };
        listener.SetMeasurementEventCallback<long>((inst, _, _, _) => names.Add(inst.Name));
        listener.Start();

        var node = harness.MakeNode(0x7);
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);

        names.Should().Contain("reeve_matter_state_emitted_total");
        await harness.Plugin.DisposeAsync();
    }

    [Fact]
    public async Task StoppingThePlugin_DisposesItsMeter_AndRestartGetsAFreshOne()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        var plugin = harness.Plugin;
        var first = plugin.Metrics!.Meter;
        var completed = new List<Meter>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (inst, l) => l.EnableMeasurementEvents(inst);
        listener.MeasurementsCompleted = (inst, _) => completed.Add(inst.Meter);
        listener.Start();

        await plugin.StopAsync(CancellationToken.None);

        completed.Should().Contain(first, "the stopped instance must not leave its meter registered with the host");
        plugin.Metrics.Should().BeNull();

        await plugin.StartAsync(CancellationToken.None, new StubSender());
        plugin.Metrics.Should().NotBeNull().And.Subject.As<MatterMetrics>().Meter.Should().NotBeSameAs(first);
        await plugin.DisposeAsync();
    }

    [Fact]
    public async Task DisposingThePlugin_DisposesItsMeter()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        var meter = harness.Plugin.Metrics!.Meter;
        var completed = new List<Meter>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (inst, l) => l.EnableMeasurementEvents(inst);
        listener.MeasurementsCompleted = (inst, _) => completed.Add(inst.Meter);
        listener.Start();

        await harness.Plugin.DisposeAsync();

        completed.Should().Contain(meter);
    }

    [Fact]
    public async Task ThePluginsMeterNamesItsInstance_FromConstructionAndAcrossARestart()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        var plugin = harness.Plugin;
        var expected = new KeyValuePair<string, object?>(MatterMetrics.InstanceTag, harness.InstanceId.ToString());

        plugin.Metrics!.Meter.Tags.Should().Contain(expected);

        await plugin.StopAsync(CancellationToken.None);
        await plugin.StartAsync(CancellationToken.None, new StubSender());

        plugin.Metrics!.Meter.Tags.Should().Contain(expected);
        await plugin.DisposeAsync();
    }

    [Fact]
    public async Task AfterDispose_StopIsANoOp_AndStartCreatesNoMeter()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        var plugin = harness.Plugin;
        await plugin.DisposeAsync();

        await plugin.Invoking(p => p.StopAsync(CancellationToken.None)).Should().NotThrowAsync();
        await plugin.StartAsync(CancellationToken.None, new StubSender());

        plugin.Metrics.Should().BeNull("a meter created after teardown would never be disposed");
    }

    private sealed class StubSender : Reeve.PluginAbstractions.IWorkloadCommandSender
    {
        public ValueTask<Reeve.PluginAbstractions.WorkloadSessionOwnership> GetSessionOwnershipAsync(string workloadId, CancellationToken ct = default)
            => ValueTask.FromResult(Reeve.PluginAbstractions.WorkloadSessionOwnership.Local);

        public ValueTask<Reeve.PluginAbstractions.WorkloadCommandDispatch> SendAdapterCommandAsync(string workloadId, Reeve.Adapters.Protocol.AdapterCommand command, CancellationToken ct = default)
            => ValueTask.FromResult(new Reeve.PluginAbstractions.WorkloadCommandDispatch(Reeve.PluginAbstractions.WorkloadCommandDispatchOutcome.NoSession, 0, 0, 0));

        public Task<Reeve.PluginAbstractions.WorkloadCommandAwaitResult> SendAdapterCommandAndAwaitAsync(string workloadId, Reeve.Adapters.Protocol.AdapterCommand command, TimeSpan timeout, CancellationToken ct = default)
            => Task.FromResult(new Reeve.PluginAbstractions.WorkloadCommandAwaitResult(Reeve.PluginAbstractions.WorkloadCommandAwaitOutcome.Timeout, null!));
    }
}
