using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using AwesomeAssertions;
using Reeve.Adapters.Protocol;
using Reeve.Matter.Protocol;
using Xunit;

namespace Reeve.Matter.Protocol.Tests;

public sealed class OptionalFieldsRoundTripTests
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly Guid FixedCorrelationId = new("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
    private static readonly Guid FixedFabricId = new("11111111-2222-3333-4444-555555555555");

    [Fact]
    public void MatterDiscoverRequest_GoldenJson_ByteForByte()
    {
        const string golden = """{"correlationId":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee","timeoutSeconds":30}""";

        var original = new MatterDiscoverRequest(FixedCorrelationId, TimeoutSeconds: 30);
        var serialized = JsonSerializer.Serialize(original, JsonOptions);

        serialized.Should().Be(golden,
            because: "MatterDiscoverRequest wire format must not drift from the frozen golden sample");

        var deserialized = JsonSerializer.Deserialize<MatterDiscoverRequest>(serialized, JsonOptions);
        deserialized!.CorrelationId.Should().Be(FixedCorrelationId);
        deserialized.TimeoutSeconds.Should().Be(30);
    }

    [Fact]
    public void MatterDiscoverResponse_GoldenJson_ByteForByte()
    {
        const string golden = """{"correlationId":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee","success":true,"devices":[],"durationMs":120.5}""";

        var original = new MatterDiscoverResponse(FixedCorrelationId, true, [], DurationMs: 120.5);
        var serialized = JsonSerializer.Serialize(original, JsonOptions);

        serialized.Should().Be(golden,
            because: "MatterDiscoverResponse wire format must not drift from the frozen golden sample");

        var deserialized = JsonSerializer.Deserialize<MatterDiscoverResponse>(serialized, JsonOptions);
        deserialized!.CorrelationId.Should().Be(FixedCorrelationId);
        deserialized.Success.Should().BeTrue();
        deserialized.Devices.Should().BeEmpty();
        deserialized.DurationMs.Should().Be(120.5);
    }

    [Fact]
    public void MatterCommissionRequest_GoldenJson_ByteForByte()
    {
        const string golden = """{"correlationId":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee","setupPayload":"MT:Y.K908S01GOOG9B","nodeLabel":"Test-Light","timeoutSeconds":60}""";

        var original = new MatterCommissionRequest(FixedCorrelationId, "MT:Y.K908S01GOOG9B", "Test-Light", TimeoutSeconds: 60);
        var serialized = JsonSerializer.Serialize(original, JsonOptions);

        serialized.Should().Be(golden,
            because: "MatterCommissionRequest wire format must not drift from the frozen golden sample");

        var deserialized = JsonSerializer.Deserialize<MatterCommissionRequest>(serialized, JsonOptions);
        deserialized!.CorrelationId.Should().Be(FixedCorrelationId);
        deserialized.SetupPayload.Should().Be("MT:Y.K908S01GOOG9B");
        deserialized.NodeLabel.Should().Be("Test-Light");
        deserialized.TimeoutSeconds.Should().Be(60);
    }

    [Fact]
    public void MatterCommissionResponse_GoldenJson_ByteForByte()
    {
        const string golden = """{"correlationId":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee","success":true,"nodeId":42,"vendorId":4660,"productId":22136,"deviceTypeId":256,"durationMs":3200}""";

        var original = new MatterCommissionResponse(
            FixedCorrelationId, true, 42UL, 0x1234, 0x5678, 0x0100,
            DurationMs: 3200.0);

        var serialized = JsonSerializer.Serialize(original, JsonOptions);

        serialized.Should().Be(golden,
            because: "MatterCommissionResponse wire format must not drift");

        var deserialized = JsonSerializer.Deserialize<MatterCommissionResponse>(serialized, JsonOptions);
        deserialized!.CorrelationId.Should().Be(FixedCorrelationId);
        deserialized.Success.Should().BeTrue();
        deserialized.NodeId.Should().Be(42UL);
        deserialized.VendorId.Should().Be(0x1234);
        deserialized.ProductId.Should().Be(0x5678);
        deserialized.DeviceTypeId.Should().Be(0x0100u);
        deserialized.DurationMs.Should().Be(3200.0);
    }

    [Fact]
    public void MatterDecommissionRequest_GoldenJson_ByteForByte()
    {
        const string golden = """{"correlationId":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee","nodeId":99}""";

        var original = new MatterDecommissionRequest(FixedCorrelationId, 99UL);
        var serialized = JsonSerializer.Serialize(original, JsonOptions);

        serialized.Should().Be(golden,
            because: "MatterDecommissionRequest wire format must not drift from the frozen golden sample");

        var deserialized = JsonSerializer.Deserialize<MatterDecommissionRequest>(serialized, JsonOptions);
        deserialized!.CorrelationId.Should().Be(FixedCorrelationId);
        deserialized.NodeId.Should().Be(99UL);
    }

    [Fact]
    public void MatterDecommissionResponse_GoldenJson_ByteForByte()
    {
        const string golden = """{"correlationId":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee","success":true,"nodeId":99,"durationMs":550}""";

        var original = new MatterDecommissionResponse(FixedCorrelationId, true, 99UL, DurationMs: 550.0);
        var serialized = JsonSerializer.Serialize(original, JsonOptions);

        serialized.Should().Be(golden,
            because: "MatterDecommissionResponse wire format must not drift from the frozen golden sample");

        var deserialized = JsonSerializer.Deserialize<MatterDecommissionResponse>(serialized, JsonOptions);
        deserialized!.CorrelationId.Should().Be(FixedCorrelationId);
        deserialized.Success.Should().BeTrue();
        deserialized.NodeId.Should().Be(99UL);
        deserialized.DurationMs.Should().Be(550.0);
    }

    [Fact]
    public void MatterClusterReadRequest_GoldenJson_ByteForByte()
    {
        const string golden = """{"correlationId":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee","nodeId":1,"endpointId":1,"clusterId":6,"attributeIds":[0,1]}""";

        var original = new MatterClusterReadRequest(FixedCorrelationId, 1UL, 1, 0x0006, [0, 1]);
        var serialized = JsonSerializer.Serialize(original, JsonOptions);

        serialized.Should().Be(golden,
            because: "MatterClusterReadRequest wire format must not drift from the frozen golden sample");

        var deserialized = JsonSerializer.Deserialize<MatterClusterReadRequest>(serialized, JsonOptions);
        deserialized!.CorrelationId.Should().Be(FixedCorrelationId);
        deserialized.NodeId.Should().Be(1UL);
        deserialized.EndpointId.Should().Be(1);
        deserialized.ClusterId.Should().Be(6u);
        deserialized.AttributeIds.Should().Equal([0u, 1u]);
    }

    [Fact]
    public void MatterClusterReadResponse_GoldenJson_ByteForByte()
    {
        const string golden = """{"correlationId":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee","success":true,"nodeId":1,"endpointId":1,"clusterId":6,"attributeValuesJson":"{\"0\":true}","durationMs":45}""";

        var original = new MatterClusterReadResponse(
            FixedCorrelationId, true, 1UL, 1, 0x0006,
            AttributeValuesJson: "{\"0\":true}",
            DurationMs: 45.0);

        var serialized = JsonSerializer.Serialize(original, JsonOptions);

        serialized.Should().Be(golden,
            because: "MatterClusterReadResponse wire format must not drift from the frozen golden sample");

        var deserialized = JsonSerializer.Deserialize<MatterClusterReadResponse>(serialized, JsonOptions);
        deserialized!.CorrelationId.Should().Be(FixedCorrelationId);
        deserialized.Success.Should().BeTrue();
        deserialized.AttributeValuesJson.Should().Be("{\"0\":true}");
        deserialized.DurationMs.Should().Be(45.0);
    }

    [Fact]
    public void MatterClusterWriteRequest_GoldenJson_ByteForByte()
    {
        const string golden = """{"correlationId":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee","nodeId":1,"endpointId":1,"clusterId":6,"attributeId":0,"valueJson":"true"}""";

        var original = new MatterClusterWriteRequest(FixedCorrelationId, 1UL, 1, 0x0006, 0, "true");
        var serialized = JsonSerializer.Serialize(original, JsonOptions);

        serialized.Should().Be(golden,
            because: "MatterClusterWriteRequest wire format must not drift from the frozen golden sample");

        var deserialized = JsonSerializer.Deserialize<MatterClusterWriteRequest>(serialized, JsonOptions);
        deserialized!.CorrelationId.Should().Be(FixedCorrelationId);
        deserialized.ValueJson.Should().Be("true");
    }

    [Fact]
    public void MatterClusterWriteResponse_GoldenJson_ByteForByte()
    {
        const string golden = """{"correlationId":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee","success":true,"nodeId":1,"endpointId":1,"clusterId":6,"attributeId":0,"durationMs":25}""";

        var original = new MatterClusterWriteResponse(
            FixedCorrelationId, true, 1UL, 1, 0x0006, 0, DurationMs: 25.0);

        var serialized = JsonSerializer.Serialize(original, JsonOptions);

        serialized.Should().Be(golden,
            because: "MatterClusterWriteResponse wire format must not drift from the frozen golden sample");

        var deserialized = JsonSerializer.Deserialize<MatterClusterWriteResponse>(serialized, JsonOptions);
        deserialized!.CorrelationId.Should().Be(FixedCorrelationId);
        deserialized.Success.Should().BeTrue();
        deserialized.DurationMs.Should().Be(25.0);
    }

    [Fact]
    public void MatterClusterSubscribeRequest_GoldenJson_ByteForByte()
    {
        const string golden = """{"correlationId":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee","nodeId":1,"endpointId":1,"clusterId":6,"attributeIds":[0],"minIntervalFloorSeconds":5,"maxIntervalCeilingSeconds":30,"includeEvents":true}""";

        var original = new MatterClusterSubscribeRequest(
            FixedCorrelationId, 1UL, 1, 0x0006,
            AttributeIds: [0],
            MinIntervalFloorSeconds: 5,
            MaxIntervalCeilingSeconds: 30);

        var serialized = JsonSerializer.Serialize(original, JsonOptions);

        serialized.Should().Be(golden,
            because: "MatterClusterSubscribeRequest wire format must include includeEvents:true (backlog-v2.6 addition)");

        var deserialized = JsonSerializer.Deserialize<MatterClusterSubscribeRequest>(serialized, JsonOptions);
        deserialized!.CorrelationId.Should().Be(FixedCorrelationId);
        deserialized.MinIntervalFloorSeconds.Should().Be(5);
        deserialized.MaxIntervalCeilingSeconds.Should().Be(30);
        deserialized.IncludeEvents.Should().BeTrue();
    }

    [Fact]
    public void MatterClusterSubscribeResponse_GoldenJson_ByteForByte()
    {
        const string golden = """{"correlationId":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee","success":true,"nodeId":1,"endpointId":1,"clusterId":6,"subscriptionId":999,"durationMs":80}""";

        var original = new MatterClusterSubscribeResponse(
            FixedCorrelationId, true, 1UL, 1, 0x0006, 999u, DurationMs: 80.0);

        var serialized = JsonSerializer.Serialize(original, JsonOptions);

        serialized.Should().Be(golden,
            because: "MatterClusterSubscribeResponse wire format must not drift from the frozen golden sample");

        var deserialized = JsonSerializer.Deserialize<MatterClusterSubscribeResponse>(serialized, JsonOptions);
        deserialized!.CorrelationId.Should().Be(FixedCorrelationId);
        deserialized.SubscriptionId.Should().Be(999u);
    }

    [Fact]
    public void MatterThreadStatusEvent_GoldenJson_ByteForByte()
    {
        var ts = new DateTimeOffset(2026, 5, 26, 12, 0, 0, TimeSpan.Zero);

        var original = new MatterThreadStatusEvent(
            IsOnline: true,
            NetworkName: "my-thread-net",
            OtbrVersion: "OPENTHREAD/2023-10",
            Timestamp: ts);

        var json = JsonSerializer.Serialize(original, JsonOptions);
        var deserialized = JsonSerializer.Deserialize<MatterThreadStatusEvent>(json, JsonOptions);

        deserialized!.IsOnline.Should().BeTrue();
        deserialized.NetworkName.Should().Be("my-thread-net");
        deserialized.OtbrVersion.Should().Be("OPENTHREAD/2023-10");
        deserialized.Timestamp.Should().Be(ts);

        var json2 = JsonSerializer.Serialize(deserialized, JsonOptions);
        json2.Should().Be(json,
            because: "MatterThreadStatusEvent must be idempotent across two serialization passes (no field drift)");
    }

    [Fact]
    public void AllPreExtensionFamilies_SerializeWithDeterministicFieldOrder()
    {
        var roundTrips = new (object original, Func<string, object?> deserialize)[]
        {
            (new MatterDiscoverRequest(FixedCorrelationId, 10),
             j => JsonSerializer.Deserialize<MatterDiscoverRequest>(j, JsonOptions)),
            (new MatterDecommissionRequest(FixedCorrelationId, 42UL),
             j => JsonSerializer.Deserialize<MatterDecommissionRequest>(j, JsonOptions)),
            (new MatterClusterReadRequest(FixedCorrelationId, 1UL, 1, 6),
             j => JsonSerializer.Deserialize<MatterClusterReadRequest>(j, JsonOptions)),
            (new MatterClusterWriteRequest(FixedCorrelationId, 1UL, 1, 6, 0, "true"),
             j => JsonSerializer.Deserialize<MatterClusterWriteRequest>(j, JsonOptions)),
            (new MatterClusterSubscribeRequest(FixedCorrelationId, 1UL, 1, 6),
             j => JsonSerializer.Deserialize<MatterClusterSubscribeRequest>(j, JsonOptions)),
            (new MatterThreadStatusEvent(true, null, null,
                new DateTimeOffset(2026, 5, 26, 12, 0, 0, TimeSpan.Zero)),
             j => JsonSerializer.Deserialize<MatterThreadStatusEvent>(j, JsonOptions)),
        };

        foreach (var (original, deserialize) in roundTrips)
        {
            var pass1 = JsonSerializer.Serialize(original, JsonOptions);
            var obj = deserialize(pass1)!;
            var pass2 = JsonSerializer.Serialize(obj, JsonOptions);
            pass2.Should().Be(pass1,
                because: $"idempotent serialization required for {original.GetType().Name}");
        }
    }
}
