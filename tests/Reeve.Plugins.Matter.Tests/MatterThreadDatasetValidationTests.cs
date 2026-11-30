using AwesomeAssertions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterThreadDatasetValidationTests
{
    [Fact]
    public void Dataset_with_key_extended_pan_id_and_valid_channel_yields_mesh_identity()
    {
        const string dataset = "000300000F020801020304050607080510000102030405060708090A0B0C0D0E0F03044E657374";

        var identity = MatterThreadDatasetTlv.ValidateAndReadIdentity(dataset);

        identity.Should().NotBeNull();
        identity!.NetworkName.Should().Be("Nest");
        identity.ExtendedPanId.Should().Be("0102030405060708");
    }

    [Theory]
    [InlineData("000300000F0208010203040506070803044E657374")]
    [InlineData("000300000F02080102030405060708050F000102030405060708090A0B0C0D0E03044E657374")]
    [InlineData("000300000F0510000102030405060708090A0B0C0D0E0F03044E657374")]
    [InlineData("000300000F020701020304050607080510000102030405060708090A0B0C0D0E0F03044E657374")]
    [InlineData("000301000F020801020304050607080510000102030405060708090A0B0C0D0E0F03044E657374")]
    [InlineData("000300001B020801020304050607080510000102030405060708090A0B0C0D0E0F03044E657374")]
    [InlineData("000300000F020801020304050607080510000102030405060708090A0B0C0D0E0F03044E657374FF")]
    public void Missing_or_malformed_required_dataset_fields_are_rejected(string dataset)
    {
        MatterThreadDatasetTlv.ValidateAndReadIdentity(dataset).Should().BeNull();
    }
}
