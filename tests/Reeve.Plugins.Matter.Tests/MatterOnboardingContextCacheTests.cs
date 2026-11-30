using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Reeve.Adapters.Protocol;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Repairs;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterOnboardingContextCacheTests
{
    private const string DatasetTlv = "0e080000000000010000000300001235060004001fffe0";
    private const string BorderAgent = "AABBCCDDEEFF00112233445566778899";

    private static MatterPlugin CreatePlugin(IWorkloadCommandSender sender)
    {
        var host = Substitute.For<IPluginHostServices>();
        host.Logger.Returns(NullLogger.Instance);
        host.AuditSink.Returns(Substitute.For<IPluginAuditSink>());
        host.WithObjectStorage(new FakeObjectStorage());
        host.WithWorkloadCommandSender(sender);
        host.DeviceEvents.Returns(new CapturingDeviceEventSink());

        var issues = Substitute.For<IPluginIssueRegistry>();
        issues.RaiseIssueAsync(Arg.Any<string>(), Arg.Any<IssueSeverity>(), Arg.Any<string>(), Arg.Any<string?>(),
            Arg.Any<string?>(), Arg.Any<IReadOnlyDictionary<string, object?>?>(), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);
        issues.ClearIssueAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        host.IssueRegistry.Returns(issues);

        return new MatterPlugin(Guid.NewGuid(), new Dictionary<string, string>(), host);
    }

    [Fact]
    public async Task The_dataset_is_read_from_the_adapter_only_once_across_repeated_offer_calls()
    {
        var sender = new CountingDatasetSender();
        var plugin = CreatePlugin(sender);
        MatterPluginTestSeam.InjectCommandSender(plugin, sender);

        var first = await plugin.GetContextAsync(CancellationToken.None);
        for (var i = 0; i < 9; i++)
            await plugin.GetContextAsync(CancellationToken.None);

        first.Thread!.OperationalDatasetTlv.Should().Be(DatasetTlv);
        sender.DatasetReads.Should().Be(1,
            "the operational dataset is the network's identity — re-reading it on every offers call is what let "
            + "unrelated device traffic starve onboarding");
    }

    [Fact]
    public async Task A_cached_dataset_answers_even_when_the_adapter_has_stopped_responding()
    {
        var sender = new CountingDatasetSender();
        var plugin = CreatePlugin(sender);
        MatterPluginTestSeam.InjectCommandSender(plugin, sender);

        await plugin.GetContextAsync(CancellationToken.None);
        sender.Stalled = true;

        var afterDegradation = await plugin.GetContextAsync(CancellationToken.None);

        afterDegradation.Thread.Should().NotBeNull("a cached identity is still the truth");
        afterDegradation.Thread!.OperationalDatasetTlv.Should().Be(DatasetTlv);
        afterDegradation.Thread.BorderAgentId.Should().Be(BorderAgent);
    }

    [Fact]
    public async Task An_adapter_that_never_answered_still_degrades_to_an_empty_context_without_throwing()
    {
        var sender = new CountingDatasetSender { Stalled = true };
        var plugin = CreatePlugin(sender);
        MatterPluginTestSeam.InjectCommandSender(plugin, sender);

        var context = await plugin.GetContextAsync(CancellationToken.None);

        context.Thread.Should().BeNull();
    }

    private const string NamedTlv =
        "0e080000000000010000000300001935060004001fffe0020811111111222222220708fd00000000000000051000112233445566778899aabbccddeeff030f4f70656e5468726561642d31323334010212340c0402a0f7f8";

    private static Task HeartbeatAsync(MatterPlugin plugin, string source, string? networkName) =>
        plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.ThreadStatus,
            System.Text.Json.JsonSerializer.Serialize(
                new MatterThreadStatusEvent(source != MatterThreadSources.None, networkName, null, DateTimeOffset.UtcNow)
                    { Source = source },
                MatterAdapterSessionFrames.PayloadOptions));

    private const string ReplacedTlv = "0e080000000000020000000300001999060004001fffe0";

    [Fact]
    public async Task A_dataset_replaced_in_band_is_picked_up_instead_of_being_served_stale_for_good()
    {
        var sender = new CountingDatasetSender();
        var plugin = CreatePlugin(sender);
        MatterPluginTestSeam.InjectCommandSender(plugin, sender);

        (await plugin.GetContextAsync(CancellationToken.None)).Thread!.OperationalDatasetTlv.Should().Be(DatasetTlv);

        sender.Tlv = ReplacedTlv;
        MatterPluginTestSeam.MakeThreadDatasetRefreshDue(plugin);

        (await plugin.GetContextAsync(CancellationToken.None)).Thread!.OperationalDatasetTlv.Should().Be(
            DatasetTlv, "the refresh happens behind the call and never blocks it");

        await WaitUntilAsync(async () =>
            (await plugin.GetContextAsync(CancellationToken.None)).Thread!.OperationalDatasetTlv == ReplacedTlv);

        (await plugin.GetContextAsync(CancellationToken.None)).Thread!.OperationalDatasetTlv.Should().Be(
            ReplacedTlv, "once the background read lands, the phone is handed the dataset that opens the mesh");
    }

    [Fact]
    public async Task A_failed_replacement_read_keeps_serving_the_dataset_it_already_has()
    {
        var sender = new CountingDatasetSender();
        var plugin = CreatePlugin(sender);
        MatterPluginTestSeam.InjectCommandSender(plugin, sender);

        await plugin.GetContextAsync(CancellationToken.None);
        var readsBefore = sender.DatasetReads;

        sender.Stalled = true;
        MatterPluginTestSeam.MakeThreadDatasetRefreshDue(plugin);
        await plugin.GetContextAsync(CancellationToken.None);

        await WaitUntilAsync(() => Task.FromResult(sender.DatasetReads > readsBefore));

        var afterFailedRefresh = await plugin.GetContextAsync(CancellationToken.None);
        afterFailedRefresh.Thread.Should().NotBeNull("a failed refresh must never drop a dataset that worked");
        afterFailedRefresh.Thread!.OperationalDatasetTlv.Should().Be(DatasetTlv);
    }

    [Fact]
    public async Task A_heartbeat_naming_another_network_drops_the_cached_dataset_and_the_next_offer_reads_again()
    {
        var sender = new CountingDatasetSender { Tlv = NamedTlv };
        var plugin = CreatePlugin(sender);
        MatterPluginTestSeam.InjectCommandSender(plugin, sender);
        await plugin.GetContextAsync(CancellationToken.None);

        await HeartbeatAsync(plugin, MatterThreadSources.BorderRouter, "OpenThread-1234");
        await plugin.GetContextAsync(CancellationToken.None);
        sender.DatasetReads.Should().Be(1, "the same network is not a reason to re-read the key");

        await HeartbeatAsync(plugin, MatterThreadSources.BorderRouter, "Neighbours");
        await plugin.GetContextAsync(CancellationToken.None);
        sender.DatasetReads.Should().Be(2);
    }

    [Fact]
    public async Task A_heartbeat_saying_Thread_is_gone_stops_the_old_network_key_being_offered()
    {
        var sender = new CountingDatasetSender { Tlv = NamedTlv };
        var plugin = CreatePlugin(sender);
        MatterPluginTestSeam.InjectCommandSender(plugin, sender);
        await plugin.GetContextAsync(CancellationToken.None);

        sender.Disabled = true;
        await HeartbeatAsync(plugin, MatterThreadSources.None, networkName: null);

        (await plugin.GetContextAsync(CancellationToken.None)).Thread.Should().BeNull();
    }

    [Fact]
    public async Task A_background_refresh_answered_thread_disabled_drops_the_cache_instead_of_keeping_it()
    {
        var sender = new CountingDatasetSender();
        var plugin = CreatePlugin(sender);
        MatterPluginTestSeam.InjectCommandSender(plugin, sender);
        await plugin.GetContextAsync(CancellationToken.None);

        sender.Disabled = true;
        MatterPluginTestSeam.MakeThreadDatasetRefreshDue(plugin);
        await plugin.GetContextAsync(CancellationToken.None);
        await WaitUntilAsync(() => Task.FromResult(sender.DatasetReads >= 2));

        await WaitUntilAsync(async () => (await plugin.GetContextAsync(CancellationToken.None)).Thread is null);
    }

    [Fact]
    public async Task A_new_adapter_process_drops_the_cache_because_a_pasted_dataset_changes_only_with_a_restart()
    {
        var sender = new CountingDatasetSender();
        var plugin = CreatePlugin(sender);
        MatterPluginTestSeam.InjectCommandSender(plugin, sender);
        await plugin.GetContextAsync(CancellationToken.None);

        await plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.AdapterStarted,
            System.Text.Json.JsonSerializer.Serialize(
                new MatterAdapterStartedEvent("process-2", "1.0.0", DateTimeOffset.UtcNow),
                MatterAdapterSessionFrames.PayloadOptions));
        await plugin.GetContextAsync(CancellationToken.None);

        sender.DatasetReads.Should().Be(2);
    }

    [Fact]
    public async Task A_read_that_was_in_flight_when_the_dataset_was_dropped_does_not_put_it_back()
    {
        var sender = new CountingDatasetSender { Tlv = NamedTlv };
        var plugin = CreatePlugin(sender);
        MatterPluginTestSeam.InjectCommandSender(plugin, sender);
        await plugin.GetContextAsync(CancellationToken.None);

        sender.Hold = new TaskCompletionSource();
        MatterPluginTestSeam.MakeThreadDatasetRefreshDue(plugin);
        await plugin.GetContextAsync(CancellationToken.None);
        await WaitUntilAsync(() => Task.FromResult(sender.DatasetReads == 2));
        await HeartbeatAsync(plugin, MatterThreadSources.None, networkName: null);

        sender.Hold.SetResult();
        await WaitUntilAsync(() => Task.FromResult(!MatterPluginTestSeam.ThreadDatasetRefreshInFlight(plugin)));
        sender.Hold = null;

        await plugin.GetContextAsync(CancellationToken.None);
        sender.DatasetReads.Should().Be(3, "the answer described the network that was dropped, so the next offer reads again");
    }

    [Fact]
    public async Task A_first_read_in_flight_when_Thread_is_dropped_is_not_cached()
    {
        var sender = new CountingDatasetSender { Tlv = NamedTlv, Hold = new TaskCompletionSource() };
        var plugin = CreatePlugin(sender);
        MatterPluginTestSeam.InjectCommandSender(plugin, sender);

        var offer = plugin.GetContextAsync(CancellationToken.None);
        await WaitUntilAsync(() => Task.FromResult(sender.DatasetReads == 1));
        await HeartbeatAsync(plugin, MatterThreadSources.None, networkName: null);
        sender.Hold.SetResult();
        await offer;
        sender.Hold = null;

        await plugin.GetContextAsync(CancellationToken.None);
        sender.DatasetReads.Should().Be(2, "nothing was cached from the read that began before the drop");
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            if (await condition()) return;
            await Task.Delay(25);
        }

        throw new TimeoutException("The background dataset refresh did not land within the deadline.");
    }

    private sealed class CountingDatasetSender : IWorkloadCommandSender
    {
        public int DatasetReads;
        public bool Stalled { get; set; }
        public bool Disabled { get; set; }

        public TaskCompletionSource? Hold { get; set; }

        public string Tlv { get; set; } = DatasetTlv;

        public ValueTask<WorkloadSessionOwnership> GetSessionOwnershipAsync(string workloadId, CancellationToken ct = default)
            => ValueTask.FromResult(WorkloadSessionOwnership.Local);

        public ValueTask<WorkloadCommandDispatch> SendAdapterCommandAsync(string workloadId, AdapterCommand command, CancellationToken ct = default)
            => ValueTask.FromResult(new WorkloadCommandDispatch(WorkloadCommandDispatchOutcome.Delivered, 1, 1, 0));

        public Task<WorkloadCommandAwaitResult> SendAdapterCommandAndAwaitAsync(
            string workloadId, AdapterCommand command, TimeSpan timeout, CancellationToken ct = default)
        {
            if (command.CommandKind != MatterAdapterSessionFrames.CommandKinds.GetThreadDataset)
                return Task.FromResult(WorkloadCommandAwaitResult.NoSession);

            DatasetReads++;
            if (Disabled)
            {
                var refusal = $$"""
                    {"correlationId":"{{command.CorrelationId}}","success":false,
                     "errorCode":"thread_disabled","errorMessage":"Thread is not configured on this adapter"}
                    """;
                return Task.FromResult(WorkloadCommandAwaitResult.Completed(
                    new AdapterCommandResponse(command.CorrelationId, false, PayloadJson: refusal)));
            }

            if (Stalled)
                return Task.FromResult(WorkloadCommandAwaitResult.Timeout);

            var json = $$"""
                {"correlationId":"{{command.CorrelationId}}","success":true,
                 "operationalDatasetTlv":"{{Tlv}}","borderAgentId":"{{BorderAgent}}"}
                """;
            var answer = WorkloadCommandAwaitResult.Completed(
                new AdapterCommandResponse(command.CorrelationId, true, PayloadJson: json));
            return Hold is { } hold ? hold.Task.ContinueWith(_ => answer, TaskScheduler.Default) : Task.FromResult(answer);
        }
    }
}
