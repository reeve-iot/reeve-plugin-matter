using AwesomeAssertions;
using Reeve.Matter.Protocol;

namespace Reeve.Matter.Protocol.Tests;

public sealed class ReadSharedThreadDatasetFrameTests
{
    [Fact]
    public void Request_roundtrips_and_a_named_instance_is_optional()
    {
        var named = new MatterReadSharedThreadDatasetRequest(Guid.NewGuid(), "123456789", "Hall hub");
        var unnamed = new MatterReadSharedThreadDatasetRequest(Guid.NewGuid(), "123456789");

        MatterAdapterSessionFrames.ReadPayload(
            MatterAdapterSessionFrames.ToCommand(MatterAdapterSessionFrames.CommandKinds.ReadSharedThreadDataset, named, MatterProtocolJson.Default.MatterReadSharedThreadDatasetRequest, named.CorrelationId).PayloadJson, MatterProtocolJson.Default.MatterReadSharedThreadDatasetRequest)
            .Should().Be(named);
        MatterAdapterSessionFrames.ReadPayload(
            MatterAdapterSessionFrames.ToCommand(MatterAdapterSessionFrames.CommandKinds.ReadSharedThreadDataset, unnamed, MatterProtocolJson.Default.MatterReadSharedThreadDatasetRequest, unnamed.CorrelationId).PayloadJson, MatterProtocolJson.Default.MatterReadSharedThreadDatasetRequest)
            .Should().Be(unnamed);
    }

    [Fact]
    public void Adapter_payload_is_read_with_the_dataset_the_refusal_and_the_offers()
    {
        var id = Guid.NewGuid();
        var ok = MatterAdapterSessionFrames.ReadPayload(
            $$"""{"correlationId":"{{id}}","success":true,"operationalDatasetTlv":"0e08","offers":[{"instanceName":"Hall hub"}]}""", MatterProtocolJson.Default.MatterReadSharedThreadDatasetResponse);
        var refused = MatterAdapterSessionFrames.ReadPayload(
            $$"""{"correlationId":"{{id}}","success":false,"errorCode":"sharing-code-consumed","offers":[]}""", MatterProtocolJson.Default.MatterReadSharedThreadDatasetResponse);

        ok!.OperationalDatasetTlv.Should().Be("0e08");
        ok.Offers.Should().ContainSingle().Which.InstanceName.Should().Be("Hall hub");
        refused!.ErrorCode.Should().Be(MatterSharedDatasetErrorCodes.Consumed);
        refused.Offers.Should().BeEmpty();
    }

    [Fact]
    public void Neither_the_code_nor_the_dataset_appears_in_the_text_form_of_a_message()
    {
        const string code = "987654321";
        const string tlv = "SECRET-TLV";
        var request = new MatterReadSharedThreadDatasetRequest(Guid.NewGuid(), code, "Hall hub");
        var response = new MatterReadSharedThreadDatasetResponse(request.CorrelationId, true, tlv);

        request.ToString().Should().NotContain(code);
        response.ToString().Should().NotContain(tlv);
    }
}
