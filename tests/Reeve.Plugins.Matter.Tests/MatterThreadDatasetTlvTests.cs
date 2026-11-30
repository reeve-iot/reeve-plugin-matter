using AwesomeAssertions;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterThreadDatasetTlvTests
{
    private const string Valid =
        "0e080000000000010000000300001935060004001fffe0020811111111222222220708fd00000000000000051000112233445566778899aabbccddeeff030f4f70656e5468726561642d31323334010212340c0402a0f7f8";

    [Fact]
    public void Reads_the_network_name_whatever_the_case_of_the_hex() =>
        MatterThreadDatasetTlv.NetworkNameOf(Valid.ToUpperInvariant()).Should().Be("OpenThread-1234");

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("zz")]
    [InlineData("030f4f70")]
    [InlineData("0e080000000000010000")]
    [InlineData("0300")]
    public void Answers_null_rather_than_throwing_for_what_it_cannot_read(string? hex) =>
        MatterThreadDatasetTlv.NetworkNameOf(hex).Should().BeNull();

    [Fact]
    public void Reads_the_active_timestamp_of_a_dataset_that_has_one()
    {
        MatterThreadDatasetTlv.ActiveTimestampOf(Valid).Should().Be(new ThreadActiveTimestamp(1, 0, false));
        MatterThreadDatasetTlv.ActiveTimestampOf("0e080000000000050003").Should().Be(new ThreadActiveTimestamp(5, 1, true));
        MatterThreadDatasetTlv.ActiveTimestampOf("0e08ffffffffffffffff").Should().Be(new ThreadActiveTimestamp(0xFFFFFFFFFFFF, 0x7FFF, true));
    }

    [Fact]
    public void Reads_the_active_timestamp_after_and_inside_extended_length_TLVs()
    {
        MatterThreadDatasetTlv.ActiveTimestampOf("0aff0002abcd" + "0e080000000000050003").Should().Be(new ThreadActiveTimestamp(5, 1, true));
        MatterThreadDatasetTlv.ActiveTimestampOf("0eff00080000000000050003").Should().Be(new ThreadActiveTimestamp(5, 1, true));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("zz")]
    [InlineData("0e0800000000000100")]
    [InlineData("0e0400000001")]
    [InlineData("0300")]
    [InlineData("0e080000000000050003" + "0")]
    [InlineData("0eff0008000000000005")]
    [InlineData("0eff00")]
    [InlineData("0e08000000000001000003")]
    public void Answers_null_for_a_dataset_without_a_readable_active_timestamp(string? hex) =>
        MatterThreadDatasetTlv.ActiveTimestampOf(hex).Should().BeNull();

    [Fact]
    public void Orders_timestamps_by_seconds_then_ticks_then_the_authoritative_bit()
    {
        var ordered = new[]
        {
            new ThreadActiveTimestamp(1, 0, false), new ThreadActiveTimestamp(1, 0, true), new ThreadActiveTimestamp(1, 5, false),
            new ThreadActiveTimestamp(1, 5, true), new ThreadActiveTimestamp(2, 0, false),
        };

        for (var i = 0; i < ordered.Length; i++)
        for (var j = 0; j < ordered.Length; j++)
            Math.Sign(ordered[i].CompareTo(ordered[j])).Should().Be(Math.Sign(i.CompareTo(j)), $"{ordered[i]} against {ordered[j]}");
        (ordered[0] < ordered[4]).Should().BeTrue();
        (ordered[4] > ordered[3]).Should().BeTrue();
    }

    [Fact]
    public void Decodes_the_advertised_value_and_refuses_anything_that_is_not_eight_bytes_of_hex()
    {
        ThreadActiveTimestamp.FromHex("0000000001230065").Should().Be(new ThreadActiveTimestamp(0x123, 0x32, true));
        ThreadActiveTimestamp.FromHex("00000000012300").Should().BeNull();
        ThreadActiveTimestamp.FromHex("000000000123006x").Should().BeNull();
        ThreadActiveTimestamp.FromHex(null).Should().BeNull();
    }
}
