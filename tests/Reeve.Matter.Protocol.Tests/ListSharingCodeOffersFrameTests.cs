using AwesomeAssertions;
using Reeve.Matter.Protocol;

namespace Reeve.Matter.Protocol.Tests;

public sealed class ListSharingCodeOffersFrameTests
{
    [Fact]
    public void Adapter_payload_is_read_with_each_hub_and_the_mesh_it_names()
    {
        var id = Guid.NewGuid();
        var response = MatterAdapterSessionFrames.ReadPayload(
            $$"""{"correlationId":"{{id}}","success":true,"offers":[{"instanceName":"Hall","networkName":"Nest","extendedPanId":"0102030405060708"},{"instanceName":"Kitchen"}]}""", MatterProtocolJson.Default.MatterListSharingCodeOffersResponse);

        response!.Offers.Should().Equal(
            new MatterSharingCodeOffer("Hall", "Nest", "0102030405060708"),
            new MatterSharingCodeOffer("Kitchen"));
    }

    [Fact]
    public void Request_roundtrips_and_the_kind_is_one_the_dispatcher_knows()
    {
        var request = new MatterListSharingCodeOffersRequest(Guid.NewGuid());
        var command = MatterAdapterSessionFrames.ToCommand(
            MatterAdapterSessionFrames.CommandKinds.ListSharingCodeOffers, request, MatterProtocolJson.Default.MatterListSharingCodeOffersRequest, request.CorrelationId);

        MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterListSharingCodeOffersRequest).Should().Be(request);
        MatterAdapterSessionFrames.CommandKinds.All.Should().Contain(MatterAdapterSessionFrames.CommandKinds.ListSharingCodeOffers);
    }
}
