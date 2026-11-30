using AwesomeAssertions;
using Reeve.Plugins.Matter.VendorPacks;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class WireAgreementTests
{
    [Fact]
    public void The_plugin_grants_access_to_the_node_id_the_adapter_controller_runs_under()
    {
        MatterAclHelpers.ControllerNodeId.ToString().Should().Be(WireFixtures.Load("controller-node")["controllerNodeId"]!.GetValue<string>());
    }

    [Fact]
    public void The_plugin_waits_for_a_commission_longer_than_the_adapter_can_take_on_every_path()
    {
        var adapter = WireFixtures.Load("commission-timeouts");
        var await = MatterPlugin.CommissionAwaitTimeout.TotalSeconds;
        var adapterDefault = adapter["adapterDefaultSeconds"]!.GetValue<int>();
        var sent = MatterPlugin.SetupPayloadCommissionTimeoutSeconds;

        await.Should().BeGreaterThan(Math.Max(sent, adapterDefault));
        (await - Math.Max(sent, adapterDefault)).Should().BeGreaterThanOrEqualTo(20, "the answer has to travel back after the adapter's own deadline");
        sent.Should().BeLessThanOrEqualTo(adapter["adapterMaxSeconds"]!.GetValue<int>(), "a longer deadline is one the adapter refuses");
    }

    [Fact]
    public void The_plugin_maps_every_zap_scalar_onto_a_type_the_adapter_accepts_and_onto_nothing_else()
    {
        ZapTypes.Scalars.Values.Distinct().Append(ZapTypes.ListBase)
            .Should().BeEquivalentTo(WireFixtures.Strings("vendor-types", "baseTypes"));
    }

    [Fact]
    public void The_plugin_clips_a_refusal_message_to_the_length_the_adapter_keeps_the_answer_frame_under_the_ceiling_for()
    {
        var limits = WireFixtures.Load("vendor-schema-limits");

        MatterPlugin.MaxVendorSchemaMessageChars.Should().Be(limits["maxStatusMessageChars"]!.GetValue<int>());
        VendorPackRegistry.MaxSchemaClusters.Should().Be(limits["maxSchemaClusters"]!.GetValue<int>());
    }
}
