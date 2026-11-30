using AwesomeAssertions;
using Reeve.Matter.Protocol;

namespace Reeve.Matter.Protocol.Tests;

public sealed class VendorSchemaLoadFrameTests
{
    [Fact]
    public void The_kind_is_listed_and_rides_the_long_lane()
    {
        MatterAdapterSessionFrames.CommandKinds.VendorSchemaLoad.Should().Be("matter.vendor-schema.load");
        MatterAdapterSessionFrames.CommandKinds.All.Should().Contain(MatterAdapterSessionFrames.CommandKinds.VendorSchemaLoad);
        MatterAdapterSessionFrames.CommandKinds.IsFastLane(MatterAdapterSessionFrames.CommandKinds.VendorSchemaLoad)
            .Should().BeFalse();
    }

    [Fact]
    public void The_request_carries_full_meis_and_omits_null_members()
    {
        var request = new MatterVendorSchemaLoadRequest(Guid.Empty, "abc",
        [
            new VendorSchemaCluster(0xFFF1FC10, "AcmeEffects",
                [new VendorSchemaAttribute(0xFFF10000, "ActiveEffect", new VendorSchemaType("uint32"), true, false)],
                [new VendorSchemaCommand(0xFFF10001, "SetSpeed", "request", null,
                    [new VendorSchemaField(0, "Speed", new VendorSchemaType("list", "uint32"), false, false)])],
                [new VendorSchemaStruct("SpeedRange",
                    [new VendorSchemaField(0, "Min", new VendorSchemaType("uint8"), false, false)])]),
        ]);

        var command = MatterAdapterSessionFrames.ToCommand(
            MatterAdapterSessionFrames.CommandKinds.VendorSchemaLoad, request, MatterProtocolJson.Default.MatterVendorSchemaLoadRequest, request.CorrelationId);

        command.PayloadJson.Should().Contain("\"id\":4294048784")
            .And.Contain("\"schemaHash\":\"abc\"")
            .And.Contain("\"direction\":\"request\"")
            .And.Contain("\"entry\":\"uint32\"")
            .And.Contain("\"writable\":true")
            .And.NotContain("\"response\":", "a bare-status command omits the member, it does not send null");
        MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterVendorSchemaLoadRequest)
            .Should().BeEquivalentTo(request);
    }

    [Fact]
    public void The_response_reads_back_a_status_per_cluster_from_adapter_shaped_json()
    {
        const string json = """
            {"correlationId":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee","success":true,"schemaHash":"abc","clusters":[{"id":4294048784,"status":"loaded"},{"id":4294048785,"status":"error","message":"unknown type"}]}
            """;

        var response = MatterAdapterSessionFrames.ReadPayload(json, MatterProtocolJson.Default.MatterVendorSchemaLoadResponse);

        response.Should().NotBeNull();
        response!.SchemaHash.Should().Be("abc");
        response.Clusters.Should().HaveCount(2);
        response.Clusters[0].Status.Should().Be(VendorSchemaStatuses.Loaded);
        response.Clusters[0].Message.Should().BeNull();
        response.Clusters[1].Status.Should().Be(VendorSchemaStatuses.Error);
        response.Clusters[1].Message.Should().Be("unknown type");
    }
}
