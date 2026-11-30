using AwesomeAssertions;
using Reeve.Matter.Protocol;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterCommissionFailureTextTests
{
    [Fact]
    public void Every_code_the_adapter_types_gets_text_of_its_own()
    {
        var codes = WireFixtures.Load("commission-error-codes").AsObject().Select(entry => entry.Value!.GetValue<string>()).ToArray();

        var texts = codes.Select(code => MatterCommissionFailureText.For(code, adapterMessage: null)).ToArray();

        texts.Should().NotContainNulls();
        texts.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void A_code_without_text_of_its_own_falls_back_to_the_generic_failure()
    {
        MatterCommissionFailureText.For("commission_failed", "PASE timed out").Should().BeNull();
        MatterCommissionFailureText.For(null, null).Should().BeNull();
    }

    [Fact]
    public void The_adapter_message_follows_the_remedy()
    {
        var text = MatterCommissionFailureText.For(MatterCommissionErrorCodes.DeviceNotFound, "The adapter opened no BLE session.");

        text.Should().EndWith("The adapter reported: The adapter opened no BLE session.");
    }
}
