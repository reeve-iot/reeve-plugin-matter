using AwesomeAssertions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterManufacturerProbeTests
{
    private const string VendorClusterJson = """
        {
          "65531": [1, 2, 65528, 65529, 65531, 65532, 65533],
          "65529": [0, 1],
          "65528": [2],
          "65532": 3,
          "65533": 1,
          "1": 4,
          "2": 7
        }
        """;

    [Fact]
    public void TheAttributeListComesFromTheClusterOwnGlobalAttribute()
    {
        var probe = MatterManufacturerProbe.Parse(0x1312FC01u, VendorClusterJson);

        probe!.AttributeIds.Should().Contain(new uint[] { 1, 2 });
    }

    [Fact]
    public void TheCommandListsAreReadSeparately_BecauseAcceptedAndGeneratedMeanDifferentThings()
    {
        var probe = MatterManufacturerProbe.Parse(0x1312FC01u, VendorClusterJson);

        probe!.AcceptedCommandIds.Should().Equal(new uint[] { 0u, 1u });
        probe!.GeneratedCommandIds.Should().Equal(new uint[] { 2u });
    }

    [Fact]
    public void ValuesCarryTheVendorAttributesAndNotTheGlobalOnes()
    {
        var probe = MatterManufacturerProbe.Parse(0x1312FC01u, VendorClusterJson);

        probe!.AttributeValuesJson.Should().NotBeNull();
        probe!.AttributeValuesJson.Should().Contain("\"1\"").And.Contain("\"2\"");
        probe!.AttributeValuesJson.Should().NotContain("65533", "a cluster revision is not a vendor value");
        probe!.AttributeValuesJson.Should().NotContain("65531");
    }

    [Fact]
    public void AManufacturerAttributeIdSurvives_BecauseFilteringIsByRangeNotByMagnitude()
    {
        var json = """{"65531":[320012312],"320012312":11}""";

        var probe = MatterManufacturerProbe.Parse(0x1312FC01u, json);

        probe!.AttributeIds.Should().Contain(320012312u);
        probe!.AttributeValuesJson.Should().Contain("320012312");
    }

    [Fact]
    public void WithNoAttributeListTheObservedKeysStandIn_SoAClusterStillDescribesItself()
    {
        var probe = MatterManufacturerProbe.Parse(0x1312FC01u, """{"4":9,"65533":1}""");

        probe!.AttributeIds.Should().Equal(new uint[] { 4u });
    }

    [Fact]
    public void AClusterThatDidNotAnswer_YieldsNothingRatherThanAnEmptyClaim()
    {
        MatterManufacturerProbe.Parse(0x1312FC01u, null).Should().BeNull();
        MatterManufacturerProbe.Parse(0x1312FC01u, "{}").Should().BeNull();
        MatterManufacturerProbe.Parse(0x1312FC01u, "not json").Should().BeNull();
    }

    [Fact]
    public void AnOversizedValueBlobIsDroppedWholeRatherThanTruncatedIntoBrokenJson()
    {
        var big = new string('x', MatterManufacturerProbe.MaxValueBytes + 10);
        var probe = MatterManufacturerProbe.Parse(0x1312FC01u, $$"""{"1":"{{big}}"}""");

        probe.Should().NotBeNull();
        probe!.AttributeIds.Should().Equal(new uint[] { 1u });
        probe!.AttributeValuesJson.Should().BeNull("half a JSON document is worse than none");
    }
}
