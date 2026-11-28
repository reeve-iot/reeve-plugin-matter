namespace Reeve.Matter.Protocol.Tests;

public sealed class PluginPayloadFixtureTests
{
    private static readonly Guid Command = Guid.Parse("00000000-0000-4000-8000-000000000006");
    private const string Dataset = "0e080000000000010000000300000f35060004001fffe0";

    [Fact]
    public void A_read_shared_dataset_request_writes_the_code_and_the_named_hub_and_omits_an_unnamed_one()
    {
        WireFixture.AssertPluginPayloads("command-requests",
            ("readSharedDataset", new MatterReadSharedThreadDatasetRequest(Command, "987654321", "Hall")),
            ("readSharedDatasetAnyHub", new MatterReadSharedThreadDatasetRequest(Command, "987654321")));
    }

    [Fact]
    public void A_list_sharing_code_offers_request_carries_only_its_correlation()
    {
        WireFixture.AssertPluginPayloads("command-requests", ("listSharingCodeOffers", new MatterListSharingCodeOffersRequest(Command)));
    }

    [Fact]
    public void A_set_thread_network_request_writes_an_explicit_null_to_forget_the_network()
    {
        WireFixture.AssertPluginPayloads("command-requests",
            ("setThreadNetwork", new MatterSetThreadNetworkRequest(Command, Dataset)),
            ("forgetThreadNetwork", new MatterSetThreadNetworkRequest(Command, null)));
    }

    [Fact]
    public void A_cancel_request_names_its_target_by_the_correlation_the_adapter_tracks()
    {
        WireFixture.AssertPluginPayloads("command-requests",
            ("cancelCommand", new MatterCancelCommandRequest(Guid.Parse("00000000-0000-4000-8000-000000000007"), Command)));
    }

    [Fact]
    public void A_vendor_schema_load_request_writes_every_member_the_adapter_reads()
    {
        var segment = new VendorSchemaStruct("Segment",
        [
            new VendorSchemaField(0, "Colour", new VendorSchemaType("uint32"), false, false),
            new VendorSchemaField(1, "Palette", new VendorSchemaType("list", "uint32"), true, false),
        ]);
        var cluster = new VendorSchemaCluster(
            0xFFF1FC10,
            "AcmeEffects",
            [
                new VendorSchemaAttribute(0xFFF10000, "ActiveEffect", new VendorSchemaType("uint8"), true, false),
                new VendorSchemaAttribute(0xFFF10001, "Segments", new VendorSchemaType("list", "Segment"), false, true),
            ],
            [
                new VendorSchemaCommand(0xFFF10000, "StartEffect", VendorSchemaDirections.Request, "StartEffectResponse",
                [
                    new VendorSchemaField(0, "Effect", new VendorSchemaType("uint8"), false, false),
                    new VendorSchemaField(1, "Speed", new VendorSchemaType("uint16"), true, true),
                    new VendorSchemaField(2, "Segments", new VendorSchemaType("list", "Segment"), false, false),
                ]),
                new VendorSchemaCommand(0xFFF10001, "StopEffect", VendorSchemaDirections.Request, null, []),
                new VendorSchemaCommand(0xFFF10002, "StartEffectResponse", VendorSchemaDirections.Response, null, []),
            ],
            [segment]);

        WireFixture.AssertPluginPayloads("vendor-schema-load-request",
            ("request", new MatterVendorSchemaLoadRequest(Guid.Parse("00000000-0000-4000-8000-000000000005"), new string('a', 64), [cluster])));
    }
}
