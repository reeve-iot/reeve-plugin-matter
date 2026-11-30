using AwesomeAssertions;
using Reeve.Adapters.Protocol;
using Reeve.Matter.Protocol;

namespace Reeve.Matter.Protocol.Tests;

public sealed class GetThreadDatasetFrameTests
{
    private const string TestTlv = "0e080000000000010000000300001235060004001fffe0";
    private const string TestBorderAgentId = "3aa9a6b8c1d2e3f40506070809101112";

    [Fact]
    public void ToCommand_uses_the_get_thread_dataset_command_kind_and_preserves_the_correlation_id()
    {
        var correlationId = Guid.NewGuid();
        var request = new MatterGetThreadDatasetRequest(correlationId);

        var command = MatterAdapterSessionFrames.ToCommand(
            MatterAdapterSessionFrames.CommandKinds.GetThreadDataset, request, MatterProtocolJson.Default.MatterGetThreadDatasetRequest, request.CorrelationId);

        command.CommandKind.Should().Be("matter.thread.get-dataset");
        command.CorrelationId.Should().Be(correlationId);
    }

    [Fact]
    public void ToCommand_roundtrips_the_request_back_to_an_equal_request()
    {
        var correlationId = Guid.NewGuid();
        var request = new MatterGetThreadDatasetRequest(correlationId);

        var command = MatterAdapterSessionFrames.ToCommand(
            MatterAdapterSessionFrames.CommandKinds.GetThreadDataset, request, MatterProtocolJson.Default.MatterGetThreadDatasetRequest, request.CorrelationId);

        var back = MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterGetThreadDatasetRequest);

        back.Should().NotBeNull();
        back.Should().Be(request);
    }

    [Fact]
    public void ToResponse_roundtrips_the_dataset_response_record_including_the_secret_tlv_on_the_wire()
    {
        var correlationId = Guid.NewGuid();
        var response = new MatterGetThreadDatasetResponse(
            correlationId, Success: true, OperationalDatasetTlv: TestTlv, BorderAgentId: TestBorderAgentId);

        var wire = MatterAdapterSessionFrames.ToResponse(response, MatterProtocolJson.Default.MatterGetThreadDatasetResponse, response.CorrelationId, response.Success);

        wire.CorrelationId.Should().Be(correlationId);
        wire.Success.Should().BeTrue();
        wire.PayloadJson.Should().Contain(TestTlv);

        var back = MatterAdapterSessionFrames.ReadPayload(wire.PayloadJson, MatterProtocolJson.Default.MatterGetThreadDatasetResponse);
        back.Should().NotBeNull();
        back!.OperationalDatasetTlv.Should().Be(TestTlv);
        back.BorderAgentId.Should().Be(TestBorderAgentId);
        back.Should().Be(response);
    }

    [Fact]
    public void ToResponse_carries_a_not_ready_result_with_null_fields()
    {
        var correlationId = Guid.NewGuid();
        var response = new MatterGetThreadDatasetResponse(
            correlationId, Success: false, OperationalDatasetTlv: null, BorderAgentId: null);

        var wire = MatterAdapterSessionFrames.ToResponse(response, MatterProtocolJson.Default.MatterGetThreadDatasetResponse, response.CorrelationId, response.Success);

        wire.Success.Should().BeFalse();

        var back = MatterAdapterSessionFrames.ReadPayload(wire.PayloadJson, MatterProtocolJson.Default.MatterGetThreadDatasetResponse);
        back.Should().NotBeNull();
        back!.OperationalDatasetTlv.Should().BeNull();
        back.BorderAgentId.Should().BeNull();
    }

    [Fact]
    public void ToCommand_serializes_camelCase_field_names_on_the_wire()
    {
        var response = new MatterGetThreadDatasetResponse(
            Guid.NewGuid(), Success: true, OperationalDatasetTlv: TestTlv, BorderAgentId: TestBorderAgentId);

        var wire = MatterAdapterSessionFrames.ToResponse(response, MatterProtocolJson.Default.MatterGetThreadDatasetResponse, response.CorrelationId, response.Success);

        wire.PayloadJson.Should().Contain("\"operationalDatasetTlv\"");
        wire.PayloadJson.Should().Contain("\"borderAgentId\"");
    }

    [Fact]
    public void CommandKinds_All_contains_the_get_thread_dataset_kind()
    {
        MatterAdapterSessionFrames.CommandKinds.All.Should().Contain(
            MatterAdapterSessionFrames.CommandKinds.GetThreadDataset);
    }

    [Fact]
    public void GetThreadDataset_is_classified_fast_lane_as_a_lightweight_read()
    {
        MatterAdapterSessionFrames.CommandKinds
            .IsFastLane(MatterAdapterSessionFrames.CommandKinds.GetThreadDataset)
            .Should().BeTrue("the ot-ctl dataset read is a quick, side-effect-free read");
    }

    [Fact]
    public void ToString_redacts_the_operational_dataset_tlv_but_keeps_the_public_border_agent_id()
    {
        var response = new MatterGetThreadDatasetResponse(
            Guid.NewGuid(), Success: true, OperationalDatasetTlv: TestTlv, BorderAgentId: TestBorderAgentId);

        var text = response.ToString();

        text.Should().NotContain(TestTlv);
        text.Should().Contain("REDACTED");
        text.Should().Contain(TestBorderAgentId);
        text.Should().Contain("Success = True");
    }

    [Fact]
    public void ToString_when_tlv_null_prints_null_not_redacted()
    {
        var response = new MatterGetThreadDatasetResponse(
            Guid.NewGuid(), Success: false, OperationalDatasetTlv: null, BorderAgentId: null);

        var text = response.ToString();

        text.Should().NotContain("REDACTED");
    }

    [Fact]
    public void A_refusal_carries_its_error_code_through_the_session_frame()
    {
        var response = new MatterGetThreadDatasetResponse(Guid.NewGuid(), false, null, null)
        {
            ErrorCode = MatterThreadDatasetErrorCodes.ThreadDisabled,
            ErrorMessage = "Thread is not configured on this adapter",
        };

        var wire = MatterAdapterSessionFrames.ToResponse(response, MatterProtocolJson.Default.MatterGetThreadDatasetResponse, response.CorrelationId, response.Success);
        var back = MatterAdapterSessionFrames.ReadPayload(wire.PayloadJson, MatterProtocolJson.Default.MatterGetThreadDatasetResponse);

        back!.ErrorCode.Should().Be(MatterThreadDatasetErrorCodes.ThreadDisabled);
        back.ErrorMessage.Should().Be("Thread is not configured on this adapter");
    }

    [Fact]
    public void ToString_still_redacts_the_tlv_and_now_shows_the_error_code()
    {
        var response = new MatterGetThreadDatasetResponse(Guid.NewGuid(), true, TestTlv, TestBorderAgentId)
        {
            ErrorCode = "tbr_read_failed",
        };

        var text = response.ToString();

        text.Should().NotContain(TestTlv);
        text.Should().Contain("tbr_read_failed");
    }
}
