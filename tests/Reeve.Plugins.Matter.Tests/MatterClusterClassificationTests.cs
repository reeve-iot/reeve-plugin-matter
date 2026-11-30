using AwesomeAssertions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterClusterClassificationTests
{
    [Theory]
    [InlineData(0x1312FC00u)]
    [InlineData(0x1312FC01u)]
    [InlineData(0x1312FFFEu)]
    [InlineData(0x130AFC01u)]
    public void AVendorPrefixedClusterInTheManufacturerSuffixRange_IsManufacturer(uint clusterId)
    {
        MatterClusterClassification.Classify(clusterId).Class
            .Should().Be(MatterClusterClass.Manufacturer);
    }

    [Fact]
    public void TheOwnerComesFromTheTopSixteenBits_NotFromTheDeviceVendor()
    {
        MatterClusterClassification.Classify(0x130AFC01u).OwnerVendorId.Should().Be(0x130A);
    }

    [Fact]
    public void AStandardClusterHasNoOwner()
    {
        MatterClusterClassification.Classify(0x0006u).OwnerVendorId.Should().BeNull();
    }

    [Fact]
    public void ASuffixInRangeWithNoVendorPrefix_IsNotManufacturer()
    {
        MatterClusterClassification.Classify(0xFC01u).Class
            .Should().NotBe(MatterClusterClass.Manufacturer);
    }

    [Fact]
    public void TheReservedSuffixAboveTheManufacturerRange_IsNotManufacturer()
    {
        MatterClusterClassification.Classify(0x1312FFFFu).Class
            .Should().NotBe(MatterClusterClass.Manufacturer);
    }

    [Fact]
    public void AClusterReeveConsumes_IsReportedAsMapped()
    {
        MatterClusterClassification.Classify(MatterClusterMapper.ClusterOnOff).Class
            .Should().Be(MatterClusterClass.StandardMapped);
    }

    [Fact]
    public void AStandardClusterReeveIgnores_IsReportedAsUnmapped()
    {
        MatterClusterClassification.Classify(0x0004u).Class
            .Should().Be(MatterClusterClass.StandardUnmapped);
    }

    [Fact]
    public void TheGlobalAttributeRangeIsRecognised_SoAListCanBeFilteredWithoutDroppingManufacturerAttributes()
    {
        MatterClusterClassification.IsGlobalAttribute(0xFFF8u).Should().BeTrue();
        MatterClusterClassification.IsGlobalAttribute(0xFFFDu).Should().BeTrue();
        MatterClusterClassification.IsGlobalAttribute(0xFFF7u).Should().BeFalse();
        MatterClusterClassification.IsGlobalAttribute(0x13120018u).Should().BeFalse();
    }
}
