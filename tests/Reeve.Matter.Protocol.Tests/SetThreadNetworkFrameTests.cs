using AwesomeAssertions;
using Reeve.Matter.Protocol;

namespace Reeve.Matter.Protocol.Tests;

public sealed class SetThreadNetworkFrameTests
{
    [Fact]
    public void Set_request_carries_dataset_and_clear_is_null()
    {
        var set = new MatterSetThreadNetworkRequest(Guid.NewGuid(), "0e080000");
        var clear = new MatterSetThreadNetworkRequest(Guid.NewGuid(), null);

        MatterAdapterSessionFrames.ReadPayload(
            MatterAdapterSessionFrames.ToCommand(MatterAdapterSessionFrames.CommandKinds.SetThreadNetwork, set, MatterProtocolJson.Default.MatterSetThreadNetworkRequest, set.CorrelationId).PayloadJson, MatterProtocolJson.Default.MatterSetThreadNetworkRequest)
            .Should().Be(set);
        var clearPayload = MatterAdapterSessionFrames.ToCommand(
            MatterAdapterSessionFrames.CommandKinds.SetThreadNetwork, clear, MatterProtocolJson.Default.MatterSetThreadNetworkRequest, clear.CorrelationId).PayloadJson;
        clearPayload.Should().Contain("\"operationalDatasetTlv\":null");
        MatterAdapterSessionFrames.ReadPayload(clearPayload, MatterProtocolJson.Default.MatterSetThreadNetworkRequest)
            .Should().Be(clear);
    }

    [Fact]
    public void Response_roundtrips_refusal_code_and_request_is_redacted()
    {
        const string tlv = "SECRET-TLV";
        var request = new MatterSetThreadNetworkRequest(Guid.NewGuid(), tlv);
        var response = new MatterSetThreadNetworkResponse(request.CorrelationId, false, MatterThreadNetworkErrorCodes.SourceConfigured);
        var wire = MatterAdapterSessionFrames.ToResponse(response, MatterProtocolJson.Default.MatterSetThreadNetworkResponse, response.CorrelationId, response.Success);

        wire.PayloadJson.Should().Contain("source-configured");
        MatterAdapterSessionFrames.ReadPayload(wire.PayloadJson, MatterProtocolJson.Default.MatterSetThreadNetworkResponse).Should().Be(response);
        request.ToString().Should().NotContain(tlv);
    }
}
