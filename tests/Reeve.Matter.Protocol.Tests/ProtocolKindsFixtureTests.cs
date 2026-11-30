using AwesomeAssertions;
using static Reeve.Matter.Protocol.MatterAdapterSessionFrames;

namespace Reeve.Matter.Protocol.Tests;

public sealed class ProtocolKindsFixtureTests
{
    private const string File = "protocol-kinds";

    private static string[] Fixture(string name) => WireFixture.Strings(File, name);

    private static string[] Constants(Type type) => type
        .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
        .Where(f => f is { IsLiteral: true, FieldType.Name: "String" })
        .Select(f => (string)f.GetRawConstantValue()!)
        .ToArray();

    [Fact]
    public void The_plugin_issues_exactly_the_command_kinds_the_adapter_serves_in_the_same_order()
    {
        CommandKinds.All.Should().Equal(Fixture("commandKinds"));
        Constants(typeof(CommandKinds)).Should().BeEquivalentTo(Fixture("commandKinds"), "a kind that is not in All is one nothing walks");
    }

    [Fact]
    public void The_plugin_and_the_adapter_agree_on_which_kinds_run_in_the_fast_lane()
    {
        foreach (var kind in Fixture("commandKinds"))
            CommandKinds.IsFastLane(kind).Should().Be(Fixture("fastLaneKinds").Contains(kind), kind);
        CommandKinds.IsFastLane("matter.something.from.the.future").Should().BeFalse();
    }

    [Fact]
    public void The_data_kinds_are_the_ones_the_adapter_sends()
    {
        Constants(typeof(DataKinds)).Should().BeEquivalentTo(Fixture("dataKinds"));
    }

    [Fact]
    public void The_reverse_and_control_kinds_are_the_adapter_s_and_stay_outside_the_op_list()
    {
        Constants(typeof(ReverseCommandKinds)).Should().BeEquivalentTo(Fixture("reverseCommandKinds"));
        ReverseCommandKinds.All.Should().BeEquivalentTo(Fixture("reverseCommandKinds"));
        Constants(typeof(ControlCommandKinds)).Should().BeEquivalentTo(Fixture("controlCommandKinds"));
        CommandKinds.All.Should().NotContain(Fixture("reverseCommandKinds").Concat(Fixture("controlCommandKinds")));
    }

    [Fact]
    public void The_storage_ops_and_error_codes_are_the_adapter_s()
    {
        Constants(typeof(MatterKvOps)).Should().BeEquivalentTo(Fixture("kvOps"));
        MatterKvOps.All.Should().BeEquivalentTo(Fixture("kvOps"));
        Constants(typeof(MatterKvErrorCodes)).Should().BeEquivalentTo(Fixture("kvErrorCodes"));
    }

    [Fact]
    public void The_refusal_codes_are_the_ones_the_adapter_answers_with()
    {
        Constants(typeof(MatterSharedDatasetErrorCodes)).Should().BeEquivalentTo(Fixture("sharedDatasetErrorCodes"));
        Constants(typeof(MatterThreadNetworkErrorCodes)).Should().BeEquivalentTo(Fixture("threadNetworkErrorCodes"));
    }
}
