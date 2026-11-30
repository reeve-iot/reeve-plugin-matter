using System.Text.Json;
using AwesomeAssertions;
using Reeve.Adapters.Protocol;
using Reeve.Matter.Protocol;

namespace Reeve.Matter.Protocol.Tests;

public sealed class MatterMessageTests
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    [Fact]
    public void MatterDiscoverRequest_JsonRoundTrip()
    {
        var correlationId = Guid.NewGuid();
        var original = new MatterDiscoverRequest(correlationId, TimeoutSeconds: 30);

        var json = JsonSerializer.Serialize(original, JsonOptions);
        var deserialized = JsonSerializer.Deserialize<MatterDiscoverRequest>(json, JsonOptions);

        deserialized.Should().NotBeNull();
        deserialized!.CorrelationId.Should().Be(correlationId);
        deserialized.TimeoutSeconds.Should().Be(30);
    }

    [Fact]
    public void MatterDiscoverResponse_JsonRoundTrip()
    {
        var correlationId = Guid.NewGuid();
        var device = new MatterDiscoveredDevice("instance-1", 0x1234, 0x5678, 0x0100, 3840,
            "Test Light", "TestVendor", new Dictionary<string, string> { ["ip"] = "192.0.2.1" });
        var original = new MatterDiscoverResponse(correlationId, Success: true, Devices: [device], DurationMs: 120.5);

        var json = JsonSerializer.Serialize(original, JsonOptions);
        var deserialized = JsonSerializer.Deserialize<MatterDiscoverResponse>(json, JsonOptions);

        deserialized.Should().NotBeNull();
        deserialized!.CorrelationId.Should().Be(correlationId);
        deserialized.Success.Should().BeTrue();
        deserialized.Devices.Should().HaveCount(1);
        deserialized.Devices[0].InstanceName.Should().Be("instance-1");
        deserialized.DurationMs.Should().Be(120.5);
    }

    [Fact]
    public void MatterDiscover_CorrelationId_RoundtripsThroughRequestResponse()
    {
        var correlationId = Guid.NewGuid();
        var request = new MatterDiscoverRequest(correlationId);
        var response = new MatterDiscoverResponse(correlationId, true, []);

        response.CorrelationId.Should().Be(request.CorrelationId,
            "response must echo the request CorrelationId");
    }

    [Fact]
    public void MatterCommissionRequest_JsonRoundTrip()
    {
        var correlationId = Guid.NewGuid();
        var original = new MatterCommissionRequest(correlationId, "MT:Y.K908S01GOOG9B", "Light-1", TimeoutSeconds: 60);

        var json = JsonSerializer.Serialize(original, JsonOptions);
        var deserialized = JsonSerializer.Deserialize<MatterCommissionRequest>(json, JsonOptions);

        deserialized.Should().NotBeNull();
        deserialized!.CorrelationId.Should().Be(correlationId);
        deserialized.SetupPayload.Should().Be("MT:Y.K908S01GOOG9B");
        deserialized.NodeLabel.Should().Be("Light-1");
        deserialized.TimeoutSeconds.Should().Be(60);
    }

    [Fact]
    public void MatterCommissionResponse_JsonRoundTrip()
    {
        var correlationId = Guid.NewGuid();
        var original = new MatterCommissionResponse(correlationId, true, 42UL, 0x1234, 0x5678, 0x0100, DurationMs: 3200.0);

        var json = JsonSerializer.Serialize(original, JsonOptions);
        var deserialized = JsonSerializer.Deserialize<MatterCommissionResponse>(json, JsonOptions);

        deserialized.Should().NotBeNull();
        deserialized!.CorrelationId.Should().Be(correlationId);
        deserialized.NodeId.Should().Be(42UL);
        deserialized.Success.Should().BeTrue();
        deserialized.VendorId.Should().Be(0x1234);
        deserialized.ProductId.Should().Be(0x5678);
        deserialized.DeviceTypeId.Should().Be(0x0100u);
    }

    [Fact]
    public void MatterCommission_CorrelationId_RoundtripsThroughRequestResponse()
    {
        var correlationId = Guid.NewGuid();
        var request = new MatterCommissionRequest(correlationId, "12345678901");
        var response = new MatterCommissionResponse(correlationId, false, 0, 0, 0, 0,
            ErrorCode: "TIMEOUT", ErrorMessage: "timed out");

        response.CorrelationId.Should().Be(request.CorrelationId);
    }

    [Fact]
    public void MatterDecommissionRequest_JsonRoundTrip()
    {
        var correlationId = Guid.NewGuid();
        var original = new MatterDecommissionRequest(correlationId, NodeId: 42UL);

        var json = JsonSerializer.Serialize(original, JsonOptions);
        var deserialized = JsonSerializer.Deserialize<MatterDecommissionRequest>(json, JsonOptions);

        deserialized.Should().NotBeNull();
        deserialized!.CorrelationId.Should().Be(correlationId);
        deserialized.NodeId.Should().Be(42UL);
    }

    [Fact]
    public void MatterDecommissionResponse_JsonRoundTrip()
    {
        var correlationId = Guid.NewGuid();
        var original = new MatterDecommissionResponse(correlationId, true, 42UL, DurationMs: 550.0);

        var json = JsonSerializer.Serialize(original, JsonOptions);
        var deserialized = JsonSerializer.Deserialize<MatterDecommissionResponse>(json, JsonOptions);

        deserialized.Should().NotBeNull();
        deserialized!.CorrelationId.Should().Be(correlationId);
        deserialized.Success.Should().BeTrue();
        deserialized.NodeId.Should().Be(42UL);
        deserialized.DurationMs.Should().Be(550.0);
    }

    [Fact]
    public void MatterDecommission_CorrelationId_RoundtripsThroughRequestResponse()
    {
        var correlationId = Guid.NewGuid();
        var request = new MatterDecommissionRequest(correlationId, 42UL);
        var response = new MatterDecommissionResponse(correlationId, true, 42UL);

        response.CorrelationId.Should().Be(request.CorrelationId);
    }

    [Fact]
    public void MatterClusterReadRequest_JsonRoundTrip()
    {
        var correlationId = Guid.NewGuid();
        var original = new MatterClusterReadRequest(correlationId, 1UL, 1, 0x0006,
            AttributeIds: [0, 1, 2]);

        var json = JsonSerializer.Serialize(original, JsonOptions);
        var deserialized = JsonSerializer.Deserialize<MatterClusterReadRequest>(json, JsonOptions);

        deserialized.Should().NotBeNull();
        deserialized!.CorrelationId.Should().Be(correlationId);
        deserialized.NodeId.Should().Be(1UL);
        deserialized.EndpointId.Should().Be(1);
        deserialized.ClusterId.Should().Be(0x0006u);
        deserialized.AttributeIds.Should().Equal([0u, 1u, 2u]);
    }

    [Fact]
    public void MatterClusterReadResponse_JsonRoundTrip()
    {
        var correlationId = Guid.NewGuid();
        var original = new MatterClusterReadResponse(correlationId, true, 1UL, 1, 0x0006,
            AttributeValuesJson: "{\"0\":true}", DurationMs: 45.0);

        var json = JsonSerializer.Serialize(original, JsonOptions);
        var deserialized = JsonSerializer.Deserialize<MatterClusterReadResponse>(json, JsonOptions);

        deserialized.Should().NotBeNull();
        deserialized!.CorrelationId.Should().Be(correlationId);
        deserialized.Success.Should().BeTrue();
        deserialized.AttributeValuesJson.Should().Be("{\"0\":true}");
    }

    [Fact]
    public void MatterClusterRead_CorrelationId_RoundtripsThroughRequestResponse()
    {
        var correlationId = Guid.NewGuid();
        var request = new MatterClusterReadRequest(correlationId, 1UL, 1, 0x0006);
        var response = new MatterClusterReadResponse(correlationId, true, 1UL, 1, 0x0006);

        response.CorrelationId.Should().Be(request.CorrelationId);
    }

    [Fact]
    public void MatterClusterWriteRequest_JsonRoundTrip()
    {
        var correlationId = Guid.NewGuid();
        var original = new MatterClusterWriteRequest(correlationId, 1UL, 1, 0x0006, 0,
            ValueJson: "true");

        var json = JsonSerializer.Serialize(original, JsonOptions);
        var deserialized = JsonSerializer.Deserialize<MatterClusterWriteRequest>(json, JsonOptions);

        deserialized.Should().NotBeNull();
        deserialized!.CorrelationId.Should().Be(correlationId);
        deserialized.NodeId.Should().Be(1UL);
        deserialized.ClusterId.Should().Be(0x0006u);
        deserialized.AttributeId.Should().Be(0u);
        deserialized.ValueJson.Should().Be("true");
    }

    [Fact]
    public void MatterClusterWriteResponse_JsonRoundTrip()
    {
        var correlationId = Guid.NewGuid();
        var original = new MatterClusterWriteResponse(correlationId, true, 1UL, 1, 0x0006, 0,
            DurationMs: 25.0);

        var json = JsonSerializer.Serialize(original, JsonOptions);
        var deserialized = JsonSerializer.Deserialize<MatterClusterWriteResponse>(json, JsonOptions);

        deserialized.Should().NotBeNull();
        deserialized!.CorrelationId.Should().Be(correlationId);
        deserialized.Success.Should().BeTrue();
        deserialized.DurationMs.Should().Be(25.0);
    }

    [Fact]
    public void MatterClusterWrite_CorrelationId_RoundtripsThroughRequestResponse()
    {
        var correlationId = Guid.NewGuid();
        var request = new MatterClusterWriteRequest(correlationId, 1UL, 1, 0x0006, 0, "false");
        var response = new MatterClusterWriteResponse(correlationId, true, 1UL, 1, 0x0006, 0);

        response.CorrelationId.Should().Be(request.CorrelationId);
    }

    [Fact]
    public void MatterClusterSubscribeRequest_JsonRoundTrip()
    {
        var correlationId = Guid.NewGuid();
        var original = new MatterClusterSubscribeRequest(correlationId, 1UL, 1, 0x0006,
            AttributeIds: [0], MinIntervalFloorSeconds: 5, MaxIntervalCeilingSeconds: 30);

        var json = JsonSerializer.Serialize(original, JsonOptions);
        var deserialized = JsonSerializer.Deserialize<MatterClusterSubscribeRequest>(json, JsonOptions);

        deserialized.Should().NotBeNull();
        deserialized!.CorrelationId.Should().Be(correlationId);
        deserialized.NodeId.Should().Be(1UL);
        deserialized.ClusterId.Should().Be(0x0006u);
        deserialized.MinIntervalFloorSeconds.Should().Be(5);
        deserialized.MaxIntervalCeilingSeconds.Should().Be(30);
        deserialized.AttributeIds.Should().Equal([0u]);
    }

    [Fact]
    public void MatterClusterSubscribeResponse_JsonRoundTrip()
    {
        var correlationId = Guid.NewGuid();
        var original = new MatterClusterSubscribeResponse(correlationId, true, 1UL, 1, 0x0006,
            SubscriptionId: 999u, DurationMs: 80.0);

        var json = JsonSerializer.Serialize(original, JsonOptions);
        var deserialized = JsonSerializer.Deserialize<MatterClusterSubscribeResponse>(json, JsonOptions);

        deserialized.Should().NotBeNull();
        deserialized!.CorrelationId.Should().Be(correlationId);
        deserialized.SubscriptionId.Should().Be(999u);
    }

    [Fact]
    public void MatterClusterSubscribeEvent_JsonRoundTrip()
    {
        var correlationId = Guid.NewGuid();
        var ts = DateTimeOffset.UtcNow;
        var original = new MatterClusterSubscribeEvent(correlationId, 999u, 1UL, 1, 0x0006, 0,
            ValueJson: "true", Timestamp: ts);

        var json = JsonSerializer.Serialize(original, JsonOptions);
        var deserialized = JsonSerializer.Deserialize<MatterClusterSubscribeEvent>(json, JsonOptions);

        deserialized.Should().NotBeNull();
        deserialized!.CorrelationId.Should().Be(correlationId);
        deserialized.SubscriptionId.Should().Be(999u);
        deserialized.ValueJson.Should().Be("true");
        deserialized.Timestamp.Should().BeCloseTo(ts, TimeSpan.FromMilliseconds(1));
    }

    [Fact]
    public void MatterClusterSubscribe_CorrelationId_RoundtripsThroughRequestResponseAndEvent()
    {
        var correlationId = Guid.NewGuid();
        var request = new MatterClusterSubscribeRequest(correlationId, 1UL, 1, 0x0006);
        var response = new MatterClusterSubscribeResponse(correlationId, true, 1UL, 1, 0x0006, 1u);
        var @event = new MatterClusterSubscribeEvent(correlationId, 1u, 1UL, 1, 0x0006, 0,
            "true", DateTimeOffset.UtcNow);

        response.CorrelationId.Should().Be(request.CorrelationId);
        @event.CorrelationId.Should().Be(request.CorrelationId);
    }

    [Fact]
    public void MatterThreadStatusEvent_JsonRoundTrip()
    {
        var ts = DateTimeOffset.UtcNow;
        var original = new MatterThreadStatusEvent(
            IsOnline: true,
            NetworkName: "my-thread-net",
            OtbrVersion: "OPENTHREAD/thread-reference/2023-10",
            Timestamp: ts);

        var json = JsonSerializer.Serialize(original, JsonOptions);
        var deserialized = JsonSerializer.Deserialize<MatterThreadStatusEvent>(json, JsonOptions);

        deserialized.Should().NotBeNull();
        deserialized!.IsOnline.Should().BeTrue();
        deserialized.NetworkName.Should().Be("my-thread-net");
        deserialized.OtbrVersion.Should().Be("OPENTHREAD/thread-reference/2023-10");
        deserialized.Timestamp.Should().BeCloseTo(ts, TimeSpan.FromMilliseconds(1));
    }

    [Fact]
    public void MatterThreadStatusEvent_DoesNotHaveCorrelationId()
    {
        var eventType = typeof(MatterThreadStatusEvent);
        var prop = eventType.GetProperty("CorrelationId");
        prop.Should().BeNull(
            "MatterThreadStatusEvent is a heartbeat with no CorrelationId (spec: no request counterpart)");
    }

    [Fact]
    public void AllRequestTypes_CarryCorrelationId_Property()
    {
        var requestTypes = new[]
        {
            typeof(MatterDiscoverRequest),
            typeof(MatterCommissionRequest),
            typeof(MatterDecommissionRequest),
            typeof(MatterClusterReadRequest),
            typeof(MatterClusterWriteRequest),
            typeof(MatterClusterSubscribeRequest),
        };

        foreach (var type in requestTypes)
        {
            type.GetProperty("CorrelationId")
                .Should().NotBeNull($"{type.Name} must have a CorrelationId property");
        }
    }

    [Fact]
    public void AllResponseAndEventTypes_CarryCorrelationId_Property()
    {
        var responseTypes = new[]
        {
            typeof(MatterDiscoverResponse),
            typeof(MatterCommissionResponse),
            typeof(MatterDecommissionResponse),
            typeof(MatterClusterReadResponse),
            typeof(MatterClusterWriteResponse),
            typeof(MatterClusterSubscribeResponse),
            typeof(MatterClusterSubscribeEvent),
        };

        foreach (var type in responseTypes)
        {
            type.GetProperty("CorrelationId")
                .Should().NotBeNull($"{type.Name} must have a CorrelationId property");
        }
    }

    [Fact]
    public void MatterCommissionResponse_FailureFields_RoundTrip()
    {
        var correlationId = Guid.NewGuid();
        var original = new MatterCommissionResponse(correlationId, false, 0, 0, 0, 0,
            ErrorCode: "TIMEOUT", ErrorMessage: "commissioning timed out");

        var json = JsonSerializer.Serialize(original, JsonOptions);
        var deserialized = JsonSerializer.Deserialize<MatterCommissionResponse>(json, JsonOptions);

        deserialized!.ErrorCode.Should().Be("TIMEOUT");
        deserialized.ErrorMessage.Should().Be("commissioning timed out");
    }

    [Fact]
    public void MatterDiscoverRequest_CanBeWrappedInAdapterEnvelope_AndRoundTripped()
    {
        var correlationId = Guid.NewGuid();
        var request = new MatterDiscoverRequest(correlationId, 15);
        var envelope = new AdapterEnvelope<MatterDiscoverRequest>(request, TraceParent: "00-abc", TraceState: null);

        var json = JsonSerializer.Serialize(envelope, JsonOptions);
        var deserialized = JsonSerializer.Deserialize<AdapterEnvelope<MatterDiscoverRequest>>(json, JsonOptions);

        deserialized.Should().NotBeNull();
        deserialized!.Payload.CorrelationId.Should().Be(correlationId);
        deserialized.TraceParent.Should().Be("00-abc");
    }

    [Fact]
    public void MatterThreadStatusEvent_CanBeWrappedInAdapterEnvelope_AndRoundTripped()
    {
        var ts = DateTimeOffset.UtcNow;
        var evt = new MatterThreadStatusEvent(true, null, null, ts);
        var envelope = new AdapterEnvelope<MatterThreadStatusEvent>(evt);

        var json = JsonSerializer.Serialize(envelope, JsonOptions);
        var deserialized = JsonSerializer.Deserialize<AdapterEnvelope<MatterThreadStatusEvent>>(json, JsonOptions);

        deserialized.Should().NotBeNull();
        deserialized!.Payload.IsOnline.Should().BeTrue();
    }

    [Fact]
    public void SessionFrames_RequestResponseCommandKinds_AreDistinct()
    {
        MatterAdapterSessionFrames.CommandKinds.All.Should().OnlyHaveUniqueItems(
            "two ops sharing a CommandKind means one of them is unreachable through the dispatcher");
    }

    [Fact]
    public void SessionFrames_FourStreamDataKinds_AreDistinct()
    {
        var dataKinds = new HashSet<string>
        {
            MatterAdapterSessionFrames.DataKinds.ClusterSubscribeEvent,
            MatterAdapterSessionFrames.DataKinds.ClusterEvent,
            MatterAdapterSessionFrames.DataKinds.ThreadStatus,
            MatterAdapterSessionFrames.DataKinds.IcdCheckin,
        };
        dataKinds.Should().HaveCount(4, "all 4 streaming families must map to distinct dataKind strings");
    }

    [Fact]
    public void SessionFrames_CommandKindsAndDataKinds_DoNotCollide()
    {
        var dataKinds = new[]
        {
            MatterAdapterSessionFrames.DataKinds.ClusterSubscribeEvent,
            MatterAdapterSessionFrames.DataKinds.ClusterEvent,
            MatterAdapterSessionFrames.DataKinds.ThreadStatus,
            MatterAdapterSessionFrames.DataKinds.IcdCheckin,
        };
        MatterAdapterSessionFrames.CommandKinds.All.Should().NotIntersectWith(dataKinds);
    }

    [Fact]
    public void SessionFrames_FastLaneClassification_MatchesTheClusterOps()
    {
        MatterAdapterSessionFrames.CommandKinds.IsFastLane(MatterAdapterSessionFrames.CommandKinds.ClusterRead).Should().BeTrue();
        MatterAdapterSessionFrames.CommandKinds.IsFastLane(MatterAdapterSessionFrames.CommandKinds.ClusterWrite).Should().BeTrue();
        MatterAdapterSessionFrames.CommandKinds.IsFastLane(MatterAdapterSessionFrames.CommandKinds.ClusterInvoke).Should().BeTrue();
        MatterAdapterSessionFrames.CommandKinds.IsFastLane(MatterAdapterSessionFrames.CommandKinds.ClusterSubscribe).Should().BeTrue();
        MatterAdapterSessionFrames.CommandKinds.IsFastLane(MatterAdapterSessionFrames.CommandKinds.Commission).Should().BeFalse();
        MatterAdapterSessionFrames.CommandKinds.IsFastLane(MatterAdapterSessionFrames.CommandKinds.FabricReset).Should().BeFalse();
    }

    [Fact]
    public void MatterClusterSubscribeRequest_MinIntervalFloor_DefaultIsOne()
    {
        var req = new MatterClusterSubscribeRequest(Guid.NewGuid(), NodeId: 1, EndpointId: 0, ClusterId: 6);
        req.MinIntervalFloorSeconds.Should().Be(1,
            "MinIntervalFloorSeconds default must be 1 (Matter SDK minimum); 0 causes 'Too Fast' errors");
    }

    [Fact]
    public void MatterClusterSubscribeRequest_MaxIntervalCeiling_DefaultIsThreeHundred()
    {
        var req = new MatterClusterSubscribeRequest(Guid.NewGuid(), NodeId: 1, EndpointId: 0, ClusterId: 6);
        req.MaxIntervalCeilingSeconds.Should().Be(300,
            "MaxIntervalCeilingSeconds default must be 300 s (5 min) — fits within the 600 s push-freshness window");
    }

    [Fact]
    public void MatterClusterSubscribeRequest_MaxIntervalCeiling_MustBeLessThanPushFreshnessWindow()
    {
        const int pushFreshnessWindowSeconds = 600;

        var req = new MatterClusterSubscribeRequest(Guid.NewGuid(), NodeId: 1, EndpointId: 0, ClusterId: 6);
        req.MaxIntervalCeilingSeconds.Should().BeLessThan(pushFreshnessWindowSeconds,
            $"MaxIntervalCeiling ({req.MaxIntervalCeilingSeconds} s) must be < PushFreshnessWindow " +
            $"({pushFreshnessWindowSeconds} s) so the adapter always heartbeats before the poll loop fires");
    }

    [Fact]
    public void MatterClusterSubscribeRequest_MinIntervalFloor_MustBeLessThanOrEqualToMaxIntervalCeiling()
    {
        var req = new MatterClusterSubscribeRequest(Guid.NewGuid(), NodeId: 1, EndpointId: 0, ClusterId: 6);
        req.MinIntervalFloorSeconds.Should().BeLessThanOrEqualTo(req.MaxIntervalCeilingSeconds,
            "MinIntervalFloorSeconds must be ≤ MaxIntervalCeilingSeconds (Matter protocol requirement)");
    }

    [Fact]
    public void MatterIcdCheckinEvent_JsonRoundTrip()
    {
        var ts = DateTimeOffset.UtcNow;
        var nodeId = 0xDEADBEEFCAFEBABEUL;
        var original = new MatterIcdCheckinEvent(
            CorrelationId: Guid.Empty,
            NodeId: nodeId,
            IcdCounter: 42u,
            Timestamp: ts);

        var json = JsonSerializer.Serialize(original, JsonOptions);
        var deserialized = JsonSerializer.Deserialize<MatterIcdCheckinEvent>(json, JsonOptions);

        deserialized.Should().NotBeNull();
        deserialized!.CorrelationId.Should().Be(Guid.Empty,
            "ICD check-in events are streamed (not request-correlated); CorrelationId is always Guid.Empty");
        deserialized.NodeId.Should().Be(nodeId,
            "ulong NodeId must survive the JSON round-trip without truncation");
        deserialized.IcdCounter.Should().Be(42u,
            "IcdCounter must round-trip correctly");
        deserialized.Timestamp.Should().BeCloseTo(ts, TimeSpan.FromMilliseconds(1));
    }

    [Fact]
    public void MatterIcdCheckinEvent_CorrelationId_IsAlwaysEmpty()
    {
        var evt = new MatterIcdCheckinEvent(Guid.Empty, 99UL, 0u, DateTimeOffset.UtcNow);
        evt.CorrelationId.Should().Be(Guid.Empty,
            "ICD check-in events are streamed (Guid.Empty = not correlated to any request)");
    }

    [Fact]
    public void MatterIcdCheckinEvent_OmittedFromJson_WhenNull()
    {
        var evt = new MatterIcdCheckinEvent(Guid.Empty, 1UL, 0u, DateTimeOffset.UtcNow);
        var json = JsonSerializer.Serialize(evt, JsonOptions);
        json.Should().Contain("nodeId").And.Contain("icdCounter").And.Contain("correlationId");
    }

    [Fact]
    public void IcdCheckin_DataKind_IsMatterIcdCheckin()
    {
        MatterAdapterSessionFrames.DataKinds.IcdCheckin.Should().Be("matterIcdCheckin");
    }

    [Fact]
    public void IcdCheckin_DataKind_IsDistinctFromOtherStreams()
    {
        MatterAdapterSessionFrames.DataKinds.IcdCheckin
            .Should().NotBe(MatterAdapterSessionFrames.DataKinds.ClusterEvent,
                "ICD check-in must have its own dataKind — not piggyback on cluster events");
        MatterAdapterSessionFrames.DataKinds.IcdCheckin
            .Should().NotBe(MatterAdapterSessionFrames.DataKinds.ClusterSubscribeEvent,
                "ICD check-in must have its own dataKind — not piggyback on attribute reports");
    }

    [Fact]
    public void MatterCommissionResponse_IsIcd_DefaultsToFalse()
    {
        var resp = new MatterCommissionResponse(Guid.NewGuid(), true, 1UL, 0, 0, 0);
        resp.IsIcd.Should().BeFalse(
            because: "IsIcd must default to false so an adapter message may omit it");
    }

    [Fact]
    public void MatterCommissionResponse_IcdCounter_DefaultsToNull()
    {
        var resp = new MatterCommissionResponse(Guid.NewGuid(), true, 1UL, 0, 0, 0);
        resp.IcdCounter.Should().BeNull(
            because: "IcdCounter must default to null");
    }

    [Fact]
    public void MatterCommissionResponse_IsIcd_True_RoundTrips()
    {
        var original = new MatterCommissionResponse(Guid.NewGuid(), true, 1UL, 0, 0, 0,
            IsIcd: true, IcdCounter: 7u);

        var json = JsonSerializer.Serialize(original, JsonOptions);
        var deserialized = JsonSerializer.Deserialize<MatterCommissionResponse>(json, JsonOptions);

        deserialized!.IsIcd.Should().BeTrue("IsIcd=true must survive the JSON round-trip");
        deserialized.IcdCounter.Should().Be(7u, "IcdCounter=7 must survive the JSON round-trip");
    }

    [Fact]
    public void MatterCommissionResponse_IsIcd_False_OmitsFieldsWhenDefault()
    {
        var original = new MatterCommissionResponse(Guid.NewGuid(), true, 1UL, 0, 0, 0);
        var json = JsonSerializer.Serialize(original, JsonOptions);
        var deserialized = JsonSerializer.Deserialize<MatterCommissionResponse>(json, JsonOptions);

        deserialized!.IsIcd.Should().BeFalse("IsIcd must deserialize to false when absent or false");
        deserialized.IcdCounter.Should().BeNull("IcdCounter must deserialize to null when absent");
    }

    [Fact]
    public void MatterCommissionResponse_JsonWithoutIcdFields_DeserializesWithDefaults()
    {
        var jsonWithoutField = """
            {
              "correlationId": "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
              "success": true,
              "nodeId": 42,
              "vendorId": 0,
              "productId": 0,
              "deviceTypeId": 0
            }
            """;

        var deserialized = JsonSerializer.Deserialize<MatterCommissionResponse>(jsonWithoutField, JsonOptions);

        deserialized.Should().NotBeNull();
        deserialized!.NodeId.Should().Be(42UL);
        deserialized.IsIcd.Should().BeFalse(
            because: "a commission response without isIcd must default to false (not throw)");
        deserialized.IcdCounter.Should().BeNull(
            because: "a commission response without icdCounter must default to null");
    }

    [Fact]
    public void MatterIcdCheckinEvent_IcdCounter_LargeValue_RoundTrips()
    {
        var original = new MatterIcdCheckinEvent(Guid.Empty, 99UL, uint.MaxValue, DateTimeOffset.UtcNow);

        var json = JsonSerializer.Serialize(original, JsonOptions);
        var deserialized = JsonSerializer.Deserialize<MatterIcdCheckinEvent>(json, JsonOptions);

        deserialized!.IcdCounter.Should().Be(uint.MaxValue,
            because: "uint.MaxValue IcdCounter must round-trip without truncation");
    }

    [Fact]
    public void Source_transport_and_error_survive_the_round_trip()
    {
        var original = new MatterThreadStatusEvent(
            false, "Home", null, DateTimeOffset.Parse("2026-09-30T09:00:00Z"))
        {
            Source = MatterThreadSources.BorderRouter,
            Transport = "rest",
            Error = "border router unreachable",
        };

        var json = JsonSerializer.Serialize(original, JsonOptions);
        var back = JsonSerializer.Deserialize<MatterThreadStatusEvent>(json, JsonOptions);

        back.Should().Be(original);
    }

    [Fact]
    public void Border_routers_read_as_the_adapter_sends_them_and_are_null_when_the_adapter_does_not_browse()
    {
        const string sent =
            """
            {"isOnline":false,"source":"none","timestamp":"2026-09-30T09:00:00Z",
             "configuredExtendedPanId":"dead00beef00cafe",
             "borderRouters":[{"instanceName":"Acme Hub","extendedAddress":"aabbccddeeff0011","extendedPanId":"dead00beef00cafe",
               "borderAgentId":"00112233445566778899aabbccddeeff","networkName":"HomeMesh","vendorName":"Acme","modelName":"Hub1",
               "threadVersion":"1.4.0","role":"leader","partitionId":"01020304","hasActiveTimestamp":true,"activeTimestamp":"0000000001230064",
               "addresses":["192.0.2.20","fd00::20"],"restUrl":"http://192.0.2.20:8081"},
              {"instanceName":"Bare","extendedAddress":"0000000000000002","extendedPanId":"dead00beef00cafe","hasActiveTimestamp":false}]}
            """;

        var status = JsonSerializer.Deserialize<MatterThreadStatusEvent>(sent, JsonOptions)!;

        status.ConfiguredExtendedPanId.Should().Be("dead00beef00cafe");
        status.BorderRouters.Should().HaveCount(2);
        var full = status.BorderRouters![0];
        full.Role.Should().Be("leader");
        full.PartitionId.Should().Be("01020304");
        full.HasActiveTimestamp.Should().BeTrue();
        full.ActiveTimestamp.Should().Be("0000000001230064");
        status.BorderRouters[1].ActiveTimestamp.Should().BeNull();
        full.Addresses.Should().Equal("192.0.2.20", "fd00::20");
        full.RestUrl.Should().Be("http://192.0.2.20:8081");
        status.BorderRouters[1].Addresses.Should().BeEmpty("a router with no address field is not a null list");

        var withoutBrowse = JsonSerializer.Deserialize<MatterThreadStatusEvent>(
            """{"isOnline":true,"timestamp":"2026-09-30T09:00:00Z"}""", JsonOptions)!;
        withoutBrowse.BorderRouters.Should().BeNull();
        withoutBrowse.ConfiguredExtendedPanId.Should().BeNull();
    }

    [Fact]
    public void Border_routers_survive_the_round_trip()
    {
        var original = new MatterThreadStatusEvent(true, null, null, DateTimeOffset.Parse("2026-09-30T09:00:00Z"))
        {
            BorderRouters =
            [
                new MatterBorderRouter("Acme Hub", "aabbccddeeff0011", "dead00beef00cafe")
                {
                    Role = "router", Addresses = ["192.0.2.5"], RestUrl = "http://192.0.2.5:8081",
                },
            ],
        };

        var back = JsonSerializer.Deserialize<MatterThreadStatusEvent>(JsonSerializer.Serialize(original, JsonOptions), JsonOptions)!;

        back.BorderRouters.Should().BeEquivalentTo(original.BorderRouters);
    }
}
