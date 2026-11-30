using System.Globalization;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Reeve.Adapters.Protocol;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Onboarding;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterOnboardingProviderTests
{
    private const string TestIp = "192.0.2.10";
    private const int TestPort = 5540;
    private const string TestPasscode = "20202021";

    [Fact]
    public void OnboardingKind_IsMatter()
    {
        var provider = (IDeviceOnboardingProvider)BuildPlugin();
        provider.OnboardingKind.Should().Be("matter");
    }

    [Fact]
    public void DisplayName_IsNonEmpty()
    {
        var provider = (IDeviceOnboardingProvider)BuildPlugin();
        provider.DisplayName.Should().NotBeNullOrWhiteSpace();
    }

    private const string TestDatasetTlv = "0e080000000000010000000300001235060004001fffe0";
    private const string TestBorderAgentId = "3aa9a6b8c1d2e3f40506070809101112";

    [Fact]
    public async Task GetContextAsync_SendsExactlyOneGetThreadDatasetCommand_WithMatchingCorrelationId()
    {
        var plugin = BuildPlugin();
        var provider = (IDeviceOnboardingProvider)plugin;

        var commands = new List<AdapterCommand>();
        InjectDatasetResponder(plugin, commands, success: true, tlv: TestDatasetTlv, borderAgentId: TestBorderAgentId);

        await provider.GetContextAsync(CancellationToken.None);

        commands.Should().ContainSingle("GetContextAsync issues exactly one adapter op — the TBR dataset read");
        var command = commands[0];
        command.CommandKind.Should().Be(MatterAdapterSessionFrames.CommandKinds.GetThreadDataset);
        command.CommandKind.Should().Be("matter.thread.get-dataset");
        var req = MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterGetThreadDatasetRequest);
        req.Should().NotBeNull();
        req!.CorrelationId.Should().Be(command.CorrelationId,
            "the request record's CorrelationId must match the AdapterCommand's so the await resolves");
    }

    [Fact]
    public async Task GetContextAsync_OnSuccess_MapsToThreadContext_WithTlvAndBorderAgentId()
    {
        var plugin = BuildPlugin();
        var provider = (IDeviceOnboardingProvider)plugin;

        var commands = new List<AdapterCommand>();
        InjectDatasetResponder(plugin, commands, success: true, tlv: TestDatasetTlv, borderAgentId: TestBorderAgentId);

        var context = await provider.GetContextAsync(CancellationToken.None);

        context.Should().NotBeNull();
        context.Thread.Should().NotBeNull("a successful TBR read must populate the Thread onboarding context");
        context.Thread!.OperationalDatasetTlv.Should().Be(TestDatasetTlv, "the phone needs the dataset TLV verbatim");
        context.Thread.BorderAgentId.Should().Be(TestBorderAgentId);
    }

    [Fact]
    public async Task GetContextAsync_OnSuccess_ContextToString_RedactsTheSecretTlv()
    {
        var plugin = BuildPlugin();
        var provider = (IDeviceOnboardingProvider)plugin;

        var commands = new List<AdapterCommand>();
        InjectDatasetResponder(plugin, commands, success: true, tlv: TestDatasetTlv, borderAgentId: TestBorderAgentId);

        var context = await provider.GetContextAsync(CancellationToken.None);

        context.ToString().Should().NotContain(TestDatasetTlv);
        context.Thread!.ToString().Should().NotContain(TestDatasetTlv);
        context.Thread.ToString().Should().Contain("REDACTED");
        context.Thread.ToString().Should().Contain(TestBorderAgentId);
    }

    [Fact]
    public async Task GetContextAsync_WhenTbrReportsNotReady_ReturnsEmptyContext()
    {
        var plugin = BuildPlugin();
        var provider = (IDeviceOnboardingProvider)plugin;

        var commands = new List<AdapterCommand>();
        InjectDatasetResponder(plugin, commands, success: false, tlv: null, borderAgentId: null);

        var context = await provider.GetContextAsync(CancellationToken.None);

        commands.Should().ContainSingle("the op WAS issued");
        context.Should().NotBeNull();
        context.Thread.Should().BeNull("a completed-but-not-ready TBR read degrades to an empty context (Wi-Fi still works)");
    }

    [Fact]
    public async Task GetContextAsync_WhenSuccessButBlankTlv_ReturnsEmptyContext()
    {
        var plugin = BuildPlugin();
        var provider = (IDeviceOnboardingProvider)plugin;

        var commands = new List<AdapterCommand>();
        InjectDatasetResponder(plugin, commands, success: true, tlv: "   ", borderAgentId: TestBorderAgentId);

        var context = await provider.GetContextAsync(CancellationToken.None);

        context.Thread.Should().BeNull("a blank dataset TLV must not be surfaced as a Thread context");
    }

    [Fact]
    public async Task GetContextAsync_WhenAdapterNotConnected_ReturnsEmptyContext_NotThrows()
    {
        var provider = (IDeviceOnboardingProvider)BuildPlugin();

        var context = await provider.GetContextAsync(CancellationToken.None);

        context.Should().NotBeNull();
        context.Thread.Should().BeNull("a down adapter/TBR must degrade to an empty context, never throw");
    }

    [Fact]
    public async Task GetContextAsync_WhenAdapterTimesOut_ReturnsEmptyContext_NotThrows()
    {
        var plugin = BuildPlugin();
        var provider = (IDeviceOnboardingProvider)plugin;

        var commands = new List<AdapterCommand>();
        MatterPluginTestSeam.InjectCommandSender(
            plugin, new FixedOutcomeCommandSender(WorkloadCommandAwaitOutcome.Timeout, commands));

        var context = await provider.GetContextAsync(CancellationToken.None);

        commands.Should().ContainSingle("the dataset read WAS dispatched before the transient fault");
        context.Thread.Should().BeNull("a TBR read timeout must degrade to an empty context, never throw");
    }

    [Fact]
    public async Task GetContextAsync_WhenAdapterSendFails_ReturnsEmptyContext_NotThrows()
    {
        var plugin = BuildPlugin();
        var provider = (IDeviceOnboardingProvider)plugin;

        var commands = new List<AdapterCommand>();
        MatterPluginTestSeam.InjectCommandSender(
            plugin, new FixedOutcomeCommandSender(WorkloadCommandAwaitOutcome.SendFailed, commands));

        var context = await provider.GetContextAsync(CancellationToken.None);

        context.Thread.Should().BeNull("a send failure (MatterCommandFailedException) must degrade to empty, never throw");
    }

    [Fact]
    public async Task GetContextAsync_PreCancelledToken_Throws()
    {
        var provider = (IDeviceOnboardingProvider)BuildPlugin();
        var cancelled = new CancellationToken(canceled: true);

        var act = () => provider.GetContextAsync(cancelled);

        await act.Should().ThrowAsync<OperationCanceledException>(
            "GetContextAsync must honour a pre-cancelled token");
    }

    [Fact]
    public async Task CompleteOnboardingAsync_SendsExactlyOneByAddressCommand_WithGivenAddressAndPasscode_AndReturnsCommissioned()
    {
        var plugin = BuildPlugin();
        var provider = (IDeviceOnboardingProvider)plugin;

        var commands = new List<AdapterCommand>();
        InjectResponder(plugin, commands, success: true, nodeId: 0x1234UL);

        var result = await provider.CompleteOnboardingAsync(
            BuildOnboardingResult(TestIp, TestPort, TestPasscode),
            new OnboardingContext(),
            CancellationToken.None);

        var command = commands.Should().ContainSingle(
            c => c.CommandKind == MatterAdapterSessionFrames.CommandKinds.CommissionByAddress,
            "the provider issues exactly one on-network by-address commission op").Subject;
        command.CommandKind.Should().Be("matter.commission.by-address");

        var req = MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterCommissionByAddressRequest);
        req.Should().NotBeNull("the payload must deserialise to the by-address request record");
        req!.IpAddress.Should().Be(TestIp);
        req.Port.Should().Be(TestPort);
        req.Passcode.Should().Be(uint.Parse(TestPasscode, CultureInfo.InvariantCulture),
            "the numeric setup PIN must ride the request payload for the adapter's PASE handshake");
        req.TimeoutSeconds.Should().BeNull("an absent deadline is what makes the adapter apply its own default, the budget WireAgreementTests orders the await against");

        result.NodeId.Should().Be("4660", "0x1234 renders as decimal 4660 (invariant culture)");
        result.Status.Should().Be(CommissionStatus.Commissioned);
    }

    [Fact]
    public async Task CompleteOnboardingAsync_OnSuccessfulCommission_EnrollsNode_PersistsToFabricStore_AndEmitsDiscovery()
    {
        const ulong nodeId = 0x1234UL;

        var harness = MatterStateHarness.Create();
        var plugin = harness.Plugin;
        var provider = (IDeviceOnboardingProvider)plugin;

        harness.Adapter.SetCluster(MatterClusterMapper.ClusterBasicInformation,
            """{"2":4660,"4":22136,"18":"MATTER-UNIQUE-ONBOARD-1"}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":21,"1":1}],"1":[69,29]}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterBooleanState, """{"0": true}""");

        var commands = new List<AdapterCommand>();
        MatterPluginTestSeam.InjectAutoResponder(plugin, command =>
        {
            commands.Add(command);
            if (command.CommandKind == MatterAdapterSessionFrames.CommandKinds.CommissionByAddress)
            {
                return TestWire.Serialize(new MatterCommissionByAddressResponse(
                    command.CorrelationId, Success: true, NodeId: nodeId,
                    VendorId: 0, ProductId: 0, DeviceTypeId: 0));
            }
            return harness.Adapter.Handle(command);
        });

        var result = await provider.CompleteOnboardingAsync(
            BuildOnboardingResult(TestIp, TestPort, TestPasscode),
            new OnboardingContext(),
            CancellationToken.None);

        result.Status.Should().Be(CommissionStatus.Commissioned);
        result.NodeId.Should().Be("4660");

        var stored = await plugin.FabricStore.GetNodesAsync();
        stored.Should().ContainSingle(n => n.NodeId == nodeId,
            "a successful by-address commission must ENROLL the node into the fabric store");

        (await plugin.FabricStore.GetFabricAsync()).Should().NotBeNull(
            "a node must not exist on a fabric the plugin has no record of");
        await harness.Host.AuditSink.Received(1).WriteAsync("matter.fabric.created", "MatterFabric",
            Arg.Any<Guid?>(), Arg.Any<Guid?>(), Arg.Any<object?>(), Arg.Any<CancellationToken>());

        await harness.Host.AuditSink.Received(1).WriteAsync("matter.commissioning.succeeded", "MatterNode",
            Arg.Any<Guid?>(), Arg.Any<Guid?>(), Arg.Any<object?>(), Arg.Any<CancellationToken>());

        harness.Sink.Discovered.Should().NotBeEmpty(
            "enrollment must emit device discovery immediately, while the node is awake; device-sync alone " +
            "does not enroll onboarded or sleepy nodes");

        commands.Should().ContainSingle(
            c => c.CommandKind == MatterAdapterSessionFrames.CommandKinds.CommissionByAddress,
            "the provider issues exactly one on-network by-address commission op");
    }

    [Fact]
    public async Task CompleteOnboardingAsync_WhenTheFabricAudit_Fails_StillEnrollsTheNode()
    {
        const ulong nodeId = 0x1234UL;
        var harness = MatterStateHarness.Create();
        harness.Host.AuditSink.WriteAsync("matter.fabric.created", Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<Guid?>(),
            Arg.Any<object?>(), Arg.Any<CancellationToken>()).Returns(_ => Task.FromException(new InvalidOperationException("audit down")));
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterBasicInformation, """{"2":4660,"4":22136,"18":"MATTER-UNIQUE-ONBOARD-2"}""");
        MatterPluginTestSeam.InjectAutoResponder(harness.Plugin, command =>
            command.CommandKind == MatterAdapterSessionFrames.CommandKinds.CommissionByAddress
                ? TestWire.Serialize(new MatterCommissionByAddressResponse(
                    command.CorrelationId, Success: true, NodeId: nodeId, VendorId: 0, ProductId: 0, DeviceTypeId: 0))
                : harness.Adapter.Handle(command));

        await ((IDeviceOnboardingProvider)harness.Plugin).CompleteOnboardingAsync(
            BuildOnboardingResult(TestIp, TestPort, TestPasscode), new OnboardingContext(), CancellationToken.None);

        (await harness.Plugin.FabricStore.GetNodesAsync()).Should().ContainSingle(n => n.NodeId == nodeId);
    }

    [Fact]
    public async Task CompleteOnboardingAsync_WhenTheNodeRecordCannotBeSaved_ReportsFailedNamingTheNode_AndAuditsIt()
    {
        const ulong nodeId = 0x1234UL;
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterBasicInformation, """{"2":4660,"4":22136,"18":"MATTER-UNIQUE-ONBOARD-3"}""");
        MatterPluginTestSeam.InjectAutoResponder(harness.Plugin, command =>
            command.CommandKind == MatterAdapterSessionFrames.CommandKinds.CommissionByAddress
                ? TestWire.Serialize(new MatterCommissionByAddressResponse(
                    command.CorrelationId, Success: true, NodeId: nodeId, VendorId: 0, ProductId: 0, DeviceTypeId: 0))
                : harness.Adapter.Handle(command));
        ((FakeObjectStorage)harness.Storage).FailWrites = true;

        var result = await ((IDeviceOnboardingProvider)harness.Plugin).CompleteOnboardingAsync(
            BuildOnboardingResult(TestIp, TestPort, TestPasscode), new OnboardingContext(), CancellationToken.None);

        result.Status.Should().Be(CommissionStatus.Failed, "a device Reeve did not record is not onboarded");
        result.NodeId.Should().Be("4660", "the device holds the fabric, so the node is named");
        harness.Sink.Discovered.Should().BeEmpty();
        await harness.Host.AuditSink.Received(1).WriteAsync("matter.commissioning.failed", Arg.Any<string>(),
            Arg.Any<Guid?>(), Arg.Any<Guid?>(), Arg.Any<object?>(), Arg.Any<CancellationToken>());
        await harness.Host.AuditSink.DidNotReceive().WriteAsync("matter.commissioning.succeeded", Arg.Any<string>(),
            Arg.Any<Guid?>(), Arg.Any<Guid?>(), Arg.Any<object?>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("192.0.2.5", 5540)]
    [InlineData("203.0.113.7", 1)]
    [InlineData("fe80::1", 65535)]
    public async Task CompleteOnboardingAsync_ForwardsOperatorSuppliedAddressVerbatim_WithNoPluginSideGuard(
        string ip, int port)
    {
        var plugin = BuildPlugin();
        var provider = (IDeviceOnboardingProvider)plugin;

        var commands = new List<AdapterCommand>();
        InjectResponder(plugin, commands, success: true, nodeId: 0x1234UL);

        var result = await provider.CompleteOnboardingAsync(
            BuildOnboardingResult(ip, port, TestPasscode),
            new OnboardingContext(),
            CancellationToken.None);

        var command = commands.Should().ContainSingle(
            c => c.CommandKind == MatterAdapterSessionFrames.CommandKinds.CommissionByAddress,
            "the plugin issues the by-address op with no pre-dispatch address guard (validation happens upstream)").Subject;
        var req = MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterCommissionByAddressRequest);
        req.Should().NotBeNull();
        req!.IpAddress.Should().Be(ip, "the operator-supplied address must be forwarded verbatim (no plugin-side rewrite)");
        req.Port.Should().Be(port, "the operator-supplied port must be forwarded verbatim (no plugin-side rewrite)");
        result.Status.Should().Be(CommissionStatus.Commissioned);
    }

    [Fact]
    public async Task CompleteOnboardingAsync_WhenAdapterReportsUnsuccessful_ReturnsFailed()
    {
        var plugin = BuildPlugin();
        var provider = (IDeviceOnboardingProvider)plugin;

        var commands = new List<AdapterCommand>();
        InjectResponder(plugin, commands, success: false, nodeId: 0UL);

        var result = await provider.CompleteOnboardingAsync(
            BuildOnboardingResult(TestIp, TestPort, TestPasscode),
            new OnboardingContext(),
            CancellationToken.None);

        commands.Should().ContainSingle("a completed-but-unsuccessful commission still issues exactly one op");
        result.Status.Should().Be(CommissionStatus.Failed,
            "a completed-but-unsuccessful commission maps to Failed (not a thrown/retryable error)");

        result.NodeId.Should().BeEmpty(
            "NodeId is zero on failure, and zero is the absence of a node — naming it makes the backend believe the "
            + "device joined the fabric");
    }

    [Fact]
    public async Task CompleteOnboardingAsync_WhenAdapterFailsButNamesANode_StillReportsThatNode()
    {
        var plugin = BuildPlugin();
        var provider = (IDeviceOnboardingProvider)plugin;

        var commands = new List<AdapterCommand>();
        InjectResponder(plugin, commands, success: false, nodeId: 1311768467294899326UL);

        var result = await provider.CompleteOnboardingAsync(
            BuildOnboardingResult(TestIp, TestPort, TestPasscode),
            new OnboardingContext(),
            CancellationToken.None);

        result.Status.Should().Be(CommissionStatus.Failed);
        result.NodeId.Should().Be("1311768467294899326",
            "a node that reached the fabric must be named even on a failed result — it is the fabric discriminator");
    }

    [Fact]
    public async Task CompleteOnboardingAsync_NonNumericPasscode_ReturnsFailed_WithoutDispatchingAnyCommand()
    {
        var plugin = BuildPlugin();
        var provider = (IDeviceOnboardingProvider)plugin;

        var commands = new List<AdapterCommand>();
        InjectResponder(plugin, commands, success: true, nodeId: 0x1234UL);

        var result = await provider.CompleteOnboardingAsync(
            BuildOnboardingResult(TestIp, TestPort, "not-a-number"),
            new OnboardingContext(),
            CancellationToken.None);

        commands.Should().BeEmpty("an unparseable passcode must fail BEFORE any adapter dispatch");
        result.Status.Should().Be(CommissionStatus.Failed);
        result.NodeId.Should().BeEmpty();
        result.FabricId.Should().BeEmpty();
    }

    [Fact]
    public async Task CompleteOnboardingAsync_WhenAdapterDoesNotRespond_PropagatesTimeout_NotFailed()
    {
        var plugin = BuildPlugin();
        var provider = (IDeviceOnboardingProvider)plugin;

        var commands = new List<AdapterCommand>();
        MatterPluginTestSeam.InjectCommandSender(
            plugin, new FixedOutcomeCommandSender(WorkloadCommandAwaitOutcome.Timeout, commands));

        var act = async () => await provider.CompleteOnboardingAsync(
            BuildOnboardingResult(TestIp, TestPort, TestPasscode),
            new OnboardingContext(),
            CancellationToken.None);

        await act.Should().ThrowAsync<TimeoutException>(
            "an adapter that never responds is a TRANSIENT fault — CompleteOnboardingAsync must let the " +
            "TimeoutException PROPAGATE (so the backend retries), NOT swallow it into a terminal Failed CommissionResult");
        commands.Should().ContainSingle(
            "the by-address commission op WAS dispatched (valid passcode) before the transient fault propagated");
        commands[0].CommandKind.Should().Be(MatterAdapterSessionFrames.CommandKinds.CommissionByAddress);
    }

    [Fact]
    public async Task CompleteOnboardingAsync_WhenAdapterSessionNotConnected_PropagatesNotConnected_NotFailed()
    {
        var plugin = BuildPlugin();
        var provider = (IDeviceOnboardingProvider)plugin;

        var commands = new List<AdapterCommand>();
        MatterPluginTestSeam.InjectCommandSender(
            plugin, new FixedOutcomeCommandSender(WorkloadCommandAwaitOutcome.NoSession, commands));

        var act = async () => await provider.CompleteOnboardingAsync(
            BuildOnboardingResult(TestIp, TestPort, TestPasscode),
            new OnboardingContext(),
            CancellationToken.None);

        await act.Should().ThrowAsync<MatterAdapterNotConnectedException>(
            "no live gateway session is a TRANSIENT fault — CompleteOnboardingAsync must let the " +
            "MatterAdapterNotConnectedException PROPAGATE (retryable), NOT swallow it into a terminal Failed CommissionResult");
        commands.Should().ContainSingle(
            "the by-address commission op WAS dispatched (valid passcode) before the transient fault propagated");
    }

    [Fact]
    public async Task CompleteOnboardingAsync_WhenAdapterSendFails_PropagatesCommandFailed_NotFailed()
    {
        var plugin = BuildPlugin();
        var provider = (IDeviceOnboardingProvider)plugin;

        var commands = new List<AdapterCommand>();
        MatterPluginTestSeam.InjectCommandSender(
            plugin, new FixedOutcomeCommandSender(WorkloadCommandAwaitOutcome.SendFailed, commands));

        var act = async () => await provider.CompleteOnboardingAsync(
            BuildOnboardingResult(TestIp, TestPort, TestPasscode),
            new OnboardingContext(),
            CancellationToken.None);

        await act.Should().ThrowAsync<MatterCommandFailedException>(
            "a failed send is a TRANSIENT fault — CompleteOnboardingAsync must let the " +
            "MatterCommandFailedException PROPAGATE (retryable), NOT swallow it into a terminal Failed CommissionResult");
        commands.Should().ContainSingle(
            "the by-address commission op WAS dispatched (valid passcode) before the transient fault propagated");
    }

    [Fact]
    public async Task CompleteOnboardingAsync_IPv6FullLiteral_SurvivesSerialization_ByteForByte()
    {
        const string ipv6 = "fd11:2233:4455:6677::1";

        var plugin = BuildPlugin();
        var provider = (IDeviceOnboardingProvider)plugin;

        var commands = new List<AdapterCommand>();
        InjectResponder(plugin, commands, success: true, nodeId: 0x1234UL);

        var result = await provider.CompleteOnboardingAsync(
            BuildOnboardingResult(ipv6, TestPort, TestPasscode),
            new OnboardingContext(),
            CancellationToken.None);

        var command = commands.Should().ContainSingle(
            c => c.CommandKind == MatterAdapterSessionFrames.CommandKinds.CommissionByAddress,
            "the IPv6 path issues the SAME single by-address commission op").Subject;
        command.PayloadJson.Should().Contain(ipv6,
            "the IPv6 literal must appear verbatim in the serialized wire payload (survives serialization unchanged)");

        var req = MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterCommissionByAddressRequest);
        req.Should().NotBeNull();
        req!.IpAddress.Should().Be(ipv6);
        req.Port.Should().Be(TestPort, "the port rides the payload unchanged for an IPv6 target");
        result.Status.Should().Be(CommissionStatus.Commissioned);
    }

    [Fact]
    public async Task CompleteOnboardingAsync_PortAboveUShortMax_IsForwardedUntruncated()
    {
        const int overSizedPort = 70000;

        var plugin = BuildPlugin();
        var provider = (IDeviceOnboardingProvider)plugin;

        var commands = new List<AdapterCommand>();
        InjectResponder(plugin, commands, success: true, nodeId: 0x1234UL);

        var result = await provider.CompleteOnboardingAsync(
            BuildOnboardingResult(TestIp, overSizedPort, TestPasscode),
            new OnboardingContext(),
            CancellationToken.None);

        var command = commands.Should().ContainSingle(
            c => c.CommandKind == MatterAdapterSessionFrames.CommandKinds.CommissionByAddress,
            "the oversized-port path issues exactly one by-address commission op").Subject;
        var req = MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterCommissionByAddressRequest);
        req.Should().NotBeNull();
        req!.Port.Should().Be(overSizedPort,
            "the provider forwards the port verbatim — it must NOT silently narrow via (ushort) (70000 → 4464)");
        result.Status.Should().Be(CommissionStatus.Commissioned);
    }

    [Fact]
    public async Task CompleteOnboardingAsync_PasscodeAboveUIntMax_ReturnsFailed_WithoutDispatch()
    {
        const string overRangePasscode = "4294967296";

        var plugin = BuildPlugin();
        var provider = (IDeviceOnboardingProvider)plugin;

        var commands = new List<AdapterCommand>();
        InjectResponder(plugin, commands, success: true, nodeId: 0x1234UL);

        var result = await provider.CompleteOnboardingAsync(
            BuildOnboardingResult(TestIp, TestPort, overRangePasscode),
            new OnboardingContext(),
            CancellationToken.None);

        commands.Should().BeEmpty("an out-of-uint-range passcode must fail via TryParse BEFORE any dispatch — never throw");
        result.Status.Should().Be(CommissionStatus.Failed);
        result.NodeId.Should().BeEmpty();
        result.FabricId.Should().BeEmpty();
    }

    [Fact]
    public async Task CompleteOnboardingAsync_PasscodeAtUIntMax_ParsesAndDispatches()
    {
        const string maxPasscode = "4294967295";

        var plugin = BuildPlugin();
        var provider = (IDeviceOnboardingProvider)plugin;

        var commands = new List<AdapterCommand>();
        InjectResponder(plugin, commands, success: true, nodeId: 0x1234UL);

        var result = await provider.CompleteOnboardingAsync(
            BuildOnboardingResult(TestIp, TestPort, maxPasscode),
            new OnboardingContext(),
            CancellationToken.None);

        var command = commands.Should().ContainSingle(
            c => c.CommandKind == MatterAdapterSessionFrames.CommandKinds.CommissionByAddress,
            "uint.MaxValue is in range and must be dispatched, not rejected").Subject;
        var req = MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterCommissionByAddressRequest);
        req!.Passcode.Should().Be(uint.MaxValue);
        result.Status.Should().Be(CommissionStatus.Commissioned);
    }

    private static OnboardingResult BuildOnboardingResult(string ip, int port, string passcode) =>
        new(new NetworkLocation(ip, port), passcode, new DeviceDescriptor(VendorId: 0, ProductId: 0, DeviceType: 0));

    private static void InjectResponder(MatterPlugin plugin, List<AdapterCommand> commands, bool success, ulong nodeId)
    {
        var adapter = new FakeMatterAdapter();
        MatterPluginTestSeam.InjectAutoResponder(plugin, command =>
        {
            commands.Add(command);
            if (command.CommandKind == MatterAdapterSessionFrames.CommandKinds.CommissionByAddress)
            {
                return TestWire.Serialize(new MatterCommissionByAddressResponse(
                    command.CorrelationId, Success: success, NodeId: nodeId,
                    VendorId: 0, ProductId: 0, DeviceTypeId: 0));
            }
            return adapter.Handle(command);
        });
    }

    private static void InjectDatasetResponder(
        MatterPlugin plugin, List<AdapterCommand> commands, bool success, string? tlv, string? borderAgentId)
    {
        MatterPluginTestSeam.InjectAutoResponder(plugin, command =>
        {
            commands.Add(command);
            if (command.CommandKind == MatterAdapterSessionFrames.CommandKinds.GetThreadDataset)
            {
                return TestWire.Serialize(new MatterGetThreadDatasetResponse(
                    command.CorrelationId, success, tlv, borderAgentId));
            }
            return null;
        });
    }

    private static MatterPlugin BuildPlugin()
    {
        var auditSink = Substitute.For<IPluginAuditSink>();
        auditSink.WriteAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<Guid?>(),
            Arg.Any<object?>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);

        var host = Substitute.For<IPluginHostServices>();
        host.Logger.Returns(NullLogger.Instance);
        host.AuditSink.Returns(auditSink);
        host.WithObjectStorage(new FakeObjectStorage());

        return new MatterPlugin(
            Guid.NewGuid(),
            new Dictionary<string, string>(),
            host);
    }

    private sealed class FixedOutcomeCommandSender : IWorkloadCommandSender
    {
        private readonly WorkloadCommandAwaitOutcome _outcome;
        private readonly List<AdapterCommand> _commands;

        public FixedOutcomeCommandSender(WorkloadCommandAwaitOutcome outcome, List<AdapterCommand> commands)
        {
            _outcome = outcome;
            _commands = commands;
        }

        public ValueTask<WorkloadCommandDispatch> SendAdapterCommandAsync(
            string workloadId, AdapterCommand command, CancellationToken ct)
            => ValueTask.FromResult(new WorkloadCommandDispatch(WorkloadCommandDispatchOutcome.Delivered, 1, 1, 0));

        public Task<WorkloadCommandAwaitResult> SendAdapterCommandAndAwaitAsync(
            string workloadId, AdapterCommand command, TimeSpan timeout, CancellationToken ct)
        {
            _commands.Add(command);
            return Task.FromResult(new WorkloadCommandAwaitResult(_outcome, null!));
        }
    }
}
