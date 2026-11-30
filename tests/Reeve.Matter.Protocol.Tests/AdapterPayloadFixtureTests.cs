using AwesomeAssertions;

namespace Reeve.Matter.Protocol.Tests;

public sealed class AdapterPayloadFixtureTests
{
    [Fact]
    public void The_ble_proxy_link_status_declares_the_fields_the_adapter_sends()
    {
        WireFixture.AssertAdapterPayload<MatterBleProxyLinkStatusEvent>("ble-proxy-link-status");

        WireFixture.Read<MatterBleProxyLinkStatusEvent>("ble-proxy-link-status", "untrusted").ErrorReason
            .Should().Be(ErrorReasonCodes.CertificateUntrusted);
        WireFixture.Read<MatterBleProxyLinkStatusEvent>("ble-proxy-link-status", "insecure").ErrorReason
            .Should().Be(ErrorReasonCodes.PlainTransportRefused);
        WireFixture.Read<MatterBleProxyLinkStatusEvent>("ble-proxy-link-status", "connected").ErrorReason.Should().BeNull();
    }

    [Fact]
    public void The_cluster_event_declares_the_fields_the_adapter_sends_and_binds_a_64_bit_node_id()
    {
        WireFixture.AssertAdapterPayload<MatterClusterEventReceived>("cluster-event");

        var full = WireFixture.Read<MatterClusterEventReceived>("cluster-event", "full");
        full.NodeId.Should().Be(0x1122334455667788UL);
        full.CorrelationId.Should().Be(Guid.Empty);
        full.PayloadJson.Should().Be("{\"0\":true}");
        WireFixture.Read<MatterClusterEventReceived>("cluster-event", "withoutPayload").PayloadJson.Should().BeNull();
    }

    [Fact]
    public void The_icd_checkin_declares_the_fields_the_adapter_sends()
    {
        WireFixture.AssertAdapterPayload<MatterIcdCheckinEvent>("icd-checkin");

        WireFixture.Read<MatterIcdCheckinEvent>("icd-checkin", "checkin").NodeId.Should().Be(0x1122334455667788UL);
    }

    [Fact]
    public void The_ota_availability_entry_declares_the_fields_the_adapter_sends_and_reads_an_absent_one_as_null()
    {
        WireFixture.AssertAdapterPayload<MatterOtaAvailableUpdate>("ota-available");

        var minimal = WireFixture.Read<MatterOtaAvailableUpdate>("ota-available", "minimal");
        (minimal.ImageSizeBytes, minimal.ReleaseNotesUrl, minimal.AvailableSoftwareVersionString).Should().Be(((long?)null, (string?)null, (string?)null));
    }

    [Fact]
    public void The_subscription_keep_alive_declares_the_fields_the_adapter_sends()
    {
        WireFixture.AssertAdapterPayload<MatterSubscriptionKeepAliveEvent>("subscription-keep-alive");
    }

    [Fact]
    public void The_subscription_established_event_carries_the_interval_the_publisher_granted()
    {
        WireFixture.AssertAdapterPayload<MatterSubscriptionEstablishedEvent>("subscription-established");

        WireFixture.Read<MatterSubscriptionEstablishedEvent>("subscription-established", "established")
            .GrantedMaxIntervalSeconds.Should().Be(900);
    }

    [Fact]
    public void The_get_dataset_response_declares_the_fields_a_success_and_a_refusal_send()
    {
        WireFixture.AssertAdapterPayload<MatterGetThreadDatasetResponse>("thread-dataset-response");

        WireFixture.Read<MatterGetThreadDatasetResponse>("thread-dataset-response", "notConfigured").ErrorCode
            .Should().Be(MatterThreadDatasetErrorCodes.ThreadDisabled);
        WireFixture.Read<MatterGetThreadDatasetResponse>("thread-dataset-response", "unavailable").ErrorCode
            .Should().Be(MatterThreadDatasetErrorCodes.TbrReadFailed);
    }

    [Fact]
    public void The_node_reachability_event_declares_the_fields_the_adapter_sends_for_the_event_and_each_node()
    {
        WireFixture.AssertAdapterPayload<MatterNodeReachabilityEvent>("node-reachability");

        var nodes = WireFixture.Read<MatterNodeReachabilityEvent>("node-reachability", "nodes").Nodes;
        nodes.Should().NotBeNull();
        nodes![0].NodeId.Should().Be(0x1122334455667788UL);
        nodes[0].AddressCount.Should().Be(0, "zero known addresses is the diagnostic, not a blank");
        WireFixture.Read<MatterNodeReachabilityEvent>("node-reachability", "emptyFabric").Nodes.Should().NotBeNull().And.BeEmpty();
    }

    [Fact]
    public void The_read_shared_dataset_response_declares_the_fields_a_success_and_a_refusal_send()
    {
        WireFixture.AssertAdapterPayload<MatterReadSharedThreadDatasetResponse>("read-shared-dataset-response");

        WireFixture.Read<MatterReadSharedThreadDatasetResponse>("read-shared-dataset-response", "refused").ErrorCode
            .Should().Be(MatterSharedDatasetErrorCodes.Rejected);
    }

    [Fact]
    public void The_sharing_code_offers_response_declares_the_fields_the_adapter_sends_for_the_response_and_each_offer()
    {
        WireFixture.AssertAdapterPayload<MatterListSharingCodeOffersResponse>("list-sharing-code-offers-response");
    }

    [Fact]
    public void The_set_thread_network_response_declares_the_fields_an_accepted_and_a_refused_change_send()
    {
        WireFixture.AssertAdapterPayload<MatterSetThreadNetworkResponse>("set-thread-network-response");

        WireFixture.Read<MatterSetThreadNetworkResponse>("set-thread-network-response", "refused").ErrorCode
            .Should().Be(MatterThreadNetworkErrorCodes.SourceConfigured);
    }

    [Fact]
    public void The_vendor_schema_answer_declares_the_fields_the_adapter_sends_except_the_message_only_the_plugin_sets()
    {
        WireFixture.AssertAdapterPayload<MatterVendorSchemaLoadResponse>("vendor-schema-load-response", "errorMessage");

        var clusters = WireFixture.Read<MatterVendorSchemaLoadResponse>("vendor-schema-load-response", "response").Clusters;
        clusters.Select(c => c.Status).Should().Equal(VendorSchemaStatuses.Loaded, VendorSchemaStatuses.Error);
    }
}
