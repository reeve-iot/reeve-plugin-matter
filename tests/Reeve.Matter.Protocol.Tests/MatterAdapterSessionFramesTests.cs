using System.Reflection;
using System.Text.Json;
using AwesomeAssertions;
using Reeve.Adapters.Protocol;
using Reeve.Adapters.Protocol.Session;
using Reeve.Matter.Protocol;

namespace Reeve.Matter.Protocol.Tests;

public sealed class MatterAdapterSessionFramesTests
{

    [Fact]
    public void CommandKinds_All_carries_every_op_the_class_declares()
    {
        MatterAdapterSessionFrames.CommandKinds.All.Should().BeEquivalentTo(DeclaredCommandKinds());
    }

    [Fact]
    public void CommandKinds_are_dotted_names_under_the_adapter_prefix()
    {
        MatterAdapterSessionFrames.CommandKinds.All.Should().NotBeEmpty().And.OnlyContain(
            kind => kind.StartsWith("matter.", StringComparison.Ordinal) && kind.Length > 7);
    }

    [Fact]
    public void DataKinds_are_the_four_documented_stream_names()
    {
        MatterAdapterSessionFrames.DataKinds.ClusterSubscribeEvent.Should().Be("matterClusterSubscribeEvent");
        MatterAdapterSessionFrames.DataKinds.ClusterEvent.Should().Be("matterClusterEvent");
        MatterAdapterSessionFrames.DataKinds.ThreadStatus.Should().Be("matterThreadStatus");
        MatterAdapterSessionFrames.DataKinds.IcdCheckin.Should().Be("matterIcdCheckin");
    }

