using AwesomeAssertions;
using Reeve.Plugins.Matter.VendorPacks;
using Xunit;

namespace Reeve.Plugins.Matter.Tests.VendorPacks;

public sealed class VendorStructureHashTests
{
    private static readonly StoredNode Node = new(Guid.Empty, 0x1122, 0xFFF1, 0x8000, 0x0100, null,
        DateTimeOffset.UnixEpoch,
        EndpointStructure:
        [
            new StoredEndpointStructure(1, [0x010D], [6, 8, 0xFC00], true, "classified",
                [new StoredManufacturerCluster(0xFC00, [0, 1], [2], [], "{\"0\":\"é<\"}")]),
            new StoredEndpointStructure(2, [], [], false, "unreadable"),
        ]);

    [Fact]
    public void A_stored_structure_hashes_to_the_value_already_persisted_for_it() =>
        VendorBindingEngine.StructureHashOf(Node)
            .Should().Be("818d5021e7ef5d772c904dac21acaf161f4252fd0f324444b4eddd789b7fafd5");

    [Fact]
    public void A_node_without_a_structure_hashes_to_the_value_already_persisted_for_it() =>
        VendorBindingEngine.StructureHashOf(Node with { EndpointStructure = null })
            .Should().Be("aaf846e84ca94bc2ac6bd70c3efdd84ca49391cddebbcee75f5af6e6a2a593d6");
}
