using AwesomeAssertions;
using Reeve.Matter.Protocol;
using Xunit;

namespace Reeve.Matter.Protocol.Tests;

public sealed class SecretRecordToStringTests
{
    [Fact]
    public void A_commission_request_prints_neither_its_setup_code_nor_its_wifi_passphrase()
    {
        var request = new MatterCommissionRequest(
            Guid.NewGuid(), "MT:Y.K9042C00KA0648G00", NodeLabel: "Kitchen", WifiSsid: "home",
            WifiPassphrase: "hunter2pass");

        var text = request.ToString();

        text.Should().NotContain("MT:Y.K9042C00KA0648G00").And.NotContain("hunter2pass");
        text.Should().Contain("REDACTED").And.Contain("Kitchen").And.Contain("home");
    }

    [Fact]
    public void A_commission_request_without_wifi_says_so()
    {
        new MatterCommissionRequest(Guid.NewGuid(), "34970112332").ToString()
            .Should().Contain("WifiPassphrase = null").And.NotContain("34970112332");
    }

    [Fact]
    public void An_opened_commissioning_window_prints_neither_of_its_pairing_codes()
    {
        var response = new MatterOpenCommissioningWindowResponse(
            Guid.NewGuid(), true, ManualCode: "34970112332", QrCode: "MT:Y.K9042C00KA0648G00", Discriminator: 3840);

        var text = response.ToString();

        text.Should().NotContain("34970112332").And.NotContain("MT:Y.K9042C00KA0648G00");
        text.Should().Contain("REDACTED").And.Contain("3840");
    }
}
