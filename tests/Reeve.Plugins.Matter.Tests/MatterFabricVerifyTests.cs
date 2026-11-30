using AwesomeAssertions;
using NSubstitute;
using Reeve.PluginAbstractions.Repairs;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterFabricVerifyTests
{
    private const uint BasicInformation = 0x0028;
    private const string IssueCode = "matter_fabric_unverified";

    [Fact]
    public async Task Verify_NoStoredNodes_RaisesNoIssue()
    {
        var harness = MatterStateHarness.Create();

        await harness.Plugin.VerifyFabricRestoredAsync(CancellationToken.None);

        await harness.IssueRegistry.DidNotReceive().RaiseIssueAsync(
            IssueCode, Arg.Any<IssueSeverity>(), Arg.Any<string>(),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<IReadOnlyDictionary<string, object?>?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Verify_NodeReachable_ClearsIssue_AndDoesNotRaise()
    {
        var harness = MatterStateHarness.Create();
        await harness.Plugin.FabricStore.SaveNodeAsync(harness.MakeNode(0x42));
        harness.Adapter.SetCluster(BasicInformation, """{"2":4660}""");

        await harness.Plugin.VerifyFabricRestoredAsync(CancellationToken.None);

        await harness.IssueRegistry.Received().ClearIssueAsync(IssueCode, Arg.Any<CancellationToken>());
        await harness.IssueRegistry.DidNotReceive().RaiseIssueAsync(
            IssueCode, Arg.Any<IssueSeverity>(), Arg.Any<string>(),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<IReadOnlyDictionary<string, object?>?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Verify_AllNodesUnreachable_RaisesIssue()
    {
        var harness = MatterStateHarness.Create();
        await harness.Plugin.FabricStore.SaveNodeAsync(harness.MakeNode(0x42));
        harness.Adapter.ClearClusters();

        await harness.Plugin.VerifyFabricRestoredAsync(CancellationToken.None);

        await harness.IssueRegistry.Received().RaiseIssueAsync(
            IssueCode, IssueSeverity.Error, Arg.Any<string>(),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<IReadOnlyDictionary<string, object?>?>(), Arg.Any<CancellationToken>());
    }
}
