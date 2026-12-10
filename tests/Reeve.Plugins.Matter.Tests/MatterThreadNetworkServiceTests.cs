using AwesomeAssertions;
using NSubstitute;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterThreadNetworkServiceTests
{
    private const string Dataset = "000300000F020801020304050607080510000102030405060708090A0B0C0D0E0F03044E657374";
    private const string ReplacementDataset = "000300000F020811121314151617180510000102030405060708090A0B0C0D0E0F03044E657374";
    private const string PanId = "0102030405060708";

    [Fact]
    public async Task Accept_requires_a_seen_mesh_and_persists_only_after_adapter_accepts()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        await DeliverStatusAsync(harness, Status(MatterThreadSources.None, [Router("Nest", PanId)]));

        var result = await harness.Plugin.AcceptThreadNetworkAsync(Dataset, "phone", Guid.NewGuid(), false,
            CancellationToken.None);

        result.Outcome.Should().Be("accepted");
        harness.Adapter.ThreadNetworkRequests.Should().ContainSingle().Which.OperationalDatasetTlv.Should().Be(Dataset);
        (await ReadStoreAsync(harness)).Network!.DatasetTlv.Should().Be(Dataset);
        await harness.Host.AuditSink.Received(1).WriteAsync("matter.thread-network.accepted", "PluginInstance",
            entityId: harness.InstanceId, actorUserId: Arg.Any<Guid?>(), metadata: Arg.Is<object>(metadata =>
                !System.Text.Json.JsonSerializer.Serialize(metadata).Contains(Dataset, StringComparison.OrdinalIgnoreCase)
                && !System.Text.Json.JsonSerializer.Serialize(metadata).Contains("000102030405060708090A0B0C0D0E0F", StringComparison.OrdinalIgnoreCase)),
            cancellationToken: Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Adapter_refusal_does_not_store_or_audit_the_dataset()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        await DeliverStatusAsync(harness, Status(MatterThreadSources.None, [Router("Nest", PanId)]));
        harness.Adapter.ThreadNetworkSuccess = false;
        harness.Adapter.ThreadNetworkErrorCode = MatterThreadNetworkErrorCodes.InvalidDataset;

        var result = await harness.Plugin.AcceptThreadNetworkAsync(Dataset, "phone", null, false,
            CancellationToken.None);

        result.Outcome.Should().Be(MatterThreadNetworkErrorCodes.InvalidDataset);
        (await ReadStoreAsync(harness)).Status.Should().Be(MatterImportedThreadNetworkReadStatus.Missing);
        harness.Host.AuditSink.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task Store_write_failure_compensates_the_adapter_with_a_clear()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        await DeliverStatusAsync(harness, Status(MatterThreadSources.None, [Router("Nest", PanId)]));
        ((FakeObjectStorage)harness.Storage).FailWrites = true;

        var result = await harness.Plugin.AcceptThreadNetworkAsync(Dataset, "phone", null, false,
            CancellationToken.None);

        result.Outcome.Should().Be("storage-failed");
        harness.Adapter.ThreadNetworkRequests.Should().HaveCount(2);
        harness.Adapter.ThreadNetworkRequests[^1].OperationalDatasetTlv.Should().BeNull();
        ((FakeObjectStorage)harness.Storage).FailWrites = false;
    }

    [Fact]
    public async Task A_status_older_than_the_local_freshness_window_cannot_verify_acceptance()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        await DeliverStatusAsync(harness, Status(MatterThreadSources.None, [Router("Nest", PanId)]));
        harness.Time!.Advance(TimeSpan.FromMinutes(10));

        var result = await harness.Plugin.AcceptThreadNetworkAsync(Dataset, "phone", null, false,
            CancellationToken.None);

        result.Outcome.Should().Be("cannot-verify");
        harness.Adapter.ThreadNetworkRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task Mesh_not_seen_lists_distinct_mesh_names_and_extended_pan_ids()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        await DeliverStatusAsync(harness, Status(MatterThreadSources.None,
        [
            Router("Nearby", "1112131415161718"),
            Router("Nearby", "1112131415161718") with { InstanceName = "another border agent" },
        ]));

        var result = await harness.Plugin.AcceptThreadNetworkAsync(Dataset, "phone", null, false,
            CancellationToken.None);

        result.Outcome.Should().Be("mesh-not-seen");
        result.SeenMeshes.Should().ContainSingle().Which.Should().Be("Nearby (1112131415161718)");
    }

    [Fact]
    public async Task Accepted_repair_replaces_the_stored_network_and_audits_replaced()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        var store = Store(harness);
        await store.WriteAsync(new MatterImportedThreadNetwork(Dataset, DateTimeOffset.UtcNow, "phone", null,
            "Nest", PanId), CancellationToken.None);
        await DeliverStatusAsync(harness, Status(MatterThreadSources.None, [Router("Nest", "1112131415161718")]));

        var result = await harness.Plugin.AcceptThreadNetworkAsync(ReplacementDataset, "sharing-code", Guid.NewGuid(),
            replacing: true, CancellationToken.None);

        result.Outcome.Should().Be("accepted");
        (await store.ReadAsync(CancellationToken.None)).Network!.DatasetTlv.Should().Be(ReplacementDataset);
        await harness.Host.AuditSink.Received(1).WriteAsync("matter.thread-network.replaced", "PluginInstance",
            entityId: harness.InstanceId, actorUserId: Arg.Any<Guid?>(), metadata: Arg.Any<object>(),
            cancellationToken: Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Forget_refuses_when_the_adapter_answers_source_configured_and_keeps_the_stored_record()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        var store = Store(harness);
        await store.WriteAsync(new MatterImportedThreadNetwork(Dataset, DateTimeOffset.UtcNow, "phone", null,
            "Nest", PanId), CancellationToken.None);
        harness.Adapter.ThreadNetworkSuccess = false;
        harness.Adapter.ThreadNetworkErrorCode = MatterThreadNetworkErrorCodes.SourceConfigured;

        var outcome = await harness.Plugin.ForgetThreadNetworkAsync(null, CancellationToken.None);

        outcome.Should().Be("source-configured");
        (await store.ReadAsync(CancellationToken.None)).Status.Should().Be(MatterImportedThreadNetworkReadStatus.Readable);
        await harness.Host.AuditSink.DidNotReceive().WriteAsync("matter.thread-network.forgotten", "PluginInstance",
            entityId: harness.InstanceId, actorUserId: Arg.Any<Guid?>(), metadata: Arg.Any<object>(),
            cancellationToken: Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Restore_does_not_read_the_store_until_it_owns_the_operation_gate()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        await Store(harness).WriteAsync(new MatterImportedThreadNetwork(Dataset, DateTimeOffset.UtcNow, "phone", null,
            "Nest", PanId), CancellationToken.None);
        var reads = 0;
        ((FakeObjectStorage)harness.Storage).OnExists = () => Interlocked.Increment(ref reads);
        var gate = (SemaphoreSlim)typeof(MatterPlugin).GetField("_threadNetworkGate",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(harness.Plugin)!;
        await gate.WaitAsync();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var restoreMethod = typeof(MatterPlugin).GetMethod("RestoreImportedThreadNetworkAsync",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var restore = Task.Run(async () =>
        {
            started.TrySetResult();
            await (Task)restoreMethod.Invoke(harness.Plugin, [CancellationToken.None])!;
        });
        await started.Task;
        await Task.Delay(75);
        reads.Should().Be(0);
        gate.Release();
        await restore;
        reads.Should().Be(1);
    }

    [Fact]
    public async Task Forget_does_not_delete_when_adapter_send_fails()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        var store = Store(harness);
        await store.WriteAsync(new MatterImportedThreadNetwork(Dataset, DateTimeOffset.UtcNow, "phone", null,
            "Nest", PanId), CancellationToken.None);
        harness.Adapter.ThreadNetworkSuccess = false;
        harness.Adapter.ThreadNetworkErrorCode = "send-failed";

        (await harness.Plugin.ForgetThreadNetworkAsync(null, CancellationToken.None)).Should().Be("send-failed");
        (await store.ReadAsync(CancellationToken.None)).Status.Should().Be(MatterImportedThreadNetworkReadStatus.Readable);
    }

    [Fact]
    public async Task Reconciliation_retries_a_transient_adapter_send_failure_on_the_next_heartbeat()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        SetSessionReady(harness);
        harness.Adapter.ThreadNetworkSuccess = false;
        harness.Adapter.ThreadNetworkErrorCode = "send-failed";
        var status = Status(MatterThreadSources.Imported, []);
        await DeliverStatusAsync(harness, status);
        await harness.Plugin.ThreadNetworkReconcileTask.WaitAsync(TimeSpan.FromSeconds(5));
        harness.Adapter.ThreadNetworkRequests.Should().ContainSingle();

        harness.Adapter.ThreadNetworkSuccess = true;
        await DeliverStatusAsync(harness, status);
        await harness.Plugin.ThreadNetworkReconcileTask.WaitAsync(TimeSpan.FromSeconds(5));
        harness.Adapter.ThreadNetworkRequests.Should().HaveCount(2);
        harness.Adapter.ThreadNetworkRequests[^1].OperationalDatasetTlv.Should().BeNull();
    }

    [Fact]
    public async Task Reconciliation_backs_off_repeated_send_failures_without_an_error_code()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        SetSessionReady(harness);
        await Store(harness).WriteAsync(new MatterImportedThreadNetwork(Dataset, harness.Time!.GetUtcNow(), "phone",
            null, "Nest", PanId), CancellationToken.None);
        harness.Adapter.ThreadNetworkSuccess = false;
        var status = Status(MatterThreadSources.None, []);

        await DeliverStatusAsync(harness, status);
        await harness.Plugin.ThreadNetworkReconcileTask.WaitAsync(TimeSpan.FromSeconds(5));
        harness.Adapter.ThreadNetworkRequests.Should().ContainSingle();

        harness.Time.Advance(TimeSpan.FromSeconds(30));
        await DeliverStatusAsync(harness, status);
        await harness.Plugin.ThreadNetworkReconcileTask.WaitAsync(TimeSpan.FromSeconds(5));
        harness.Adapter.ThreadNetworkRequests.Should().ContainSingle();

        harness.Time.Advance(MatterPlugin.ThreadNetworkReconcileRetryBackoff - TimeSpan.FromSeconds(30));
        await DeliverStatusAsync(harness, status);
        await harness.Plugin.ThreadNetworkReconcileTask.WaitAsync(TimeSpan.FromSeconds(5));
        harness.Adapter.ThreadNetworkRequests.Should().HaveCount(2);
    }

    [Fact]
    public async Task First_staleness_decision_after_restart_retries_a_failed_forget_issue_clear()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        await Store(harness).WriteAsync(new MatterImportedThreadNetwork(Dataset, harness.Time!.GetUtcNow(), "phone", null,
            "Nest", PanId), CancellationToken.None);
        var clearFailure = true;
        harness.IssueRegistry.ClearIssueAsync(MatterPlugin.ThreadNetworkStaleIssueId, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                if (clearFailure)
                {
                    clearFailure = false;
                    throw new InvalidOperationException("temporary issue registry failure");
                }
                return Task.CompletedTask;
            });
        (await harness.Plugin.ForgetThreadNetworkAsync(null, CancellationToken.None)).Should().Be("forgotten");

        var restarted = MatterStateHarness.CreateWithManualTime(storage: harness.Storage, instanceId: harness.InstanceId);
        restarted.Host.IssueRegistry.Returns(harness.IssueRegistry);
        harness.IssueRegistry.ClearReceivedCalls();
        await ApplyStalenessAsync(restarted, Status(MatterThreadSources.None, []));

        await harness.IssueRegistry.Received(1).ClearIssueAsync(MatterPlugin.ThreadNetworkStaleIssueId,
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Forget_removes_a_record_that_cannot_be_decoded()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        var key = MatterFabricStore.PrefixFor(harness.InstanceId) + "thread-network";
        await harness.Storage.PutBytesAsync(key, System.Text.Encoding.UTF8.GetBytes("{bad json"));

        (await harness.Plugin.ForgetThreadNetworkAsync(null, CancellationToken.None)).Should().Be("forgotten");

        (await Store(harness).ReadAsync(CancellationToken.None)).Status.Should().Be(MatterImportedThreadNetworkReadStatus.Missing);
    }

    [Fact]
    public async Task Plugin_starts_and_reports_an_unreadable_import_record()
    {
        var harness = MatterStateHarness.CreateWithoutSession();
        var key = MatterFabricStore.PrefixFor(harness.InstanceId) + "thread-network";
        await harness.Storage.PutBytesAsync(key, System.Text.Encoding.UTF8.GetBytes("{bad json"));

        await harness.Plugin.StartAsync(CancellationToken.None);
        try
        {
            await harness.IssueRegistry.Received(1).RaiseIssueAsync(MatterPlugin.ThreadNetworkUnreadableIssueId,
                Arg.Any<Reeve.PluginAbstractions.Repairs.IssueSeverity>(),
                Arg.Is<string>(message => message.Contains("cannot be decrypted or read")), Arg.Any<string?>(),
                Arg.Any<string?>(), Arg.Any<IReadOnlyDictionary<string, object?>?>(), Arg.Any<CancellationToken>());
        }
        finally { await harness.Plugin.StopAsync(CancellationToken.None); }
    }

    [Fact]
    public async Task Forget_action_tracks_the_store_when_thread_status_is_observed()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        var store = Store(harness);
        harness.Plugin.InstanceActionFlows.Should().NotContain(f => f.ActionId == "matter-forget-thread-network");
        await store.WriteAsync(new MatterImportedThreadNetwork(Dataset, DateTimeOffset.UtcNow, "phone", null,
            "Nest", PanId), CancellationToken.None);

        await DeliverStatusAsync(harness, Status(MatterThreadSources.None, [Router("Nest", PanId)]));
        await SettleThreadNetworkAsync(harness);
        harness.Plugin.InstanceActionFlows.Should().Contain(f => f.ActionId == "matter-forget-thread-network");
        await store.DeleteAsync(CancellationToken.None);
        await DeliverStatusAsync(harness, Status(MatterThreadSources.None, [Router("Nest", PanId)]));
        await SettleThreadNetworkAsync(harness);
        harness.Plugin.InstanceActionFlows.Should().NotContain(f => f.ActionId == "matter-forget-thread-network");
    }

    [Fact]
    public async Task Onboarding_uses_the_stored_dataset_for_an_imported_thread_source()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        await Store(harness).WriteAsync(new MatterImportedThreadNetwork(Dataset, DateTimeOffset.UtcNow, "phone", null,
            "Nest", PanId), CancellationToken.None);
        await DeliverStatusAsync(harness, Status(MatterThreadSources.Imported, [Router("Nest", PanId)])
            with { ConfiguredExtendedPanId = PanId });

        var context = await harness.Plugin.GetContextAsync(CancellationToken.None);

        context.Thread!.OperationalDatasetTlv.Should().Be(Dataset);
        harness.Adapter.ThreadNetworkRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task Status_renders_the_current_store_record_not_a_replica_cache()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        var store = Store(harness);
        await store.WriteAsync(new MatterImportedThreadNetwork(Dataset, DateTimeOffset.UtcNow, "phone", null,
            "Nest", PanId), CancellationToken.None);

        (await RenderStatusAsync(harness)).Should().Contain("Nest").And.Contain(PanId).And.Contain("the phone");
        await store.DeleteAsync(CancellationToken.None);
        (await RenderStatusAsync(harness)).Should().NotContain("Nest").And.NotContain(PanId);
    }

    [Fact]
    public async Task A_caller_that_is_already_gone_changes_nothing_and_sends_nothing()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        await DeliverStatusAsync(harness, Status(MatterThreadSources.None, [Router("Nest", PanId)]));
        using var request = new CancellationTokenSource();
        await request.CancelAsync();

        var accept = () => harness.Plugin.AcceptThreadNetworkAsync(Dataset, "phone", null, false, request.Token);

        await accept.Should().ThrowAsync<OperationCanceledException>();
        harness.Adapter.ThreadNetworkRequests.Should().BeEmpty();
        (await ReadStoreAsync(harness)).Status.Should().Be(MatterImportedThreadNetworkReadStatus.Missing);
    }

    [Fact]
    public async Task A_caller_that_leaves_while_the_adapter_applies_the_network_still_gets_it_stored_and_audited()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        await DeliverStatusAsync(harness, Status(MatterThreadSources.None, [Router("Nest", PanId)]));
        using var request = new CancellationTokenSource();
        harness.Adapter.OnCommand = command =>
        {
            if (command.CommandKind == MatterAdapterSessionFrames.CommandKinds.SetThreadNetwork) request.Cancel();
        };

        var result = await harness.Plugin.AcceptThreadNetworkAsync(Dataset, "phone", null, false, request.Token);

        result.Outcome.Should().Be("accepted");
        harness.Adapter.ThreadNetworkRequests.Should().ContainSingle().Which.OperationalDatasetTlv.Should().Be(Dataset);
        (await ReadStoreAsync(harness)).Network!.DatasetTlv.Should().Be(Dataset);
        await harness.Host.AuditSink.Received(1).WriteAsync("matter.thread-network.accepted", "PluginInstance",
            Arg.Any<Guid?>(), Arg.Any<Guid?>(), Arg.Any<object?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_caller_that_leaves_after_the_network_is_stored_still_gets_it_audited()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        await DeliverStatusAsync(harness, Status(MatterThreadSources.None, [Router("Nest", PanId)]));
        using var request = new CancellationTokenSource();
        var audited = false;
        harness.Host.AuditSink.WriteAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<Guid?>(),
            Arg.Any<object?>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            request.Cancel();
            call.ArgAt<CancellationToken>(5).ThrowIfCancellationRequested();
            audited = true;
            return Task.CompletedTask;
        });

        var result = await harness.Plugin.AcceptThreadNetworkAsync(Dataset, "phone", null, false, request.Token);

        result.Outcome.Should().Be("accepted");
        audited.Should().BeTrue();
        (await ReadStoreAsync(harness)).Network!.DatasetTlv.Should().Be(Dataset);
    }

    [Fact]
    public async Task A_caller_that_leaves_while_the_adapter_forgets_the_network_still_gets_it_removed_and_audited()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        await Store(harness).WriteAsync(new MatterImportedThreadNetwork(Dataset, DateTimeOffset.UtcNow, "phone", null,
            "Nest", PanId), CancellationToken.None);
        using var request = new CancellationTokenSource();
        harness.Adapter.OnCommand = command =>
        {
            if (command.CommandKind == MatterAdapterSessionFrames.CommandKinds.SetThreadNetwork) request.Cancel();
        };

        var outcome = await harness.Plugin.ForgetThreadNetworkAsync(null, request.Token);

        outcome.Should().Be("forgotten");
        harness.Adapter.ThreadNetworkRequests.Should().ContainSingle().Which.OperationalDatasetTlv.Should().BeNull();
        (await ReadStoreAsync(harness)).Status.Should().Be(MatterImportedThreadNetworkReadStatus.Missing);
        await harness.Host.AuditSink.Received(1).WriteAsync("matter.thread-network.forgotten", "PluginInstance",
            Arg.Any<Guid?>(), Arg.Any<Guid?>(), Arg.Any<object?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_caller_that_leaves_after_the_network_is_removed_still_gets_the_removal_audited()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        await Store(harness).WriteAsync(new MatterImportedThreadNetwork(Dataset, DateTimeOffset.UtcNow, "phone", null,
            "Nest", PanId), CancellationToken.None);
        using var request = new CancellationTokenSource();
        var audited = false;
        harness.Host.AuditSink.WriteAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<Guid?>(),
            Arg.Any<object?>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            request.Cancel();
            call.ArgAt<CancellationToken>(5).ThrowIfCancellationRequested();
            audited = true;
            return Task.CompletedTask;
        });

        var outcome = await harness.Plugin.ForgetThreadNetworkAsync(null, request.Token);

        outcome.Should().Be("forgotten");
        audited.Should().BeTrue();
    }

    [Fact]
    public async Task A_forget_whose_caller_is_already_gone_changes_nothing()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        await Store(harness).WriteAsync(new MatterImportedThreadNetwork(Dataset, DateTimeOffset.UtcNow, "phone", null,
            "Nest", PanId), CancellationToken.None);
        using var request = new CancellationTokenSource();
        await request.CancelAsync();

        var forget = () => harness.Plugin.ForgetThreadNetworkAsync(null, request.Token);

        await forget.Should().ThrowAsync<OperationCanceledException>();
        harness.Adapter.ThreadNetworkRequests.Should().BeEmpty();
        (await ReadStoreAsync(harness)).Status.Should().Be(MatterImportedThreadNetworkReadStatus.Readable);
    }

    [Fact]
    public async Task A_forget_waiting_behind_repush_is_the_last_adapter_operation()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        await Store(harness).WriteAsync(new MatterImportedThreadNetwork(Dataset, DateTimeOffset.UtcNow, "phone", null,
            "Nest", PanId), CancellationToken.None);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var firstSet = 0;
        harness.Adapter.OnCommand = command =>
        {
            if (command.CommandKind == MatterAdapterSessionFrames.CommandKinds.SetThreadNetwork
                && Interlocked.Increment(ref firstSet) == 1)
            {
                entered.TrySetResult();
                release.Wait(TimeSpan.FromSeconds(10)).Should().BeTrue();
            }
        };
        var restoreMethod = typeof(MatterPlugin).GetMethod("RestoreImportedThreadNetworkAsync",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var restore = Task.Run(async () => await (Task)restoreMethod.Invoke(harness.Plugin,
            [CancellationToken.None])!);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var forget = harness.Plugin.ForgetThreadNetworkAsync(null, CancellationToken.None);

        await Task.Yield();
        forget.IsCompleted.Should().BeFalse();
        release.Set();
        await Task.WhenAll(restore, forget);

        harness.Adapter.ThreadNetworkRequests.Should().HaveCount(2);
        harness.Adapter.ThreadNetworkRequests[^1].OperationalDatasetTlv.Should().BeNull();
        (await ReadStoreAsync(harness)).Status.Should().Be(MatterImportedThreadNetworkReadStatus.Missing);
    }

    [Fact]
    public async Task Staleness_is_raised_after_continuous_browsed_absence_and_cleared_by_forget()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        await Store(harness).WriteAsync(new MatterImportedThreadNetwork(Dataset, harness.Time!.GetUtcNow(), "phone",
            null, "Nest", PanId), CancellationToken.None);
        await ApplyStalenessAsync(harness, Status(MatterThreadSources.None, []));
        harness.Time.Advance(TimeSpan.FromMinutes(30));
        await ApplyStalenessAsync(harness, Status(MatterThreadSources.None, []));

        await harness.IssueRegistry.Received(1).RaiseIssueAsync(MatterPlugin.ThreadNetworkStaleIssueId,
            Arg.Any<Reeve.PluginAbstractions.Repairs.IssueSeverity>(), Arg.Is<string>(message =>
                message.Contains("Nest") && message.Contains("phone")),
            Arg.Any<string?>(), MatterPlugin.ThreadRepairFlowId,
            Arg.Any<IReadOnlyDictionary<string, object?>?>(), Arg.Any<CancellationToken>());
        (await harness.Plugin.ForgetThreadNetworkAsync(null, CancellationToken.None)).Should().Be("forgotten");
        await harness.IssueRegistry.Received(1).ClearIssueAsync(MatterPlugin.ThreadNetworkStaleIssueId,
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Seeing_the_imported_mesh_clears_staleness_and_restarts_the_absence_clock()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        await Store(harness).WriteAsync(new MatterImportedThreadNetwork(Dataset, harness.Time!.GetUtcNow(), "phone",
            null, "Nest", PanId), CancellationToken.None);
        await ApplyStalenessAsync(harness, Status(MatterThreadSources.None, []));
        ((DateTimeOffset?)typeof(MatterPlugin).GetField("_threadNetworkAbsentSince",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(harness.Plugin))
            .Should().Be(harness.Time.GetUtcNow());
        harness.Time.Advance(TimeSpan.FromMinutes(20));
        await ApplyStalenessAsync(harness, Status(MatterThreadSources.None, [Router("Nest", PanId)]));
        ((DateTimeOffset?)typeof(MatterPlugin).GetField("_threadNetworkAbsentSince",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(harness.Plugin))
            .Should().BeNull();
        harness.Time.Advance(TimeSpan.FromMinutes(20));
        await ApplyStalenessAsync(harness, Status(MatterThreadSources.None, []));
        var absenceBegan = (DateTimeOffset?)typeof(MatterPlugin).GetField("_threadNetworkAbsentSince",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(harness.Plugin);
        absenceBegan.Should().Be(harness.Time.GetUtcNow());

        await harness.IssueRegistry.DidNotReceive().RaiseIssueAsync(MatterPlugin.ThreadNetworkStaleIssueId,
            Arg.Any<Reeve.PluginAbstractions.Repairs.IssueSeverity>(), Arg.Any<string>(), Arg.Any<string?>(),
            Arg.Any<string?>(), Arg.Any<IReadOnlyDictionary<string, object?>?>(), Arg.Any<CancellationToken>());

        harness.Time.Advance(TimeSpan.FromMinutes(30));
        (harness.Time.GetUtcNow() - absenceBegan!.Value).Should().Be(MatterThreadStaleness.Threshold);
        MatterThreadStaleness.Decide(absenceBegan, Status(MatterThreadSources.None, []),
            (await ReadStoreAsync(harness)).Network!, harness.Time.GetUtcNow(), false).Action
            .Should().Be(MatterThreadStaleness.Action.Raise);
        await ApplyStalenessAsync(harness, Status(MatterThreadSources.None, []));
        await harness.IssueRegistry.Received(1).RaiseIssueAsync(MatterPlugin.ThreadNetworkStaleIssueId,
            Arg.Any<Reeve.PluginAbstractions.Repairs.IssueSeverity>(), Arg.Any<string>(), Arg.Any<string?>(),
            MatterPlugin.ThreadRepairFlowId, Arg.Any<IReadOnlyDictionary<string, object?>?>(), Arg.Any<CancellationToken>());
        harness.IssueRegistry.ClearReceivedCalls();
        await ApplyStalenessAsync(harness, Status(MatterThreadSources.None, [Router("Nest", PanId)]));
        await harness.IssueRegistry.Received(1).ClearIssueAsync(MatterPlugin.ThreadNetworkStaleIssueId,
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Reconciliation_clears_an_adapter_import_when_the_store_is_empty()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        SetSessionReady(harness);
        var status = Status(MatterThreadSources.Imported, []);
        await DeliverStatusAsync(harness, status);
        await ApplyStalenessAsync(harness, status);
        await harness.Plugin.ThreadNetworkReconcileTask.WaitAsync(TimeSpan.FromSeconds(5));
        harness.Adapter.ThreadNetworkRequests.Should().ContainSingle().Which.OperationalDatasetTlv.Should().BeNull();
    }

    [Fact]
    public async Task Reconciliation_restores_the_store_when_the_adapter_reports_no_network()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        SetSessionReady(harness);
        await Store(harness).WriteAsync(new MatterImportedThreadNetwork(Dataset, DateTimeOffset.UtcNow, "phone", null, "Nest", PanId), CancellationToken.None);
        var status = Status(MatterThreadSources.None, []);
        await DeliverStatusAsync(harness, status);
        await ApplyStalenessAsync(harness, status);
        await harness.Plugin.ThreadNetworkReconcileTask.WaitAsync(TimeSpan.FromSeconds(5));
        harness.Adapter.ThreadNetworkRequests.Should().ContainSingle().Which.OperationalDatasetTlv.Should().Be(Dataset);
    }

    [Fact]
    public async Task Reconciliation_uses_extended_pan_id_when_same_named_mesh_was_replaced()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        SetSessionReady(harness);
        await Store(harness).WriteAsync(new MatterImportedThreadNetwork(Dataset, DateTimeOffset.UtcNow, "phone", null, "Nest", PanId), CancellationToken.None);
        var status = Status(MatterThreadSources.Imported, []) with { ConfiguredExtendedPanId = "1112131415161718" };
        await DeliverStatusAsync(harness, status);
        await ApplyStalenessAsync(harness, status);
        await harness.Plugin.ThreadNetworkReconcileTask.WaitAsync(TimeSpan.FromSeconds(5));
        harness.Adapter.ThreadNetworkRequests.Should().ContainSingle().Which.OperationalDatasetTlv.Should().Be(Dataset);
    }

    [Fact]
    public async Task Reconciliation_does_not_send_when_the_adapter_matches_the_store()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        SetSessionReady(harness);
        await Store(harness).WriteAsync(new MatterImportedThreadNetwork(Dataset, DateTimeOffset.UtcNow, "phone", null, "Nest", PanId), CancellationToken.None);
        var status = Status(MatterThreadSources.Imported, []) with { ConfiguredExtendedPanId = PanId };
        await DeliverStatusAsync(harness, status);
        await ApplyStalenessAsync(harness, status);
        await harness.Plugin.ThreadNetworkReconcileTask.WaitAsync(TimeSpan.FromSeconds(5));
        harness.Adapter.ThreadNetworkRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_sighting_clears_an_issue_after_plugin_restart()
    {
        var first = MatterStateHarness.CreateWithManualTime();
        await Store(first).WriteAsync(new MatterImportedThreadNetwork(Dataset, first.Time!.GetUtcNow(), "phone", null, "Nest", PanId), CancellationToken.None);
        await ApplyStalenessAsync(first, Status(MatterThreadSources.None, []));
        first.Time.Advance(TimeSpan.FromMinutes(30));
        await ApplyStalenessAsync(first, Status(MatterThreadSources.None, []));
        var restarted = MatterStateHarness.CreateWithManualTime(storage: first.Storage, instanceId: first.InstanceId);
        await Store(restarted).ReadAsync(CancellationToken.None);
        await ApplyStalenessAsync(restarted, Status(MatterThreadSources.None, [Router("Nest", PanId)]));
        await restarted.IssueRegistry.Received().ClearIssueAsync(MatterPlugin.ThreadNetworkStaleIssueId, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Ownership_return_resets_the_stale_latch_and_clears_an_issue_raised_by_another_replica()
    {
        var first = MatterStateHarness.CreateWithManualTime();
        var second = MatterStateHarness.CreateWithManualTime(storage: first.Storage, instanceId: first.InstanceId);
        var sharedIssues = first.IssueRegistry;
        first.Host.IssueRegistry.Returns(sharedIssues);
        second.Host.IssueRegistry.Returns(sharedIssues);
        await Store(first).WriteAsync(new MatterImportedThreadNetwork(Dataset, first.Time!.GetUtcNow(), "phone", null,
            "Nest", PanId), CancellationToken.None);

        await ApplyStalenessAsync(first, Status(MatterThreadSources.None, [Router("Nest", PanId)]));
        first.Adapter.Ownership = WorkloadSessionOwnership.Remote;
        await ResolveOwnershipAsync(first);

        await ApplyStalenessAsync(second, Status(MatterThreadSources.None, []));
        second.Time!.Advance(MatterThreadStaleness.Threshold);
        await ApplyStalenessAsync(second, Status(MatterThreadSources.None, []));
        await sharedIssues.Received(1).RaiseIssueAsync(MatterPlugin.ThreadNetworkStaleIssueId,
            Arg.Any<Reeve.PluginAbstractions.Repairs.IssueSeverity>(), Arg.Any<string>(), Arg.Any<string?>(),
            MatterPlugin.ThreadRepairFlowId, Arg.Any<IReadOnlyDictionary<string, object?>?>(), Arg.Any<CancellationToken>());

        sharedIssues.ClearReceivedCalls();
        first.Adapter.Ownership = WorkloadSessionOwnership.Local;
        await ApplyStalenessAsync(first, Status(MatterThreadSources.None, [Router("Nest", PanId)]));
        await sharedIssues.Received(1).ClearIssueAsync(MatterPlugin.ThreadNetworkStaleIssueId, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Ownership_return_starts_a_fresh_absence_clock_and_evaluates_the_absence()
    {
        var first = MatterStateHarness.CreateWithManualTime();
        var second = MatterStateHarness.CreateWithManualTime(storage: first.Storage, instanceId: first.InstanceId);
        var sharedIssues = first.IssueRegistry;
        first.Host.IssueRegistry.Returns(sharedIssues);
        second.Host.IssueRegistry.Returns(sharedIssues);
        await Store(first).WriteAsync(new MatterImportedThreadNetwork(Dataset, first.Time!.GetUtcNow(), "phone", null,
            "Nest", PanId), CancellationToken.None);
        first.Adapter.Ownership = WorkloadSessionOwnership.Local;
        await ApplyStalenessAsync(first, Status(MatterThreadSources.None, []));
        first.Time.Advance(MatterThreadStaleness.Threshold - TimeSpan.FromMinutes(1));
        await ApplyStalenessAsync(first, Status(MatterThreadSources.None, []));
        first.Adapter.Ownership = WorkloadSessionOwnership.Remote;
        await ResolveOwnershipAsync(first);

        second.Adapter.Ownership = WorkloadSessionOwnership.Local;
        await ApplyStalenessAsync(second, Status(MatterThreadSources.None, []));
        second.Time!.Advance(MatterThreadStaleness.Threshold);
        await ApplyStalenessAsync(second, Status(MatterThreadSources.None, []));
        sharedIssues.ClearReceivedCalls();

        first.Adapter.Ownership = WorkloadSessionOwnership.Local;
        await ApplyStalenessAsync(first, Status(MatterThreadSources.None, []));
        first.Time.Advance(TimeSpan.FromMinutes(1));
        await ApplyStalenessAsync(first, Status(MatterThreadSources.None, []));
        await sharedIssues.DidNotReceive().RaiseIssueAsync(MatterPlugin.ThreadNetworkStaleIssueId,
            Arg.Any<Reeve.PluginAbstractions.Repairs.IssueSeverity>(), Arg.Any<string>(), Arg.Any<string?>(),
            MatterPlugin.ThreadRepairFlowId, Arg.Any<IReadOnlyDictionary<string, object?>?>(), Arg.Any<CancellationToken>());

        first.Time.Advance(MatterThreadStaleness.Threshold - TimeSpan.FromMinutes(1));
        await ApplyStalenessAsync(first, Status(MatterThreadSources.None, []));
        await sharedIssues.Received(1).RaiseIssueAsync(MatterPlugin.ThreadNetworkStaleIssueId,
            Arg.Any<Reeve.PluginAbstractions.Repairs.IssueSeverity>(), Arg.Any<string>(), Arg.Any<string?>(),
            MatterPlugin.ThreadRepairFlowId, Arg.Any<IReadOnlyDictionary<string, object?>?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Unknown_ownership_probe_does_not_restart_the_local_absence_clock()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        await Store(harness).WriteAsync(new MatterImportedThreadNetwork(Dataset, harness.Time!.GetUtcNow(), "phone", null,
            "Nest", PanId), CancellationToken.None);
        harness.Adapter.Ownership = WorkloadSessionOwnership.Local;
        await ApplyStalenessAsync(harness, Status(MatterThreadSources.None, []));

        harness.Time.Advance(TimeSpan.FromMinutes(10));
        harness.Adapter.Ownership = WorkloadSessionOwnership.Unknown;
        await ResolveOwnershipAsync(harness);
        harness.Adapter.Ownership = WorkloadSessionOwnership.Local;
        await ResolveOwnershipAsync(harness);
        harness.Time.Advance(TimeSpan.FromMinutes(20));
        await ApplyStalenessAsync(harness, Status(MatterThreadSources.None, []));

        await harness.IssueRegistry.Received(1).RaiseIssueAsync(MatterPlugin.ThreadNetworkStaleIssueId,
            Arg.Any<Reeve.PluginAbstractions.Repairs.IssueSeverity>(), Arg.Any<string>(), Arg.Any<string?>(),
            MatterPlugin.ThreadRepairFlowId, Arg.Any<IReadOnlyDictionary<string, object?>?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Accept_after_ownership_returns_uses_the_fresh_receive_time_from_the_owner_frame()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        await Store(harness).WriteAsync(new MatterImportedThreadNetwork(Dataset, harness.Time!.GetUtcNow(), "phone", null,
            "Nest", PanId), CancellationToken.None);
        harness.Adapter.Ownership = WorkloadSessionOwnership.Local;
        await DeliverStatusAsync(harness, Status(MatterThreadSources.None, [Router("Nest", PanId)]));
        harness.Adapter.Ownership = WorkloadSessionOwnership.Remote;
        await ResolveOwnershipAsync(harness);
        harness.Adapter.Ownership = WorkloadSessionOwnership.Local;
        await ResolveOwnershipAsync(harness);

        var result = await harness.Plugin.AcceptThreadNetworkAsync(ReplacementDataset, "sharing-code", null,
            replacing: true, CancellationToken.None);

        result.Outcome.Should().Be("accepted");
    }

    [Fact]
    public async Task Transient_storage_failure_is_not_reported_as_an_unreadable_record()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        await Store(harness).WriteAsync(new MatterImportedThreadNetwork(Dataset, DateTimeOffset.UtcNow, "phone", null, "Nest", PanId), CancellationToken.None);
        ((FakeObjectStorage)harness.Storage).FailReads = true;
        (await ReadStoreAsync(harness)).Status.Should().Be(MatterImportedThreadNetworkReadStatus.StorageUnavailable);
        await harness.IssueRegistry.DidNotReceive().RaiseIssueAsync(MatterPlugin.ThreadNetworkUnreadableIssueId,
            Arg.Any<Reeve.PluginAbstractions.Repairs.IssueSeverity>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(),
            Arg.Any<IReadOnlyDictionary<string, object?>?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Reconciliation_does_not_clear_an_imported_adapter_for_an_unreadable_store_record()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        SetSessionReady(harness);
        var key = MatterFabricStore.PrefixFor(harness.InstanceId) + "thread-network";
        await harness.Storage.PutBytesAsync(key, System.Text.Encoding.UTF8.GetBytes("{bad json"));
        var status = Status(MatterThreadSources.Imported, []);
        await DeliverStatusAsync(harness, status);
        await ApplyStalenessAsync(harness, status);
        await harness.Plugin.ThreadNetworkReconcileTask.WaitAsync(TimeSpan.FromSeconds(5));
        harness.Adapter.ThreadNetworkRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_heartbeat_skips_staleness_work_while_the_network_gate_is_busy()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        var reads = 0;
        ((FakeObjectStorage)harness.Storage).OnExists = () => Interlocked.Increment(ref reads);
        var gate = (SemaphoreSlim)typeof(MatterPlugin).GetField("_threadNetworkGate",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(harness.Plugin)!;
        await gate.WaitAsync();
        try
        {
            await ApplyStalenessAsync(harness, Status(MatterThreadSources.None, []));
            reads.Should().Be(0);
        }
        finally { gate.Release(); }
    }

    private static MatterImportedThreadNetworkStore Store(MatterStateHarness harness) =>
        new(harness.InstanceId, harness.Storage, harness.Host.DataProtector, NullLogger.Instance);

    private static Task<MatterImportedThreadNetworkRead> ReadStoreAsync(MatterStateHarness harness) =>
        Store(harness).ReadAsync(CancellationToken.None);

    private static MatterThreadStatusEvent Status(string source, IReadOnlyList<MatterBorderRouter> routers) =>
        new(true, "Nest", null, DateTimeOffset.UtcNow)
        {
            Source = source,
            BorderRouters = routers,
        };

    private static MatterBorderRouter Router(string name, string pan) =>
        new("unrelated router instance", "AABBCCDDEEFF0011", pan) { NetworkName = name };

    private static Task DeliverStatusAsync(MatterStateHarness harness, MatterThreadStatusEvent status) =>
        harness.Plugin.IngestAdapterDataFrameAsync(MatterAdapterSessionFrames.DataKinds.ThreadStatus,
            System.Text.Json.JsonSerializer.Serialize(status, MatterAdapterSessionFrames.PayloadOptions));

    private static async Task SettleThreadNetworkAsync(MatterStateHarness harness)
    {
        if (harness.Plugin.LastFabricVerification is { } dispatch) await dispatch.WaitAsync(TimeSpan.FromSeconds(5));
        await harness.Plugin.ThreadNetworkReconcileTask.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static Task ApplyStalenessAsync(MatterStateHarness harness, MatterThreadStatusEvent status) =>
        (Task)typeof(MatterPlugin).GetMethod("UpdateImportedThreadNetworkStalenessAsync",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(harness.Plugin, [status, harness.Time!.GetUtcNow(), CancellationToken.None])!;

    private static Task<WorkloadSessionOwnership> ResolveOwnershipAsync(MatterStateHarness harness) =>
        (Task<WorkloadSessionOwnership>)typeof(MatterPlugin).GetMethod("ResolveSessionOwnershipAsync",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(harness.Plugin, [CancellationToken.None])!;

    private static Task<string> RenderStatusAsync(MatterStateHarness harness) =>
        (Task<string>)typeof(MatterPlugin).GetMethod("BuildStatusMarkdownAsync",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(harness.Plugin, [CancellationToken.None])!;

    private static void SetSessionReady(MatterStateHarness harness) =>
        typeof(MatterPlugin).GetField("_sessionReady", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .SetValue(harness.Plugin, true);

    private static void SetAdapterProcessId(MatterStateHarness harness, string processId)
    {
        var gate = (System.Threading.Lock)typeof(MatterPlugin).GetField("_adapterStartedGate",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(harness.Plugin)!;
        lock (gate)
            typeof(MatterPlugin).GetField("_lastAdapterProcessId",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .SetValue(harness.Plugin, processId);
    }
}
