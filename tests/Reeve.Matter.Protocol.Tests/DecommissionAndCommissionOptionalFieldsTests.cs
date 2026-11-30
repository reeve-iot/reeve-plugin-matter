using System.Text.Json;
using AwesomeAssertions;
using Reeve.Matter.Protocol;
using Xunit;

namespace Reeve.Matter.Protocol.Tests;

public sealed class DecommissionAndCommissionOptionalFieldsTests
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly Guid FixedCorrelationId = new("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");

    [Fact]
    public void MatterDecommissionResponse_Confirmed_DefaultsToNull()
    {
        var resp = new MatterDecommissionResponse(FixedCorrelationId, Success: true, NodeId: 1UL);
        resp.Confirmed.Should().BeNull(
            because: "Confirmed must default to null so an adapter message may omit it");
    }

    [Fact]
    public void MatterDecommissionResponse_Initiated_DefaultsToNull()
    {
        var resp = new MatterDecommissionResponse(FixedCorrelationId, Success: true, NodeId: 1UL);
        resp.Initiated.Should().BeNull(
            because: "Initiated must default to null so an adapter message may omit it");
    }

    [Fact]
    public void MatterDecommissionResponse_Confirmed_RoundTrip_True()
    {
        var original = new MatterDecommissionResponse(
            FixedCorrelationId, true, 42UL, Confirmed: true);

        var json = JsonSerializer.Serialize(original, JsonOptions);
        var deserialized = JsonSerializer.Deserialize<MatterDecommissionResponse>(json, JsonOptions);

        deserialized.Should().NotBeNull();
        deserialized!.Confirmed.Should().BeTrue(
            because: "Confirmed=true must survive a JSON round-trip");
        deserialized.Initiated.Should().BeNull(
            because: "Initiated was not set and must remain null");
    }

    [Fact]
    public void MatterDecommissionResponse_Initiated_RoundTrip_True()
    {
        var original = new MatterDecommissionResponse(
            FixedCorrelationId, true, 42UL, Initiated: true);

        var json = JsonSerializer.Serialize(original, JsonOptions);
        var deserialized = JsonSerializer.Deserialize<MatterDecommissionResponse>(json, JsonOptions);

        deserialized.Should().NotBeNull();
        deserialized!.Initiated.Should().BeTrue(
            because: "Initiated=true must survive a JSON round-trip");
        deserialized.Confirmed.Should().BeNull(
            because: "Confirmed was not set and must remain null");
    }

    [Fact]
    public void MatterDecommissionResponse_ConfirmedAndInitiated_OmittedFromJson_WhenNull()
    {
        var resp = new MatterDecommissionResponse(FixedCorrelationId, true, 1UL);
        var json = JsonSerializer.Serialize(resp, JsonOptions);

        json.Should().NotContain("confirmed",
            because: "null Confirmed must be omitted (WhenWritingNull)");
        json.Should().NotContain("initiated",
            because: "null Initiated must be omitted (WhenWritingNull)");
    }

    [Fact]
    public void MatterDecommissionResponse_JsonWithoutNewFields_DeserializesWithNullDefaults()
    {
        var withoutField = $@"{{
            ""correlationId"": ""{FixedCorrelationId}"",
            ""success"": true,
            ""nodeId"": 7
        }}";

        var deserialized = JsonSerializer.Deserialize<MatterDecommissionResponse>(withoutField, JsonOptions);

        deserialized.Should().NotBeNull();
        deserialized!.Success.Should().BeTrue();
        deserialized.NodeId.Should().Be(7UL);
        deserialized.Confirmed.Should().BeNull(
            because: "a message without confirmed field must deserialize with null");
        deserialized.Initiated.Should().BeNull(
            because: "a message without initiated field must deserialize with null");
    }

    [Fact]
    public void MatterClusterReadResponse_AttributeStatusesJson_DefaultsToNull()
    {
        var resp = new MatterClusterReadResponse(FixedCorrelationId, true, 1UL, 0, 0x0028u);
        resp.AttributeStatusesJson.Should().BeNull(
            because: "AttributeStatusesJson must default to null");
    }

    [Fact]
    public void MatterClusterReadResponse_AttributeStatusesJson_RoundTrip()
    {
        const string statusesJson = "{\"5\":\"UNSUPPORTED_ATTRIBUTE\"}";
        var original = new MatterClusterReadResponse(
            FixedCorrelationId, true, 1UL, 0, 0x0028u, AttributeStatusesJson: statusesJson);

        var json = JsonSerializer.Serialize(original, JsonOptions);
        var deserialized = JsonSerializer.Deserialize<MatterClusterReadResponse>(json, JsonOptions);

        deserialized.Should().NotBeNull();
        deserialized!.AttributeStatusesJson.Should().Be(statusesJson,
            because: "AttributeStatusesJson must survive a JSON round-trip");
    }

    [Fact]
    public void MatterClusterReadResponse_AttributeStatusesJson_OmittedFromJson_WhenNull()
    {
        var resp = new MatterClusterReadResponse(FixedCorrelationId, true, 1UL, 0, 0x0028u);
        var json = JsonSerializer.Serialize(resp, JsonOptions);

        json.Should().NotContain("attributeStatusesJson",
            because: "null AttributeStatusesJson must be omitted (WhenWritingNull)");
    }

    [Fact]
    public void MatterClusterReadResponse_JsonWithoutAttributeStatuses_DeserializesWithNull()
    {
        var withoutField = $@"{{
            ""correlationId"": ""{FixedCorrelationId}"",
            ""success"": true,
            ""nodeId"": 1,
            ""endpointId"": 0,
            ""clusterId"": 40,
            ""attributeValuesJson"": ""some-values""
        }}";

        var deserialized = JsonSerializer.Deserialize<MatterClusterReadResponse>(withoutField, JsonOptions);

        deserialized.Should().NotBeNull();
        deserialized!.AttributeStatusesJson.Should().BeNull(
            because: "a message without attributeStatusesJson must deserialize with null");
        deserialized.AttributeValuesJson.Should().NotBeNull();
    }

    [Fact]
    public void MatterCommissionRequest_WifiSsid_DefaultsToNull()
    {
        var req = new MatterCommissionRequest(FixedCorrelationId, "MT:abc123");
        req.WifiSsid.Should().BeNull(
            because: "WifiSsid must default to null");
    }

    [Fact]
    public void MatterCommissionRequest_WifiPassphrase_DefaultsToNull()
    {
        var req = new MatterCommissionRequest(FixedCorrelationId, "MT:abc123");
        req.WifiPassphrase.Should().BeNull(
            because: "WifiPassphrase must default to null");
    }

    [Fact]
    public void MatterCommissionRequest_WifiSsid_RoundTrip()
    {
        var original = new MatterCommissionRequest(
            FixedCorrelationId, "MT:abc123", WifiSsid: "MyHomeWifi");

        var json = JsonSerializer.Serialize(original, JsonOptions);
        var deserialized = JsonSerializer.Deserialize<MatterCommissionRequest>(json, JsonOptions);

        deserialized.Should().NotBeNull();
        deserialized!.WifiSsid.Should().Be("MyHomeWifi",
            because: "WifiSsid must survive a JSON round-trip");
        deserialized.WifiPassphrase.Should().BeNull();
    }

    [Fact]
    public void MatterCommissionRequest_WifiPassphrase_RoundTrip()
    {
        var original = new MatterCommissionRequest(
            FixedCorrelationId, "MT:abc123", WifiSsid: "HomeWifi", WifiPassphrase: "secret123");

        var json = JsonSerializer.Serialize(original, JsonOptions);
        var deserialized = JsonSerializer.Deserialize<MatterCommissionRequest>(json, JsonOptions);

        deserialized.Should().NotBeNull();
        deserialized!.WifiSsid.Should().Be("HomeWifi");
        deserialized.WifiPassphrase.Should().Be("secret123",
            because: "WifiPassphrase must survive a JSON round-trip");
    }

    [Fact]
    public void MatterCommissionRequest_WifiFields_OmittedFromJson_WhenNull()
    {
        var req = new MatterCommissionRequest(FixedCorrelationId, "MT:abc123");
        var json = JsonSerializer.Serialize(req, JsonOptions);

        json.Should().NotContain("wifiSsid",
            because: "null WifiSsid must be omitted (WhenWritingNull)");
        json.Should().NotContain("wifiPassphrase",
            because: "null WifiPassphrase must be omitted (WhenWritingNull)");
    }

    [Fact]
    public void MatterCommissionRequest_JsonWithoutWifiFields_Deserializes()
    {
        var withoutField = $@"{{
            ""correlationId"": ""{FixedCorrelationId}"",
            ""setupPayload"": ""MT:abc123""
        }}";

        var deserialized = JsonSerializer.Deserialize<MatterCommissionRequest>(withoutField, JsonOptions);

        deserialized.Should().NotBeNull();
        deserialized!.SetupPayload.Should().Be("MT:abc123");
        deserialized.WifiSsid.Should().BeNull(
            because: "a message without wifiSsid must deserialize with null");
        deserialized.WifiPassphrase.Should().BeNull(
            because: "a message without wifiPassphrase must deserialize with null");
    }

    [Fact]
    public void MatterDecommissionResponse_ExistingFields_StillRoundTrip()
    {
        var original = new MatterDecommissionResponse(
            FixedCorrelationId, false, 99UL, ErrorCode: "E_BUSY", ErrorMessage: "device busy");

        var json = JsonSerializer.Serialize(original, JsonOptions);
        var deserialized = JsonSerializer.Deserialize<MatterDecommissionResponse>(json, JsonOptions);

        deserialized.Should().NotBeNull();
        deserialized!.CorrelationId.Should().Be(FixedCorrelationId);
        deserialized.Success.Should().BeFalse();
        deserialized.NodeId.Should().Be(99UL);
        deserialized.ErrorCode.Should().Be("E_BUSY");
        deserialized.ErrorMessage.Should().Be("device busy");
        deserialized.Confirmed.Should().BeNull();
        deserialized.Initiated.Should().BeNull();
    }
}
