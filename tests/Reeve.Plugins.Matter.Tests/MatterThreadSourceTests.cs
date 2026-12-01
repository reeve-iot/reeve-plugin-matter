using System.Reflection;
using System.Text.Json;
using AwesomeAssertions;
using NSubstitute;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterThreadSourceTests
{
    private const string MissingCapabilityMessage =
        "The 'storage' capability is not granted; grant it in the plugin's permissions and reload "
        + "(Matter needs it to persist fabric and node credentials).";

    private static MatterThreadStatusEvent Heartbeat(string? source, bool isOnline, string? error = null,
        string? networkName = null) =>
        new(isOnline, NetworkName: networkName, OtbrVersion: null, Timestamp: DateTimeOffset.UtcNow)
        { Source = source, Transport = source == MatterThreadSources.BorderRouter ? "rest" : null, Error = error };

    [Fact]
    public void An_invalid_dataset_shows_its_reason_once_in_the_status_view()
    {
        var lines = MatterThreadStatusView.MarkdownLines(
            Heartbeat(MatterThreadSources.Dataset, false, "dataset invalid: no network key"));

        string.Join("\n", lines).Split("no network key").Length.Should().Be(2);
    }

    [Fact]
    public void A_mesh_without_a_route_shows_the_prefix_and_the_readable_values_without_judging_them()
    {
        var status = Heartbeat(MatterThreadSources.None, false) with
        {
            RouteDiagnostic = new MatterRouteDiagnostic(
                [new MatterRouteInterface("net1", 1, 0, 0) { AcceptRaRtrPref = 1 }],
                [new MatterMeshRoute("0011223344556677", "home", "fd12:3456:789a:bcde:0000:0000:0000:0000/64", ["fe80::1"], false, "No route")]),
        };

        var text = string.Join("\n", MatterThreadStatusView.MarkdownLines(status));
        text.Should().Contain("Thread route to home:** no route (prefix fd12:3456:789a:bcde::/64)");
        text.Should().Contain("accept_ra=1").And.Contain("accept_ra_rt_info_max_plen=0")
            .And.Contain("accept_ra_rtr_pref=1").And.Contain("forwarding=0");
        text.Should().Contain("Route Information Option");
        text.Should().NotContain("accept RIO");
    }

    [Fact]
    public void A_routed_mesh_shows_its_prefix_and_no_settings()
    {
        var status = Heartbeat(MatterThreadSources.None, false) with
        {
            RouteDiagnostic = new MatterRouteDiagnostic(
                [new MatterRouteInterface("net1", 1, 0, 0)],
                [new MatterMeshRoute("0011223344556677", "home", "fd12::/64", [], true, "Route present")]),
        };

        var text = string.Join("\n", MatterThreadStatusView.MarkdownLines(status));
        text.Should().Contain("Thread route to home:** routed (prefix fd12::/64)");
        text.Should().NotContain("accept_ra");
    }

    [Fact]
    public void An_unknown_prefix_is_reported_without_a_no_route_claim_or_values()
    {
        var status = Heartbeat(MatterThreadSources.None, false) with
        {
            RouteDiagnostic = new MatterRouteDiagnostic(
                [new MatterRouteInterface("net1", 1, 1, 0)],
                [new MatterMeshRoute("0011223344556677", "home", "unknown", ["fe80::1"], null, "OMR prefix unknown")]),
        };

        var text = string.Join("\n", MatterThreadStatusView.MarkdownLines(status));
        text.Should().Contain("Thread route to home:** unknown (OMR prefix unknown; reachability cannot be confirmed)");
        text.Should().NotContain("no route");
        text.Should().NotContain("accept_ra");
    }

    [Theory]
    [InlineData("OMR prefix missing")]
    [InlineData("OMR prefix malformed")]
    public void Unknown_route_view_distinguishes_missing_and_malformed_omr(string reason)
    {
        var status = Heartbeat(MatterThreadSources.None, false) with
        {
            RouteDiagnostic = new MatterRouteDiagnostic([], [
                new MatterMeshRoute("0011223344556677", "home", "unknown", [], null, reason),
            ]),
        };
        string.Join("\n", MatterThreadStatusView.MarkdownLines(status)).Should().Contain(reason);
    }

    [Fact]
    public void A_mesh_without_a_route_says_when_no_interface_value_was_readable()
    {
        var status = Heartbeat(MatterThreadSources.None, false) with
        {
            RouteDiagnostic = new MatterRouteDiagnostic(
                [new MatterRouteInterface("net1", null, null, null)],
                [new MatterMeshRoute("0011223344556677", "home", "fd12::/64", [], false, "No route")]),
        };

        string.Join("\n", MatterThreadStatusView.MarkdownLines(status)).Should().Contain("No interface settings could be read");
    }

    [Fact]
    public void A_mesh_without_a_route_and_without_interfaces_makes_no_claim_about_settings()
    {
        var status = Heartbeat(MatterThreadSources.None, false) with
        {
            RouteDiagnostic = new MatterRouteDiagnostic(
                [], [new MatterMeshRoute("0011223344556677", "home", "fd12::/64", [], false, "No route")]),
        };

        var text = string.Join("\n", MatterThreadStatusView.MarkdownLines(status));
        text.Should().Contain("no route (prefix fd12::/64)");
        text.Should().NotContain("could be read").And.NotContain("accept_ra");
    }

    private static Task DeliverAsync(MatterStateHarness harness, MatterThreadStatusEvent evt) =>
        harness.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.ThreadStatus,
            JsonSerializer.Serialize(evt, MatterAdapterSessionFrames.PayloadOptions));

    private static (PluginHealthStatus Status, string? Message) Health(MatterStateHarness harness)
    {
        var report = harness.Plugin.GetHealth();
        return (report.Status, report.Message);
    }

    private static void SetHealth(MatterStateHarness harness, PluginHealthStatus status, string message)
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        typeof(MatterPlugin).GetField("_healthStatus", flags)!.SetValue(harness.Plugin, status);
        typeof(MatterPlugin).GetField("_healthMessage", flags)!.SetValue(harness.Plugin, message);
    }

    private static async Task<string> StatusMarkdownAsync(MatterStateHarness harness) =>
        (await harness.Plugin.BuildViewAsync("status", CancellationToken.None))!.Payload;

    private static bool NamesTheCertificateFix(string hint) =>
        hint.Contains("Tls__TrustedCaCertificates")
        && hint.Contains("restart the host", StringComparison.OrdinalIgnoreCase)
        && hint.Contains("redeploy the Matter adapter", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<string> AuditCodes(MatterStateHarness harness) =>
        harness.Host.AuditSink.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(IPluginAuditSink.WriteAsync))
            .Select(call => (string)call.GetArguments()[0]!);

    [Fact]
    public async Task No_Thread_source_is_healthy_and_says_how_to_configure_one()
    {
        var harness = MatterStateHarness.Create();
        SetHealth(harness, PluginHealthStatus.Degraded, "Matter adapter session ready; awaiting first adapter heartbeat.");

        await DeliverAsync(harness, Heartbeat(MatterThreadSources.None, isOnline: false));

        Health(harness).Status.Should().Be(PluginHealthStatus.Healthy);
        var markdown = await StatusMarkdownAsync(harness);
        markdown.Should().Contain("not configured").And.Contain("threadSource").And.Contain("threadBorderRouterUrl").And.Contain("threadDataset");
        markdown.Should().Contain("commission the device in your hub's own app and share it to Reeve.");
        var importAt = markdown.IndexOf(MatterSharingCodeActionFlow.FlowLabel, StringComparison.Ordinal);
        importAt.Should().BeGreaterThan(-1, "the import is the first remedy");
        importAt.Should().BeLessThan(markdown.IndexOf("threadSource", StringComparison.Ordinal));
        markdown.Should().NotContain("offline");
        AuditCodes(harness).Should().NotContain(code => code.StartsWith("matter.thread.border_router"));
    }

    [Fact]
    public async Task An_invalid_dataset_degrades_with_what_is_missing_and_audits_nothing()
    {
        var harness = MatterStateHarness.Create();
        await DeliverAsync(harness, Heartbeat(MatterThreadSources.Dataset, false, "dataset invalid: no network key"));

        Health(harness).Should().Be((PluginHealthStatus.Degraded, "Thread: dataset invalid: no network key."));
        AuditCodes(harness).Should().NotContain(code => code.StartsWith("matter.thread.border_router"));
    }

    [Fact]
    public async Task An_external_border_router_going_down_and_back_degrades_audits_both_ways_and_recovers()
    {
        var harness = MatterStateHarness.Create();
        await DeliverAsync(harness, Heartbeat(MatterThreadSources.BorderRouter, true, networkName: "Home"));
        await DeliverAsync(harness, Heartbeat(MatterThreadSources.BorderRouter, false, "border router unreachable"));

        Health(harness).Should().Be((PluginHealthStatus.Degraded, "Thread: border router unreachable."));
        (await StatusMarkdownAsync(harness)).Should().Contain("external border router via rest, offline — border router unreachable");

        await DeliverAsync(harness, Heartbeat(MatterThreadSources.BorderRouter, true, networkName: "Home"));

        Health(harness).Status.Should().Be(PluginHealthStatus.Healthy);
        AuditCodes(harness).Should().ContainInOrder(
            "matter.thread.border_router.online", "matter.thread.border_router.offline", "matter.thread.border_router.online");
    }

    [Fact]
    public async Task An_untrusted_certificate_raises_a_repair_issue_and_a_changed_reason_clears_it()
    {
        var harness = MatterStateHarness.Create();
        await DeliverAsync(harness, Heartbeat(MatterThreadSources.BorderRouter, false,
            "border router certificate not trusted") with { ErrorReason = "untrusted" });

        await harness.IssueRegistry.Received().RaiseIssueAsync(
            "matter_border_router_certificate_untrusted",
            Reeve.PluginAbstractions.Repairs.IssueSeverity.Error,
            "border router certificate not trusted",
            Arg.Is<string>(hint => NamesTheCertificateFix(hint)),
            Arg.Any<string?>(),
            Arg.Any<IReadOnlyDictionary<string, object?>?>(),
            Arg.Any<CancellationToken>());

        await DeliverAsync(harness, Heartbeat(MatterThreadSources.BorderRouter, false, "border router unreachable"));

        await harness.IssueRegistry.Received().ClearIssueAsync(
            "matter_border_router_certificate_untrusted", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task An_untrusted_certificate_on_the_reverse_proxy_transport_raises_and_clears_the_same_repair_issue()
    {
        var harness = MatterStateHarness.Create();
        await DeliverAsync(harness, Heartbeat(MatterThreadSources.BorderRouter, false,
            "border router certificate not trusted") with { Transport = "proxy", ErrorReason = "untrusted" });

        (await StatusMarkdownAsync(harness)).Should().Contain("external border router via proxy, offline — border router certificate not trusted");
        await harness.IssueRegistry.Received().RaiseIssueAsync(
            "matter_border_router_certificate_untrusted",
            Reeve.PluginAbstractions.Repairs.IssueSeverity.Error,
            "border router certificate not trusted",
            Arg.Is<string>(hint => NamesTheCertificateFix(hint)),
            Arg.Any<string?>(),
            Arg.Any<IReadOnlyDictionary<string, object?>?>(),
            Arg.Any<CancellationToken>());

        await DeliverAsync(harness, Heartbeat(MatterThreadSources.BorderRouter, false,
            "border router proxy did not accept the header (refused, or redirected to sign in)") with { Transport = "proxy" });

        await harness.IssueRegistry.Received().ClearIssueAsync(
            "matter_border_router_certificate_untrusted", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_host_key_that_is_not_the_pinned_one_raises_a_repair_issue_that_points_at_the_pin_and_not_at_the_ca_list()
    {
        var harness = MatterStateHarness.Create();
        await DeliverAsync(harness, Heartbeat(MatterThreadSources.BorderRouter, false,
            "border router host key does not match the pinned fingerprint") with { Transport = "ssh", ErrorReason = "untrusted" });

        (await StatusMarkdownAsync(harness)).Should().Contain("external border router via ssh, offline — border router host key does not match the pinned fingerprint");
        await harness.IssueRegistry.Received().RaiseIssueAsync(
            "matter_border_router_certificate_untrusted",
            Reeve.PluginAbstractions.Repairs.IssueSeverity.Error,
            "border router host key does not match the pinned fingerprint",
            Arg.Is<string>(hint => hint.Contains("threadBorderRouterSshHostKey") && !hint.Contains("TrustedCaCertificates")),
            Arg.Any<string?>(),
            Arg.Any<IReadOnlyDictionary<string, object?>?>(),
            Arg.Any<CancellationToken>());

        await DeliverAsync(harness, Heartbeat(MatterThreadSources.BorderRouter, false, "border router refused the SSH key") with { Transport = "ssh" });

        await harness.IssueRegistry.Received().ClearIssueAsync(
            "matter_border_router_certificate_untrusted", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task An_untrusted_ble_proxy_certificate_raises_and_clears_its_repair_issue()
    {
        var harness = MatterStateHarness.Create();
        var untrusted = new MatterBleProxyLinkStatusEvent(false, "untrusted", DateTimeOffset.UtcNow);
        await harness.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.BleProxyLinkStatus,
            JsonSerializer.Serialize(untrusted, MatterAdapterSessionFrames.PayloadOptions));

        await harness.IssueRegistry.Received().RaiseIssueAsync(
            "matter_ble_proxy_certificate_untrusted",
            Reeve.PluginAbstractions.Repairs.IssueSeverity.Error,
            "BLE proxy certificate not trusted",
            Arg.Is<string>(hint => NamesTheCertificateFix(hint)),
            Arg.Any<string?>(), Arg.Any<IReadOnlyDictionary<string, object?>?>(), Arg.Any<CancellationToken>());

        var connected = new MatterBleProxyLinkStatusEvent(true, null, DateTimeOffset.UtcNow);
        await harness.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.BleProxyLinkStatus,
            JsonSerializer.Serialize(connected, MatterAdapterSessionFrames.PayloadOptions));
        await harness.IssueRegistry.Received().ClearIssueAsync(
            "matter_ble_proxy_certificate_untrusted", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_refused_plain_ws_ble_proxy_raises_its_repair_issue_once_and_clears_it_on_connect()
    {
        var harness = MatterStateHarness.Create();
        var refused = new MatterBleProxyLinkStatusEvent(false, ErrorReasonCodes.PlainTransportRefused, DateTimeOffset.UtcNow);
        await DeliverBleAsync(harness, refused);
        await DeliverBleAsync(harness, refused);

        await harness.IssueRegistry.Received(1).RaiseIssueAsync(
            "matter_ble_proxy_plaintext_refused",
            Reeve.PluginAbstractions.Repairs.IssueSeverity.Error,
            Arg.Is<string>(message => message.Contains("ws://")),
            Arg.Is<string>(hint => hint.Contains("wss://") && hint.Contains("REEVE_BLE_PROXY_TLS_CERT")
                && hint.Contains("REEVE_BLE_PROXY_TLS_KEY") && hint.Contains("bleProxyTransport")
                && hint.Contains("REEVE_BLE_PROXY_TRANSPORT=plain") && !hint.Contains("bleProxyRequireTls")),
            Arg.Any<string?>(), Arg.Any<IReadOnlyDictionary<string, object?>?>(), Arg.Any<CancellationToken>());
        await harness.IssueRegistry.DidNotReceive().RaiseIssueAsync(
            "matter_ble_proxy_certificate_untrusted",
            Arg.Any<Reeve.PluginAbstractions.Repairs.IssueSeverity>(), Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string?>(), Arg.Any<IReadOnlyDictionary<string, object?>?>(), Arg.Any<CancellationToken>());

        await DeliverBleAsync(harness, new MatterBleProxyLinkStatusEvent(true, null, DateTimeOffset.UtcNow));

        await harness.IssueRegistry.Received(1).ClearIssueAsync(
            "matter_ble_proxy_plaintext_refused", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task An_untrusted_ble_proxy_certificate_never_raises_the_plain_ws_issue()
    {
        var harness = MatterStateHarness.Create();
        await DeliverBleAsync(harness, new MatterBleProxyLinkStatusEvent(false, ErrorReasonCodes.CertificateUntrusted, DateTimeOffset.UtcNow));

        await harness.IssueRegistry.DidNotReceive().RaiseIssueAsync(
            "matter_ble_proxy_plaintext_refused",
            Arg.Any<Reeve.PluginAbstractions.Repairs.IssueSeverity>(), Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string?>(), Arg.Any<IReadOnlyDictionary<string, object?>?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Recovering_Thread_never_clears_a_degradation_something_else_raised()
    {
        var harness = MatterStateHarness.Create();
        await DeliverAsync(harness, Heartbeat(MatterThreadSources.Dataset, true, networkName: "Home"));
        SetHealth(harness, PluginHealthStatus.Degraded, MissingCapabilityMessage);

        await DeliverAsync(harness, Heartbeat(MatterThreadSources.Dataset, true, networkName: "Home"));

        Health(harness).Should().Be((PluginHealthStatus.Degraded, MissingCapabilityMessage));
    }

    [Fact]
    public async Task A_heartbeat_without_a_source_is_dropped_and_changes_nothing()
    {
        var harness = MatterStateHarness.Create();
        await DeliverAsync(harness, Heartbeat(MatterThreadSources.Dataset, isOnline: true));

        await DeliverAsync(harness, Heartbeat(source: null, isOnline: false));

        harness.Plugin.LastThreadStatus.Should().NotBeNull();
        harness.Plugin.LastThreadStatus!.Source.Should().Be(MatterThreadSources.Dataset);
        Health(harness).Status.Should().NotBe(PluginHealthStatus.Degraded);
        (await StatusMarkdownAsync(harness)).Should().NotContain("source ''");
    }

    [Fact]
    public async Task A_heartbeat_without_a_source_never_makes_a_source_look_unconfigured()
    {
        var harness = MatterStateHarness.Create();

        await DeliverAsync(harness, Heartbeat(source: null, isOnline: false));

        harness.Plugin.LastThreadStatus.Should().BeNull();
    }

    [Fact]
    public async Task A_source_this_plugin_does_not_know_is_shown_but_does_not_degrade()
    {
        var harness = MatterStateHarness.Create();
        await DeliverAsync(harness, Heartbeat("matter-hub", isOnline: false, "whatever"));

        Health(harness).Status.Should().NotBe(PluginHealthStatus.Degraded);
        (await StatusMarkdownAsync(harness)).Should().Contain("matter-hub");
    }

    [Fact]
    public async Task Diagnostics_name_the_source_and_keep_border_router_status_meaningful()
    {
        var harness = MatterStateHarness.Create();
        await DeliverAsync(harness, Heartbeat(MatterThreadSources.Dataset, true, networkName: "Home"));

        var data = await harness.Plugin.CollectAsync(CancellationToken.None);

        data["threadSource"].Should().Be("dataset");
        data["threadBorderRouterStatus"].Should().Be("none");
        data["networkName"].Should().Be("Home");
    }

    [Fact]
    public async Task Repeated_identical_untrusted_heartbeats_raise_the_issue_exactly_once()
    {
        var harness = MatterStateHarness.Create();

        await DeliverAsync(harness, Heartbeat(MatterThreadSources.BorderRouter, false,
            "border router certificate not trusted") with { ErrorReason = "untrusted" });

        var calls1 = harness.IssueRegistry.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(Reeve.PluginAbstractions.Repairs.IPluginIssueRegistry.RaiseIssueAsync))
            .Count();
        calls1.Should().Be(1);

        await DeliverAsync(harness, Heartbeat(MatterThreadSources.BorderRouter, false,
            "border router certificate not trusted") with { ErrorReason = "untrusted" });

        var calls2 = harness.IssueRegistry.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(Reeve.PluginAbstractions.Repairs.IPluginIssueRegistry.RaiseIssueAsync))
            .Count();
        calls2.Should().Be(1, "latch should prevent re-raising");
    }

    [Fact]
    public async Task Untrusted_to_healthy_state_clears_the_issue_exactly_once()
    {
        var harness = MatterStateHarness.Create();

        await DeliverAsync(harness, Heartbeat(MatterThreadSources.BorderRouter, false,
            "border router certificate not trusted") with { ErrorReason = "untrusted" });

        var clearCalls1 = harness.IssueRegistry.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(Reeve.PluginAbstractions.Repairs.IPluginIssueRegistry.ClearIssueAsync)
                && c.GetArguments()[0] as string == "matter_border_router_certificate_untrusted")
            .Count();
        clearCalls1.Should().Be(0);

        await DeliverAsync(harness, Heartbeat(MatterThreadSources.BorderRouter, true, networkName: "Home"));

        var clearCalls2 = harness.IssueRegistry.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(Reeve.PluginAbstractions.Repairs.IPluginIssueRegistry.ClearIssueAsync)
                && c.GetArguments()[0] as string == "matter_border_router_certificate_untrusted")
            .Count();
        clearCalls2.Should().Be(1, "latch should clear once on state change");

        await DeliverAsync(harness, Heartbeat(MatterThreadSources.BorderRouter, true, networkName: "Home"));

        var clearCalls3 = harness.IssueRegistry.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(Reeve.PluginAbstractions.Repairs.IPluginIssueRegistry.ClearIssueAsync)
                && c.GetArguments()[0] as string == "matter_border_router_certificate_untrusted")
            .Count();
        clearCalls3.Should().Be(1, "latch should not re-clear");
    }

    [Fact]
    public async Task Identical_ble_proxy_statuses_raise_exactly_once_and_clear_exactly_once()
    {
        var harness = MatterStateHarness.Create();
        var untrusted = new MatterBleProxyLinkStatusEvent(false, "untrusted", DateTimeOffset.UtcNow);

        await harness.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.BleProxyLinkStatus,
            JsonSerializer.Serialize(untrusted, MatterAdapterSessionFrames.PayloadOptions));

        var raiseCalls1 = harness.IssueRegistry.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(Reeve.PluginAbstractions.Repairs.IPluginIssueRegistry.RaiseIssueAsync))
            .Count();
        raiseCalls1.Should().Be(1);

        await harness.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.BleProxyLinkStatus,
            JsonSerializer.Serialize(untrusted, MatterAdapterSessionFrames.PayloadOptions));

        var raiseCalls2 = harness.IssueRegistry.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(Reeve.PluginAbstractions.Repairs.IPluginIssueRegistry.RaiseIssueAsync))
            .Count();
        raiseCalls2.Should().Be(1, "latch should prevent re-raising");

        var connected = new MatterBleProxyLinkStatusEvent(true, null, DateTimeOffset.UtcNow);
        await harness.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.BleProxyLinkStatus,
            JsonSerializer.Serialize(connected, MatterAdapterSessionFrames.PayloadOptions));

        var clearCalls1 = harness.IssueRegistry.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(Reeve.PluginAbstractions.Repairs.IPluginIssueRegistry.ClearIssueAsync)
                && c.GetArguments()[0] as string == "matter_ble_proxy_certificate_untrusted")
            .Count();
        clearCalls1.Should().Be(1, "latch should clear once on state change");

        await harness.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.BleProxyLinkStatus,
            JsonSerializer.Serialize(connected, MatterAdapterSessionFrames.PayloadOptions));

        var clearCalls2 = harness.IssueRegistry.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(Reeve.PluginAbstractions.Repairs.IPluginIssueRegistry.ClearIssueAsync)
                && c.GetArguments()[0] as string == "matter_ble_proxy_certificate_untrusted")
            .Count();
        clearCalls2.Should().Be(1, "latch should not re-clear");
    }

    [Fact]
    public async Task A_failed_registry_raise_retries_without_losing_health_or_audit()
    {
        var harness = MatterStateHarness.Create();
        harness.IssueRegistry.RaiseIssueAsync(
            Arg.Any<string>(), Arg.Any<Reeve.PluginAbstractions.Repairs.IssueSeverity>(),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(),
            Arg.Any<IReadOnlyDictionary<string, object?>?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<bool>(new InvalidOperationException("registry error")));

        await DeliverAsync(harness, Heartbeat(MatterThreadSources.BorderRouter, true, networkName: "Home"));
        await DeliverAsync(harness, Heartbeat(MatterThreadSources.BorderRouter, false,
            "border router certificate not trusted") with { ErrorReason = "untrusted" });

        harness.IssueRegistry.RaiseIssueAsync(
            Arg.Any<string>(), Arg.Any<Reeve.PluginAbstractions.Repairs.IssueSeverity>(),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(),
            Arg.Any<IReadOnlyDictionary<string, object?>?>(), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);
        await DeliverAsync(harness, Heartbeat(MatterThreadSources.BorderRouter, false,
            "border router certificate not trusted") with { ErrorReason = "untrusted" });

        Health(harness).Status.Should().Be(PluginHealthStatus.Degraded);
        await harness.IssueRegistry.Received(2).RaiseIssueAsync(
            "matter_border_router_certificate_untrusted", Arg.Any<Reeve.PluginAbstractions.Repairs.IssueSeverity>(),
            Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(),
            Arg.Any<IReadOnlyDictionary<string, object?>?>(), Arg.Any<CancellationToken>());
        AuditCodes(harness).Should().Contain("matter.thread.border_router.offline");
    }

    [Fact]
    public async Task A_session_rebind_clears_an_open_certificate_issue_the_next_healthy_Thread_status_finds()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        await DeliverAsync(harness, Heartbeat(MatterThreadSources.BorderRouter, false, "certificate not trusted")
            with { ErrorReason = "untrusted" });
        await DeliverAsync(harness, Heartbeat(MatterThreadSources.BorderRouter, true, networkName: "Home"));

        await harness.Plugin.StopAsync(CancellationToken.None);
        await harness.Plugin.StartAsync(CancellationToken.None, new NoSessionSender());
        harness.IssueRegistry.ClearReceivedCalls();

        await DeliverAsync(harness, Heartbeat(MatterThreadSources.BorderRouter, true, networkName: "Home"));

        await harness.IssueRegistry.Received(1).ClearIssueAsync(
            "matter_border_router_certificate_untrusted", Arg.Any<CancellationToken>());
        await harness.Plugin.DisposeAsync();
    }

    [Fact]
    public async Task A_deferred_reconnect_reapplies_an_open_certificate_issue_before_the_reemit_runs()
    {
        var harness = MatterStateHarness.Create();
        var untrusted = Heartbeat(MatterThreadSources.BorderRouter, false, "certificate not trusted")
            with { ErrorReason = "untrusted" };
        await DeliverAsync(harness, untrusted);
        harness.IssueRegistry.ClearReceivedCalls();

        MatterPluginTestSeam.MarkReEmitInFlight(harness.Plugin);
        MatterPluginTestSeam.SimulatePollCommandPlaneDown(harness.Plugin);
        MatterPluginTestSeam.SimulatePollCommandPlaneReachable(harness.Plugin);

        await DeliverAsync(harness, untrusted);

        await harness.IssueRegistry.Received(1).RaiseIssueAsync(
            "matter_border_router_certificate_untrusted",
            Reeve.PluginAbstractions.Repairs.IssueSeverity.Error,
            "certificate not trusted",
            Arg.Any<string>(), Arg.Any<string?>(),
            Arg.Any<IReadOnlyDictionary<string, object?>?>(), Arg.Any<CancellationToken>());
        await harness.Plugin.DisposeAsync();
    }

    [Fact]
    public async Task A_session_rebind_clears_an_open_certificate_issue_the_next_connected_BLE_proxy_status_finds()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        await DeliverBleAsync(harness, new MatterBleProxyLinkStatusEvent(false, "untrusted", DateTimeOffset.UtcNow));
        await DeliverBleAsync(harness, new MatterBleProxyLinkStatusEvent(true, null, DateTimeOffset.UtcNow));

        await harness.Plugin.StopAsync(CancellationToken.None);
        await harness.Plugin.StartAsync(CancellationToken.None, new NoSessionSender());
        harness.IssueRegistry.ClearReceivedCalls();

        await DeliverBleAsync(harness, new MatterBleProxyLinkStatusEvent(true, null, DateTimeOffset.UtcNow));

        await harness.IssueRegistry.Received(1).ClearIssueAsync(
            "matter_ble_proxy_certificate_untrusted", Arg.Any<CancellationToken>());
        await harness.Plugin.DisposeAsync();
    }

    [Fact]
    public async Task A_new_adapter_process_makes_the_next_healthy_Thread_status_clear_an_open_certificate_issue()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        await harness.Plugin.StopAsync(CancellationToken.None);
        await harness.Plugin.StartAsync(CancellationToken.None, new NoSessionSender());
        await DeliverAsync(harness, Heartbeat(MatterThreadSources.BorderRouter, true, networkName: "Home"));
        await harness.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.AdapterStarted,
            JsonSerializer.Serialize(
                new MatterAdapterStartedEvent("process-new", "1.0.0", DateTimeOffset.UtcNow),
                MatterAdapterSessionFrames.PayloadOptions));
        harness.IssueRegistry.ClearReceivedCalls();

        await DeliverAsync(harness, Heartbeat(MatterThreadSources.BorderRouter, true, networkName: "Home"));

        await harness.IssueRegistry.Received(1).ClearIssueAsync(
            "matter_border_router_certificate_untrusted", Arg.Any<CancellationToken>());
        await harness.Plugin.DisposeAsync();
    }

    private static Task DeliverBleAsync(MatterStateHarness harness, MatterBleProxyLinkStatusEvent evt) =>
        harness.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.BleProxyLinkStatus,
            JsonSerializer.Serialize(evt, MatterAdapterSessionFrames.PayloadOptions));

    private sealed class NoSessionSender : IWorkloadCommandSender
    {
        public ValueTask<WorkloadSessionOwnership> GetSessionOwnershipAsync(string workloadId, CancellationToken ct = default)
            => ValueTask.FromResult(WorkloadSessionOwnership.Local);

        public ValueTask<WorkloadCommandDispatch> SendAdapterCommandAsync(
            string workloadId, Reeve.Adapters.Protocol.AdapterCommand command, CancellationToken ct = default)
            => ValueTask.FromResult(new WorkloadCommandDispatch(WorkloadCommandDispatchOutcome.NoSession, 0, 0, 0));

        public Task<WorkloadCommandAwaitResult> SendAdapterCommandAndAwaitAsync(
            string workloadId, Reeve.Adapters.Protocol.AdapterCommand command, TimeSpan timeout, CancellationToken ct = default)
            => Task.FromResult(new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.Timeout, null!));
    }
}
