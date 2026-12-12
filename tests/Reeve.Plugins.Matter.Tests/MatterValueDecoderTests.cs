using System.Globalization;
using AwesomeAssertions;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterValueDecoderTests
{
    private const uint Thermostat = 0x0201;
    private const uint GeneralDiagnostics = 0x0033;
    private const uint OperationalCredentials = 0x003E;
    private const uint AccessControl = 0x001F;
    private const uint BasicInformation = 0x0028;

    private static MatterDisplayRow Shown(uint cluster, uint attribute, string json)
    {
        var row = MatterValueDecoder.Decode(cluster, attribute, json);
        row.Should().NotBeNull($"{cluster:X4}/{attribute:X4} = {json} is on the allowlist");
        return row!;
    }

    [Fact]
    public void ATemperatureReadsInDegreesFromHundredths()
    {
        var row = Shown(Thermostat, 0, "2632");

        row.Value.Should().Be("26.32 °C");
        row.Raw.Should().Be("2632");
    }

    [Theory]
    [InlineData("0", "Inactive")]
    [InlineData("1", "Active")]
    public void AnEnumDeclaredOnTheAttributeItselfReadsAsItsMemberName(string json, string expected)
    {
        Shown(0x0300, 0x4002, json).Value.Should().Be(expected);
    }

    [Theory]
    [InlineData(16u, "10", "1 °C")]
    [InlineData(16u, "-15", "-1.5 °C")]
    [InlineData(25u, "25", "2.5 °C")]
    [InlineData(52u, "35", "3.5 °C")]
    [InlineData(54u, "255", "25.5 °C")]
    [InlineData(55u, "5", "0.5 °C")]
    [InlineData(58u, "25", "2.5 °C")]
    public void AThermostatTenthDegreeValueReadsInDegreesFromTenths(uint attribute, string json, string expected)
    {
        Shown(Thermostat, attribute, json).Value.Should().Be(expected);
    }

    [Fact]
    public void ATenthDegreeAndAHundredthDegreeAttributeReadTheSameNumberTenTimesApart()
    {
        Shown(Thermostat, 16, "100").Value.Should().Be("10 °C");
        Shown(Thermostat, 0, "100").Value.Should().Be("1 °C");
    }

    [Fact]
    public void AnAlarmBitmapADerivedClusterDeclaresReadsAsItsNamedBits()
    {
        const uint temperatureAlarm = 0x0064;

        Shown(temperatureAlarm, 2, "5").Value.Should().Be("Critical over temperature alarm, Minor over temperature alarm");
    }

    [Fact]
    public void OnlyTextTheDeviceWordedIsMarkedAsDeviceText()
    {
        Shown(BasicInformation, 1, "\"Acme\"").DeviceText.Should().BeTrue();
        Shown(Thermostat, 0, "2632").DeviceText.Should().BeFalse();
        Shown(Thermostat, 28, "4").DeviceText.Should().BeFalse();
    }

    [Fact]
    public void AnAttributeNameIsHumanizedFromItsModelName()
    {
        Shown(Thermostat, 18, "2100").Name.Should().Be("Occupied heating setpoint");
        Shown(Thermostat, 0, "2100").Name.Should().Be("Local temperature");
    }

    [Fact]
    public void AnEnumReadsAsItsValueName()
    {
        Shown(Thermostat, 28, "4").Value.Should().Be("Heat");
        Shown(GeneralDiagnostics, 4, "1").Value.Should().Be("Power on reboot");
    }

    [Fact]
    public void AnEnumValueTheModelDoesNotKnowReadsAsUnknownWithItsNumber()
    {
        Shown(Thermostat, 28, "99").Value.Should().Be("Unknown (99)");
    }

    [Fact]
    public void AFeatureMapReadsAsTheNamedFeaturesItSets()
    {
        Shown(Thermostat, 0xFFFC, "1").Value.Should().Be("Heating");
        Shown(Thermostat, 0xFFFC, "5").Value.Should().Be("Heating, Occupancy");
        Shown(Thermostat, 0xFFFC, "0").Value.Should().Be("none");
    }

    [Fact]
    public void ABitmapReadsAsTheNamesOfTheBitsSet()
    {
        Shown(Thermostat, 41, "5").Value.Should().Be("Heat, Fan");
        Shown(Thermostat, 41, "0").Value.Should().Be("none");
    }

    [Fact]
    public void ABitTheModelDoesNotNameReadsAsBitAndItsIndex()
    {
        Shown(Thermostat, 41, "129").Value.Should().Be("Heat, bit 7");
        Shown(Thermostat, 0xFFFC, "1048576").Value.Should().Be("bit 20");
    }

    [Fact]
    public void AMultiBitFieldInABitmapReadsAsItsNameAndNumber()
    {
        Shown(Thermostat, 9, "18").Value.Should().Be("Cooling stage 2, Heating is heat pump");
        Shown(Thermostat, 9, "16").Value.Should().Be("Heating is heat pump");
    }

    [Fact]
    public void AHumidityReadsInPercentFromHundredths()
    {
        Shown(0x0405, 0, "3890").Value.Should().Be("38.9 %");
    }

    [Fact]
    public void AnUptimeReadsAsADuration()
    {
        Shown(GeneralDiagnostics, 2, "1735").Value.Should().Be("28 min 55 s");
        Shown(GeneralDiagnostics, 2, "0").Value.Should().Be("0 s");
        Shown(GeneralDiagnostics, 2, "90061").Value.Should().Be("1 d 1 h 1 min 1 s");
        Shown(GeneralDiagnostics, 2, "3600").Value.Should().Be("1 h");
    }

    [Fact]
    public void ATimestampCountsFromTheUnixEpochTheAdapterDelivers()
    {
        Shown(Thermostat, 50, "946771200").Value.Should().Be("2000-01-02 00:00:00 UTC");
        Shown(0x0038, 0, "946684801000000").Value.Should().Be("2000-01-01 00:00:01 UTC");
    }

    [Fact]
    public void AnImpossibleTimestampFallsBackToItsNumber()
    {
        Shown(0x0038, 0, "18446744073709551615").Value.Should().Be("18446744073709551615");
    }

    [Theory]
    [InlineData("30001", "1000 lx")]
    [InlineData("1", "1 lx")]
    [InlineData("0", "too low to measure")]
    public void AnIlluminanceDecodesTheLogEncodingOfLux(string json, string expected)
    {
        Shown(0x0400, 0, json).Value.Should().Be(expected);
    }

    [Fact]
    public void PressureReadsInHectopascalAndFlowInCubicMetresPerHour()
    {
        Shown(0x0403, 0, "1013").Value.Should().Be("1013 hPa");
        Shown(0x0404, 0, "25").Value.Should().Be("2.5 m³/h");
    }

    [Fact]
    public void ABatteryPercentIsInHalfPercents()
    {
        Shown(0x002F, 12, "200").Value.Should().Be("100 %");
        Shown(0x002F, 12, "155").Value.Should().Be("77.5 %");
    }

    [Fact]
    public void ElectricalQuantitiesReadFromMilliUnits()
    {
        Shown(0x0090, 8, "1500").Value.Should().Be("1.5 W");
        Shown(0x0090, 4, "230000").Value.Should().Be("230 V");
    }

    [Fact]
    public void ANullReadsAsUnknownWhateverTheKind()
    {
        Shown(Thermostat, 0, "null").Value.Should().Be("unknown");
        Shown(Thermostat, 28, "null").Value.Should().Be("unknown");
        Shown(Thermostat, 41, "null").Value.Should().Be("unknown");
        Shown(Thermostat, 0, "null").Raw.Should().Be("null");
    }

    [Fact]
    public void ABooleanReadsAsYesOrNo()
    {
        Shown(BasicInformation, 17, "true").Value.Should().Be("yes");
        Shown(BasicInformation, 17, "false").Value.Should().Be("no");
        Shown(BasicInformation, 17, "true").Raw.Should().Be("true");
    }

    [Fact]
    public void TextReadsAsItselfAndALongTextIsCut()
    {
        var row = Shown(BasicInformation, 1, "\"Acme\"");
        row.Value.Should().Be("Acme");
        row.Raw.Should().Be("\"Acme\"");

        var long300 = new string('x', 300);
        var cut = Shown(BasicInformation, 1, $"\"{long300}\"");
        cut.Value.Length.Should().BeLessThan(250);
        cut.Value.Should().EndWith("…");
        cut.Raw.Length.Should().BeLessThan(250);
    }

    [Fact]
    public void AListOfEnumsReadsAsTheirNames()
    {
        Shown(GeneralDiagnostics, 5, "[1,2]").Value.Should().Be("Radio, Sensor");
        Shown(GeneralDiagnostics, 5, "[]").Value.Should().Be("none");
    }

    [Fact]
    public void AListIsCutAtTenEntriesAndSaysHowManyMore()
    {
        var twelve = "[" + string.Join(",", Enumerable.Repeat("1", 12)) + "]";

        Shown(GeneralDiagnostics, 5, twelve).Value.Should()
            .Be(string.Join(", ", Enumerable.Repeat("Radio", 10)) + ", +2 more");
    }

    [Fact]
    public void ANumberIsFormattedWithTheInvariantCulture()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("pl-PL");
            Shown(Thermostat, 0, "2632").Value.Should().Be("26.32 °C");
            Shown(Thermostat, 0, "-550").Value.Should().Be("-5.5 °C");
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(1u)]
    [InlineData(2u)]
    [InlineData(3u)]
    [InlineData(4u)]
    [InlineData(0xFFFCu)]
    [InlineData(0xFFFDu)]
    public void NoAccessControlAttributeIsShown(uint attribute)
    {
        MatterValueDecoder.Decode(AccessControl, attribute, "[{\"privilege\":5,\"subjects\":[112233]}]").Should().BeNull();
        MatterValueDecoder.Decode(AccessControl, attribute, "4").Should().BeNull();
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(1u)]
    [InlineData(2u)]
    [InlineData(0xFFFCu)]
    public void NoGroupKeyManagementAttributeIsShown(uint attribute)
    {
        MatterValueDecoder.Decode(0x003F, attribute, "3").Should().BeNull();
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(1u)]
    [InlineData(4u)]
    [InlineData(9999u)]
    public void CertificatesAndFabricRecordsAreNeverShown(uint attribute)
    {
        MatterValueDecoder.Decode(OperationalCredentials, attribute, "[\"3082010a0282010100\"]").Should().BeNull();
        MatterValueDecoder.Decode(OperationalCredentials, attribute, "\"3082010a0282010100\"").Should().BeNull();
    }

    [Fact]
    public void TheFabricCountersOfOperationalCredentialsAreShown()
    {
        Shown(OperationalCredentials, 3, "2").Name.Should().Be("Commissioned fabrics");
        Shown(OperationalCredentials, 3, "2").Value.Should().Be("2");
    }

    [Fact]
    public void AnOctetStringAttributeIsNeverShown()
    {
        MatterValueDecoder.Decode(Thermostat, 78, "\"0a0b0c\"").Should().BeNull();
    }

    [Fact]
    public void AListOfRecordsIsNeverShown()
    {
        MatterValueDecoder.Decode(Thermostat, 80, "[{\"presetHandle\":\"01\",\"name\":\"Home\"}]").Should().BeNull();
    }

    [Fact]
    public void AnAttributeListIsNeverShown()
    {
        MatterValueDecoder.Decode(Thermostat, 0xFFFB, "[0,1,2]").Should().BeNull();
        MatterValueDecoder.Decode(Thermostat, 0xFFF9, "[0,1,2]").Should().BeNull();
    }

    [Fact]
    public void AnUnknownClusterOrAttributeIsHidden()
    {
        MatterValueDecoder.Decode(0x0FFF, 0, "1").Should().BeNull();
        MatterValueDecoder.Decode(Thermostat, 0x7777, "1").Should().BeNull();
    }

    [Fact]
    public void AManufacturerClusterIsHidden()
    {
        MatterValueDecoder.Decode(0x130AFC01u, 0, "1").Should().BeNull();
    }

    [Theory]
    [InlineData("{\"a\":1}")]
    [InlineData("[1,2]")]
    [InlineData("\"3082010a\"")]
    [InlineData("true")]
    [InlineData("")]
    [InlineData("not json")]
    public void AValueOfTheWrongShapeForItsKindIsHiddenNotShownRaw(string json)
    {
        MatterValueDecoder.Decode(Thermostat, 0, json).Should().BeNull();
    }

    [Theory]
    [InlineData("\"x\"")]
    [InlineData("1.5")]
    [InlineData("{\"a\":1}")]
    [InlineData("-1")]
    public void AnEnumOrBitmapNeedsAnIntegerNumber(string json)
    {
        MatterValueDecoder.Decode(Thermostat, 28, json).Should().BeNull();
        MatterValueDecoder.Decode(Thermostat, 41, json).Should().BeNull();
    }

    [Fact]
    public void AListWithOneElementOfTheWrongShapeIsHiddenWhole()
    {
        MatterValueDecoder.Decode(GeneralDiagnostics, 5, "[1,{\"a\":2}]").Should().BeNull();
        MatterValueDecoder.Decode(GeneralDiagnostics, 5, "1").Should().BeNull();
    }

    [Fact]
    public void ATextAttributeDoesNotAcceptAStructure()
    {
        MatterValueDecoder.Decode(BasicInformation, 1, "{\"a\":1}").Should().BeNull();
        MatterValueDecoder.Decode(BasicInformation, 1, "12").Should().BeNull();
    }

    [Fact]
    public void ClusterAndDeviceTypeNamesAreHumanized()
    {
        MatterValueDecoder.ClusterDisplayName(Thermostat).Should().Be("Thermostat");
        MatterValueDecoder.ClusterDisplayName(0x0405).Should().Be("Relative humidity measurement");
        MatterValueDecoder.DeviceTypeDisplayName(22).Should().Be("Root node");
        MatterValueDecoder.DeviceTypeDisplayName(769).Should().Be("Thermostat");
    }

    [Fact]
    public void AClusterOrDeviceTypeTheModelDoesNotKnowHasNoName()
    {
        MatterValueDecoder.ClusterDisplayName(0x0FFF).Should().BeNull();
        MatterValueDecoder.DeviceTypeDisplayName(0xFFFF).Should().BeNull();
    }

    [Fact]
    public void TheExcludedClustersHaveNoNameEither()
    {
        MatterValueDecoder.ClusterDisplayName(AccessControl).Should().BeNull();
        MatterValueDecoder.ClusterDisplayName(0x003F).Should().BeNull();
    }

    [Fact]
    public void IsShownAgreesWithDecode()
    {
        MatterValueDecoder.IsShown(Thermostat, 0).Should().BeTrue();
        MatterValueDecoder.IsShown(Thermostat, 78).Should().BeFalse();
        MatterValueDecoder.IsShown(AccessControl, 0).Should().BeFalse();
        MatterValueDecoder.IsShown(OperationalCredentials, 0).Should().BeFalse();
    }

    [Theory]
    [InlineData("OccupiedHeatingSetpoint", "Occupied heating setpoint")]
    [InlineData("HVACSystemType", "HVAC system type")]
    [InlineData("UpTime", "Up time")]
    [InlineData("Heat", "Heat")]
    [InlineData("PIRNonTrigger", "PIR non trigger")]
    [InlineData("Wi-Fi", "Wi-Fi")]
    [InlineData("Ipv6Addresses", "Ipv6 addresses")]
    public void HumanizingSplitsCamelCaseAndKeepsAcronyms(string name, string expected)
    {
        MatterNames.Humanize(name).Should().Be(expected);
    }
}
