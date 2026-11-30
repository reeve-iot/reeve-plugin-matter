using AwesomeAssertions;
using Reeve.Adapters.Protocol;
using Reeve.Matter.Protocol;

namespace Reeve.Matter.Protocol.Tests;

public sealed class CommissionByAddressFrameTests
{
    private const uint TestPasscode = 20202021u;

    private static MatterCommissionByAddressRequest SampleRequest(Guid correlationId) =>
        new(correlationId,
            IpAddress: "fd11:2233:4455:6677::1",
            Port: 5540,
            Passcode: TestPasscode,
            Discriminator: 3840,
            NodeLabel: "kitchen-plug",
            TimeoutSeconds: 60);

    [Fact]
    public void ToCommand_uses_the_by_address_command_kind_and_preserves_the_correlation_id()
    {
        var correlationId = Guid.NewGuid();
        var request = SampleRequest(correlationId);

        var command = MatterAdapterSessionFrames.ToCommand(
            MatterAdapterSessionFrames.CommandKinds.CommissionByAddress, request, MatterProtocolJson.Default.MatterCommissionByAddressRequest, request.CorrelationId);

        command.CommandKind.Should().Be("matter.commission.by-address");
        command.CorrelationId.Should().Be(correlationId);
    }

    [Fact]
    public void ToCommand_roundtrips_the_payload_back_to_an_equal_request()
    {
        var correlationId = Guid.NewGuid();
        var request = SampleRequest(correlationId);

        var command = MatterAdapterSessionFrames.ToCommand(
            MatterAdapterSessionFrames.CommandKinds.CommissionByAddress, request, MatterProtocolJson.Default.MatterCommissionByAddressRequest, request.CorrelationId);

        var back = MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterCommissionByAddressRequest);

        back.Should().NotBeNull();
        back.Should().Be(request);
        back!.Passcode.Should().Be(TestPasscode);
    }

    [Fact]
    public void ToCommand_serializes_camelCase_field_names_on_the_wire()
    {
        var request = SampleRequest(Guid.NewGuid());

        var command = MatterAdapterSessionFrames.ToCommand(
            MatterAdapterSessionFrames.CommandKinds.CommissionByAddress, request, MatterProtocolJson.Default.MatterCommissionByAddressRequest, request.CorrelationId);

        command.PayloadJson.Should().Contain("\"ipAddress\"");
        command.PayloadJson.Should().Contain("\"passcode\"");
        command.PayloadJson.Should().Contain("\"port\"");
    }

    [Fact]
    public void ToResponse_roundtrips_the_by_address_response_record()
    {
        var correlationId = Guid.NewGuid();
        var response = new MatterCommissionByAddressResponse(correlationId, Success: true,
            NodeId: 0x1122334455667788, VendorId: 0x1234, ProductId: 0x5678, DeviceTypeId: 0x0100);

        var wire = MatterAdapterSessionFrames.ToResponse(response, MatterProtocolJson.Default.MatterCommissionByAddressResponse, response.CorrelationId, response.Success);

        wire.CorrelationId.Should().Be(correlationId);
        wire.Success.Should().BeTrue();

        var back = MatterAdapterSessionFrames.ReadPayload(wire.PayloadJson, MatterProtocolJson.Default.MatterCommissionByAddressResponse);
        back.Should().NotBeNull();
        back!.NodeId.Should().Be(0x1122334455667788);
        back.VendorId.Should().Be(0x1234);
        back.ProductId.Should().Be(0x5678);
        back.DeviceTypeId.Should().Be(0x0100u);
    }

    [Fact]
    public void ToResponse_carries_error_flags_on_failure_with_zero_node_id()
    {
        var correlationId = Guid.NewGuid();
        var response = new MatterCommissionByAddressResponse(correlationId, Success: false,
            NodeId: 0, VendorId: 0, ProductId: 0, DeviceTypeId: 0,
            ErrorCode: "unreachable", ErrorMessage: "no response at fd11::1:5540");

        var wire = MatterAdapterSessionFrames.ToResponse(response, MatterProtocolJson.Default.MatterCommissionByAddressResponse, response.CorrelationId, response.Success,
            response.ErrorCode, response.ErrorMessage);

        wire.Success.Should().BeFalse();
        wire.ErrorCode.Should().Be("unreachable");

        var back = MatterAdapterSessionFrames.ReadPayload(wire.PayloadJson, MatterProtocolJson.Default.MatterCommissionByAddressResponse);
        back!.NodeId.Should().Be(0ul);
        back.ErrorMessage.Should().Be("no response at fd11::1:5540");
    }

    [Fact]
    public void CommandKinds_All_contains_the_by_address_kind()
    {
        MatterAdapterSessionFrames.CommandKinds.All.Should().Contain(
            MatterAdapterSessionFrames.CommandKinds.CommissionByAddress);
    }

    [Fact]
    public void ToString_redacts_the_passcode_but_keeps_the_other_members()
    {
        var request = SampleRequest(Guid.NewGuid());

        var text = request.ToString();

        text.Should().NotContain(TestPasscode.ToString());
        text.Should().Contain("REDACTED");
        text.Should().Contain("fd11:2233:4455:6677::1");
        text.Should().Contain("5540");
    }
}
