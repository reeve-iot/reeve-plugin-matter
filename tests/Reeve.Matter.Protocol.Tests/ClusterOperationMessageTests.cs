using System.Text.Encodings.Web;
using System.Text.Json;
using AwesomeAssertions;
using Reeve.Matter.Protocol;
using Xunit;

namespace Reeve.Matter.Protocol.Tests;

public sealed class ClusterOperationMessageTests
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly Guid FixedCorrelationId = new("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");

    [Fact]
    public void MatterClusterInvokeRequest_TimedInvokeTimeoutMs_RoundTrip_Populated()
    {
        var original = new MatterClusterInvokeRequest(
            CorrelationId: FixedCorrelationId,
            NodeId: 1UL,
            EndpointId: 1,
            ClusterId: 0x0101,
            CommandId: 0,
            CommandJson: "{}",
            TimedInvokeTimeoutMs: 5000);

        var json = JsonSerializer.Serialize(original, JsonOptions);
        var deserialized = JsonSerializer.Deserialize<MatterClusterInvokeRequest>(json, JsonOptions);

        deserialized.Should().NotBeNull();
        deserialized!.CorrelationId.Should().Be(FixedCorrelationId);
        deserialized.ClusterId.Should().Be(0x0101u);
        deserialized.CommandId.Should().Be(0u);
        deserialized.TimedInvokeTimeoutMs.Should().Be(5000);
    }

    [Fact]
    public void MatterClusterInvokeRequest_TimedInvokeTimeoutMs_DefaultsToNull()
    {
        var original = new MatterClusterInvokeRequest(
            FixedCorrelationId, 1UL, 1, 0x0006, 1, "{}");

        original.TimedInvokeTimeoutMs.Should().BeNull(
            because: "TimedInvokeTimeoutMs must default to null (untimed) when not specified");
    }

    [Fact]
    public void MatterClusterInvokeRequest_JsonWithoutTimedInvoke_DeserializesWithNullDefault()
    {
        var withoutField = $@"{{
            ""correlationId"": ""{FixedCorrelationId}"",
            ""nodeId"": 1,
            ""endpointId"": 1,
            ""clusterId"": 101,
            ""commandId"": 0,
            ""commandJson"": ""{{}}""
        }}";

        var deserialized = JsonSerializer.Deserialize<MatterClusterInvokeRequest>(withoutField, JsonOptions);

        deserialized.Should().NotBeNull();
        deserialized!.TimedInvokeTimeoutMs.Should().BeNull(
            because: "missing timedInvokeTimeoutMs in JSON must deserialize as null");
        deserialized.CommandId.Should().Be(0u);
    }

    [Fact]
    public void MatterClusterInvokeRequest_TimedInvokeTimeoutMs_AbsentFromJson_WhenNull()
    {
        var original = new MatterClusterInvokeRequest(FixedCorrelationId, 1UL, 1, 6, 1, "{}");
        var json = JsonSerializer.Serialize(original, JsonOptions);

        json.Should().NotContain("timedInvokeTimeoutMs",
            because: "null TimedInvokeTimeoutMs must be omitted by WhenWritingNull for wire compat");
    }

    [Fact]
    public void MatterClusterInvokeResponse_StructuredErrors_RoundTrip()
    {
        var original = new MatterClusterInvokeResponse(
            CorrelationId: FixedCorrelationId,
            Success: false,
            NodeId: 1UL,
            EndpointId: 1,
            ClusterId: 0x0101,
            CommandId: 0,
            ErrorCode: "IM_STATUS",
            ErrorMessage: "UNSUPPORTED_COMMAND",
            DurationMs: 12.0,
            ImStatus: 0x81,
            ClusterStatus: null);

        var json = JsonSerializer.Serialize(original, JsonOptions);
        var deserialized = JsonSerializer.Deserialize<MatterClusterInvokeResponse>(json, JsonOptions);

        deserialized.Should().NotBeNull();
        deserialized!.ImStatus.Should().Be(0x81);
        deserialized.ClusterStatus.Should().BeNull();
        deserialized.DurationMs.Should().Be(12.0);
    }

    [Fact]
    public void MatterClusterInvokeResponse_JsonWithoutStructuredErrors_DeserializesWithNullDefaults()
    {
        var withoutField = $@"{{
            ""correlationId"": ""{FixedCorrelationId}"",
            ""success"": false,
            ""nodeId"": 1,
            ""endpointId"": 1,
            ""clusterId"": 257,
            ""commandId"": 0,
            ""errorCode"": ""TIMEOUT"",
            ""durationMs"": 100
        }}";

        var deserialized = JsonSerializer.Deserialize<MatterClusterInvokeResponse>(withoutField, JsonOptions);

        deserialized.Should().NotBeNull();
        deserialized!.ImStatus.Should().BeNull("missing imStatus must default to null");
        deserialized.ClusterStatus.Should().BeNull("missing clusterStatus must default to null");
    }

    [Fact]
    public void MatterClusterReadResponse_StructuredErrors_RoundTrip()
    {
        var original = new MatterClusterReadResponse(
            CorrelationId: FixedCorrelationId,
            Success: false,
            NodeId: 1UL,
            EndpointId: 1,
            ClusterId: 0x0006,
            AttributeValuesJson: null,
            ErrorCode: "IM_STATUS",
            ErrorMessage: "CONSTRAINT_ERROR",
            DurationMs: 8.0,
            ImStatus: 0x87,
            ClusterStatus: 2);

        var json = JsonSerializer.Serialize(original, JsonOptions);
        var deserialized = JsonSerializer.Deserialize<MatterClusterReadResponse>(json, JsonOptions);

        deserialized.Should().NotBeNull();
        deserialized!.ImStatus.Should().Be(0x87);
        deserialized.ClusterStatus.Should().Be(2);
    }

    [Fact]
    public void MatterClusterReadResponse_JsonWithoutStructuredErrors_DeserializesWithNullDefaults()
    {
        var withoutField = $$"""
            {
                "correlationId": "{{FixedCorrelationId}}",
                "success": true,
                "nodeId": 1,
                "endpointId": 1,
                "clusterId": 6,
                "attributeValuesJson": "{\"0\":true}",
                "durationMs": 45
            }
            """;

        var deserialized = JsonSerializer.Deserialize<MatterClusterReadResponse>(withoutField, JsonOptions);

        deserialized.Should().NotBeNull();
        deserialized!.ImStatus.Should().BeNull();
        deserialized.ClusterStatus.Should().BeNull();
        deserialized.AttributeValuesJson.Should().Be("{\"0\":true}",
            because: "attributeValuesJson must deserialise as the JSON object string, not a mis-parsed scalar");
    }

    [Fact]
    public void MatterClusterWriteResponse_StructuredErrors_RoundTrip()
    {
        var original = new MatterClusterWriteResponse(
            CorrelationId: FixedCorrelationId,
            Success: false,
            NodeId: 1UL,
            EndpointId: 1,
            ClusterId: 0x0006,
            AttributeId: 0,
            ErrorCode: "IM_STATUS",
            ErrorMessage: "UNSUPPORTED_WRITE",
            DurationMs: 5.0,
            ImStatus: 0x88,
            ClusterStatus: null);

        var json = JsonSerializer.Serialize(original, JsonOptions);
        var deserialized = JsonSerializer.Deserialize<MatterClusterWriteResponse>(json, JsonOptions);

        deserialized.Should().NotBeNull();
        deserialized!.ImStatus.Should().Be(0x88);
        deserialized.ClusterStatus.Should().BeNull();
    }

    [Fact]
    public void MatterClusterWriteResponse_JsonWithoutStructuredErrors_DeserializesWithNullDefaults()
    {
        var withoutField = $@"{{
            ""correlationId"": ""{FixedCorrelationId}"",
            ""success"": true,
            ""nodeId"": 1,
            ""endpointId"": 1,
            ""clusterId"": 6,
            ""attributeId"": 0,
            ""durationMs"": 25
        }}";

        var deserialized = JsonSerializer.Deserialize<MatterClusterWriteResponse>(withoutField, JsonOptions);

        deserialized.Should().NotBeNull();
        deserialized!.ImStatus.Should().BeNull();
        deserialized.ClusterStatus.Should().BeNull();
    }

    [Fact]
    public void MatterClusterSubscribeResponse_StructuredErrors_RoundTrip()
    {
        var original = new MatterClusterSubscribeResponse(
            CorrelationId: FixedCorrelationId,
            Success: false,
            NodeId: 1UL,
            EndpointId: 1,
            ClusterId: 0x0006,
            SubscriptionId: 0u,
            ErrorCode: "IM_STATUS",
            ErrorMessage: "BUSY",
            DurationMs: 15.0,
            ImStatus: 0x9C,
            ClusterStatus: null);

        var json = JsonSerializer.Serialize(original, JsonOptions);
        var deserialized = JsonSerializer.Deserialize<MatterClusterSubscribeResponse>(json, JsonOptions);

        deserialized.Should().NotBeNull();
        deserialized!.ImStatus.Should().Be(0x9C);
        deserialized.ClusterStatus.Should().BeNull();
    }

    [Fact]
    public void MatterClusterSubscribeResponse_JsonWithoutStructuredErrors_DeserializesWithNullDefaults()
    {
        var withoutField = $@"{{
            ""correlationId"": ""{FixedCorrelationId}"",
            ""success"": true,
            ""nodeId"": 1,
            ""endpointId"": 1,
            ""clusterId"": 6,
            ""subscriptionId"": 999,
            ""durationMs"": 80
        }}";

        var deserialized = JsonSerializer.Deserialize<MatterClusterSubscribeResponse>(withoutField, JsonOptions);

        deserialized.Should().NotBeNull();
        deserialized!.ImStatus.Should().BeNull();
        deserialized.ClusterStatus.Should().BeNull();
    }

    [Fact]
    public void MatterClusterEventReceived_FullRoundTrip()
    {
        var ts = new DateTimeOffset(2026, 7, 2, 10, 0, 0, TimeSpan.Zero);
        var original = new MatterClusterEventReceived(
            CorrelationId: Guid.Empty,
            NodeId: 42UL,
            EndpointId: 1,
            ClusterId: 0x0006,
            EventId: 0,
            EventNumber: 12345UL,
            Priority: 1,
            PayloadJson: "{\"state\":true}",
            Timestamp: ts);

        var json = JsonSerializer.Serialize(original, JsonOptions);
        var deserialized = JsonSerializer.Deserialize<MatterClusterEventReceived>(json, JsonOptions);

        deserialized.Should().NotBeNull();
        deserialized!.CorrelationId.Should().Be(Guid.Empty);
        deserialized.NodeId.Should().Be(42UL);
        deserialized.EndpointId.Should().Be(1);
        deserialized.ClusterId.Should().Be(0x0006u);
        deserialized.EventId.Should().Be(0u);
        deserialized.EventNumber.Should().Be(12345UL);
        deserialized.Priority.Should().Be(1);
        deserialized.PayloadJson.Should().Be("{\"state\":true}");
        deserialized.Timestamp.Should().Be(ts);
    }

    [Fact]
    public void MatterClusterEventReceived_NullPayload_RoundTrip()
    {
        var ts = DateTimeOffset.UtcNow;
        var original = new MatterClusterEventReceived(
            Guid.Empty, 1UL, 0, 0x0028, 0, 1UL, 2, null, ts);

        var json = JsonSerializer.Serialize(original, JsonOptions);

        json.Should().NotContain("payloadJson",
            because: "null PayloadJson must be omitted by WhenWritingNull");

        var deserialized = JsonSerializer.Deserialize<MatterClusterEventReceived>(json, JsonOptions);
        deserialized.Should().NotBeNull();
        deserialized!.PayloadJson.Should().BeNull();
        deserialized.Priority.Should().Be(2);
    }

    [Fact]
    public void MatterClusterEventReceived_CorrelationId_IsGuidEmpty_Convention()
    {
        var evt = new MatterClusterEventReceived(
            Guid.Empty, 1UL, 1, 0x0006, 0, 1UL, 1, null, DateTimeOffset.UtcNow);

        evt.CorrelationId.Should().Be(Guid.Empty,
            because: "cluster events are streamed, not correlated — CorrelationId must be Guid.Empty");
    }

    [Fact]
    public void MatterClusterEvent_DataKind_IsMatterClusterEvent()
    {
        MatterAdapterSessionFrames.DataKinds.ClusterEvent.Should().Be("matterClusterEvent");
    }

    [Fact]
    public void MatterClusterEvent_DataKind_IsDistinctFromSubscribeEvent()
    {
        MatterAdapterSessionFrames.DataKinds.ClusterEvent
            .Should().NotBe(MatterAdapterSessionFrames.DataKinds.ClusterSubscribeEvent,
                because: "cluster events and attribute-report/subscribe events ride DISTINCT dataKinds " +
                         "so the plugin routes them to the right handler without a third-type ambiguity");
    }

    [Fact]
    public void MatterClusterEvent_RidesADataFrameWithItsDataKind()
    {
        var evt = new MatterClusterEventReceived(Guid.Empty, NodeId: 1, EndpointId: 1, ClusterId: 6,
            EventId: 1, EventNumber: 2, Priority: 1, PayloadJson: null, Timestamp: DateTimeOffset.UnixEpoch);
        var frame = MatterAdapterSessionFrames.ToClusterEventFrame(evt);
        frame.Type.Should().Be(Reeve.Adapters.Protocol.Session.SessionFrameType.Data);
        frame.DataKind.Should().Be("matterClusterEvent");
    }

    [Fact]
    public void MatterWildcard_EndpointId_IsUshort()
    {
        typeof(MatterWildcard)
            .GetField("EndpointId")!
            .FieldType.Should().Be(typeof(ushort));
    }

    [Fact]
    public void MatterWildcard_ClusterId_IsUint()
    {
        typeof(MatterWildcard)
            .GetField("ClusterId")!
            .FieldType.Should().Be(typeof(uint));
    }

    [Fact]
    public void MatterClusterSubscribeRequest_IncludeEvents_DefaultsToTrue()
    {
        var request = new MatterClusterSubscribeRequest(
            FixedCorrelationId, 1UL, 1, 0x0006);

        request.IncludeEvents.Should().BeTrue(
            because: "IncludeEvents defaults to true — wildcard event path attached by default");
    }

    [Fact]
    public void MatterClusterSubscribeRequest_IncludeEvents_RoundTrip_WhenFalse()
    {
        var original = new MatterClusterSubscribeRequest(
            CorrelationId: FixedCorrelationId,
            NodeId: 1UL,
            EndpointId: 1,
            ClusterId: 0x0006,
            AttributeIds: null,
            MinIntervalFloorSeconds: 0,
            MaxIntervalCeilingSeconds: 60,
            IncludeEvents: false);

        var json = JsonSerializer.Serialize(original, JsonOptions);
        var deserialized = JsonSerializer.Deserialize<MatterClusterSubscribeRequest>(json, JsonOptions);

        deserialized.Should().NotBeNull();
        deserialized!.IncludeEvents.Should().BeFalse();
    }

    [Fact]
    public void MatterClusterSubscribeRequest_JsonWithoutIncludeEvents_DeserializesWithTrueDefault()
    {
        var withoutField = $@"{{
            ""correlationId"": ""{FixedCorrelationId}"",
            ""nodeId"": 1,
            ""endpointId"": 1,
            ""clusterId"": 6,
            ""minIntervalFloorSeconds"": 5,
            ""maxIntervalCeilingSeconds"": 30
        }}";

        var deserialized = JsonSerializer.Deserialize<MatterClusterSubscribeRequest>(withoutField, JsonOptions);

        deserialized.Should().NotBeNull();
        deserialized!.IncludeEvents.Should().BeTrue(
            because: "missing includeEvents in JSON must deserialize as true (default)");
    }

    [Fact]
    public void MatterClusterInvokeRequest_GoldenJson_WithoutTimedInvoke_IsUnchanged()
    {
        const string golden = """{"correlationId":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee","nodeId":1,"endpointId":1,"clusterId":6,"commandId":1,"commandJson":"{}"}""";

        var original = new MatterClusterInvokeRequest(FixedCorrelationId, 1UL, 1, 0x0006, 1, "{}");
        var serialized = JsonSerializer.Serialize(original, JsonOptions);

        serialized.Should().Be(golden,
            because: "MatterClusterInvokeRequest wire format must not change when TimedInvokeTimeoutMs is null");
    }

    [Fact]
    public void MatterClusterSubscribeRequest_GoldenJson_IncludeEventsTrue_IsPresent()
    {
        var original = new MatterClusterSubscribeRequest(
            FixedCorrelationId, 1UL, 1, 0x0006,
            AttributeIds: [0],
            MinIntervalFloorSeconds: 5,
            MaxIntervalCeilingSeconds: 30,
            IncludeEvents: true);

        var serialized = JsonSerializer.Serialize(original, JsonOptions);

        serialized.Should().Contain("\"includeEvents\":true",
            because: "IncludeEvents=true is a bool and must always appear in the JSON (not omitted)");
    }
}
