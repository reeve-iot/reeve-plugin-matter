using AwesomeAssertions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterSetupCodeValidationTests
{
    [Theory]
    [InlineData("34970112332")]
    [InlineData("123456789012345678901")]
    public void ValidateManualCode_ValidCode_ReturnsTrue(string code)
        => MatterSetupCodeHelpers.ValidateManualCode(code).Should().BeTrue();

    [Theory]
    [InlineData("34970112333")]
    [InlineData("34970112323")]
    public void ValidateManualCode_CorruptedValidCode_ReturnsFalse(string code)
        => MatterSetupCodeHelpers.ValidateManualCode(code).Should().BeFalse();

    [Theory]
    [InlineData("3497011233")]
    [InlineData("349701123329")]
    [InlineData("3497011233A")]
    [InlineData("")]
    public void ValidateManualCode_WrongLengthOrNonDecimal_ReturnsFalse(string code)
        => MatterSetupCodeHelpers.ValidateManualCode(code).Should().BeFalse();

    [Theory]
    [InlineData("MT:AAABBBCCCDDDEEE")]
    [InlineData("MT:abc123")]
    public void IsValidSetupPayload_QrCode_IsAcceptedWithoutVerhoeff(string qr)
        => MatterSetupCodeHelpers.IsValidSetupPayload(qr).Should().BeTrue();

    [Fact]
    public void IsValidSetupPayload_ValidManualCode_ReturnsTrue()
        => MatterSetupCodeHelpers.IsValidSetupPayload("34970112332").Should().BeTrue();

    [Fact]
    public void IsValidSetupPayload_MistypedManualCode_ReturnsFalse()
        => MatterSetupCodeHelpers.IsValidSetupPayload("34970112333").Should().BeFalse();

    [Fact]
    public void IsValidSetupPayload_TrimsSurroundingWhitespace()
        => MatterSetupCodeHelpers.IsValidSetupPayload("  34970112332  ").Should().BeTrue();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("SECRET-12345678901")]
    public void IsValidSetupPayload_NullOrGarbage_ReturnsFalse(string? code)
        => MatterSetupCodeHelpers.IsValidSetupPayload(code).Should().BeFalse();
}