    [Fact]
    public void ToCommand_roundtrips_a_discover_request_through_AdapterCommand()
    {
        var correlationId = Guid.NewGuid();
        var request = new MatterDiscoverRequest(correlationId, TimeoutSeconds: 20);

        var command = MatterAdapterSessionFrames.ToCommand(
            MatterAdapterSessionFrames.CommandKinds.Discover, request, MatterProtocolJson.Default.MatterDiscoverRequest, request.CorrelationId);

        command.CommandKind.Should().Be("matter.discover");
        command.CorrelationId.Should().Be(correlationId);

        var back = MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterDiscoverRequest);
        back.Should().NotBeNull();
        back!.CorrelationId.Should().Be(correlationId);
        back.TimeoutSeconds.Should().Be(20);
    }

    [Fact]
    public void ToResponse_roundtrips_a_response_record_through_AdapterCommandResponse()
    {
        var correlationId = Guid.NewGuid();
        var response = new MatterCommissionResponse(correlationId, Success: true,
            NodeId: 0x1122334455667788, VendorId: 0x1234, ProductId: 0x5678, DeviceTypeId: 0x0100);

        var wire = MatterAdapterSessionFrames.ToResponse(response, MatterProtocolJson.Default.MatterCommissionResponse, response.CorrelationId, response.Success);

        wire.CorrelationId.Should().Be(correlationId);
        wire.Success.Should().BeTrue();

        var back = MatterAdapterSessionFrames.ReadPayload(wire.PayloadJson, MatterProtocolJson.Default.MatterCommissionResponse);
        back.Should().NotBeNull();
        back!.NodeId.Should().Be(0x1122334455667788);
        back.VendorId.Should().Be(0x1234);
    }

    [Fact]
    public void ToResponse_carries_error_flags_on_failure()
    {
        var correlationId = Guid.NewGuid();
        var response = new MatterClusterReadResponse(correlationId, Success: false, NodeId: 1, EndpointId: 1, ClusterId: 6,
            ErrorCode: "boom", ErrorMessage: "device offline");

        var wire = MatterAdapterSessionFrames.ToResponse(response, MatterProtocolJson.Default.MatterClusterReadResponse, response.CorrelationId, response.Success,
            response.ErrorCode, response.ErrorMessage);

        wire.Success.Should().BeFalse();
        wire.ErrorCode.Should().Be("boom");
        wire.ErrorMessage.Should().Be("device offline");
        MatterAdapterSessionFrames.ReadPayload(wire.PayloadJson, MatterProtocolJson.Default.MatterClusterReadResponse)!.ClusterId.Should().Be(6);
    }

    [Fact]
    public void ClusterSubscribeEvent_rides_a_DATA_frame_with_the_right_dataKind_and_roundtrips()
    {
        var correlationId = Guid.NewGuid();
        var evt = new MatterClusterSubscribeEvent(correlationId, SubscriptionId: 42, NodeId: 7, EndpointId: 1,
            ClusterId: 6, AttributeId: 0, ValueJson: "true", Timestamp: DateTimeOffset.UnixEpoch, Seq: 5);

        var frame = MatterAdapterSessionFrames.ToSubscribeEventFrame(evt);

        frame.Type.Should().Be(SessionFrameType.Data);
        frame.DataKind.Should().Be("matterClusterSubscribeEvent");

        var raw = SessionProtocol.Serialize(frame);
        var parsed = SessionProtocol.Parse(raw);
        parsed.IsSuccess.Should().BeTrue();
        var read = SessionProtocol.TryReadData<MatterClusterSubscribeEvent>(parsed.Envelope!, "matterClusterSubscribeEvent");
        read.IsSuccess.Should().BeTrue();
        read.Payload!.CorrelationId.Should().Be(correlationId);
        read.Payload.SubscriptionId.Should().Be(42u);

        SessionProtocol.TryReadData<MatterClusterSubscribeEvent>(parsed.Envelope!, "matterClusterEvent")
            .IsSuccess.Should().BeFalse();
    }

    [Fact]
    public void ThreadStatus_and_IcdCheckin_ride_DATA_frames_with_their_dataKinds()
    {
        var status = new MatterThreadStatusEvent(true, "reeve-net", "OTBR/1", DateTimeOffset.UnixEpoch);
        var statusFrame = MatterAdapterSessionFrames.ToThreadStatusFrame(status);
        statusFrame.Type.Should().Be(SessionFrameType.Data);
        statusFrame.DataKind.Should().Be("matterThreadStatus");

        var checkin = new MatterIcdCheckinEvent(Guid.Empty, NodeId: 9, IcdCounter: 3, Timestamp: DateTimeOffset.UnixEpoch);
        var checkinFrame = MatterAdapterSessionFrames.ToIcdCheckinFrame(checkin);
        checkinFrame.Type.Should().Be(SessionFrameType.Data);
        checkinFrame.DataKind.Should().Be("matterIcdCheckin");

        var clusterEvt = new MatterClusterEventReceived(Guid.Empty, NodeId: 9, EndpointId: 1, ClusterId: 6,
            EventId: 1, EventNumber: 2, Priority: 1, PayloadJson: null, Timestamp: DateTimeOffset.UnixEpoch);
        var clusterEvtFrame = MatterAdapterSessionFrames.ToClusterEventFrame(clusterEvt);
        clusterEvtFrame.Type.Should().Be(SessionFrameType.Data);
        clusterEvtFrame.DataKind.Should().Be("matterClusterEvent");
    }

    [Fact]
    public void ReadPayload_returns_null_on_garbage_never_throws()
    {
        MatterAdapterSessionFrames.ReadPayload("{ not json", MatterProtocolJson.Default.MatterDiscoverRequest).Should().BeNull();
        MatterAdapterSessionFrames.ReadPayload(null, MatterProtocolJson.Default.MatterDiscoverRequest).Should().BeNull();
        MatterAdapterSessionFrames.ReadPayload("", MatterProtocolJson.Default.MatterDiscoverRequest).Should().BeNull();
    }

    private static IEnumerable<string> DeclaredCommandKinds() =>
        typeof(MatterAdapterSessionFrames.CommandKinds)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string))
            .Select(field => (string)field.GetRawConstantValue()!);
}
