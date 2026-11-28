namespace Reeve.Plugins.Matter.Tests.VendorPacks;

internal static class AcmeDevice
{
    public const ulong NodeId = 42;
    public const string LightSource = "42:1";

    public static async Task<MatterStateHarness> CommissionAsync(
        uint modelCode = 7, uint[]? accepted = null, bool loadPacks = true, bool plugNotLight = false,
        StubHttpHandler? http = null, Reeve.PluginAbstractions.ObjectStorage.IObjectStorage? storage = null,
        bool oneEndpoint = false, Reeve.PluginAbstractions.IPluginDistributedCache? cache = null,
        Action<MatterStateHarness>? before = null, bool twoLights = false, bool music = false)
    {
        var h = MatterStateHarness.CreateWithVendorPacks(
            AcmePack.Url, http ?? new StubHttpHandler().ServeAcme(), new LeaseTable().For("a"), storage, cache);
        before?.Invoke(h);
        if (loadPacks) await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        if (oneEndpoint) StageOneEndpoint(h, modelCode, accepted);
        else if (twoLights) StageTwoLights(h, modelCode, accepted);
        else Stage(h, modelCode, accepted, plugNotLight);
        if (music) StageMusic(h);
        await CommissionNodeAsync(h, NodeId);
        return h;
    }

    private static void StageMusic(MatterStateHarness h) =>
        h.Adapter.SetClusterForEndpoint(2, AcmePack.EffectsCluster,
            $$"""{"{{AcmePack.ActiveEffect}}":4,"{{AcmePack.MusicOn}}":false,"{{AcmePack.MusicEffectAttribute}}":1,"65531":[{{AcmePack.ActiveEffect}},{{AcmePack.MusicOn}},{{AcmePack.MusicEffectAttribute}}],"65529":[{{AcmePack.StartEffect}},{{AcmePack.SetSpeed}},{{AcmePack.SetMusic}}],"65528":[]}""");

    private static void StageTwoLights(MatterStateHarness h, uint modelCode, uint[]? accepted)
    {
        Stage(h, modelCode, accepted, plugNotLight: false);
        h.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            $$"""{"0":[{"0":269,"1":1}],"1":[6,8,29,{{AcmePack.InfoCluster}},{{AcmePack.EffectsCluster}}]}""");
        h.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterDescriptor,
            $$"""{"0":[{"0":269,"1":1}],"1":[6,8,29,{{AcmePack.InfoCluster}},{{AcmePack.EffectsCluster}}]}""");
        h.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterOnOff, """{"0":true}""");
        h.Adapter.SetClusterForEndpoint(2, 8, """{"0":128}""");
        h.Adapter.SetClusterForEndpoint(1, AcmePack.InfoCluster,
            $$"""{"{{AcmePack.ModelCode}}":{{modelCode}},"65531":[{{AcmePack.ModelCode}}],"65529":[],"65528":[]}""");
        var acceptedIds = string.Join(",", accepted ?? [AcmePack.StartEffect, AcmePack.SetSpeed]);
        h.Adapter.SetClusterForEndpoint(1, AcmePack.EffectsCluster,
            $$"""{"{{AcmePack.ActiveEffect}}":4,"65531":[{{AcmePack.ActiveEffect}}],"65529":[{{acceptedIds}}],"65528":[]}""");
    }

    public static MatterStateHarness ReplicaOver(MatterStateHarness owner) =>
        MatterStateHarness.CreateWithVendorPacks(AcmePack.Url, new StubHttpHandler().ServeAcme(),
            new LeaseTable().For("b"), owner.Storage, instanceId: owner.InstanceId, adapter: owner.Adapter);

    public static async Task CommissionNodeAsync(MatterStateHarness h, ulong nodeId)
    {
        var node = h.MakeNode(nodeId, label: "Acme Strip") with { VendorId = AcmePack.VendorId };
        await h.FabricStore().SaveNodeAsync(node, CancellationToken.None);
        await h.Plugin.EmitDiscoveryForNodeAsync(node, "Acme Strip", CancellationToken.None);
    }

    private static void StageOneEndpoint(MatterStateHarness h, uint modelCode, uint[]? accepted)
    {
        Stage(h, modelCode, accepted, plugNotLight: false);
        h.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":22,"1":1}],"1":[29],"3":[]}""");
        h.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            $$"""{"0":[{"0":269,"1":1}],"1":[6,8,29,{{AcmePack.InfoCluster}},{{AcmePack.EffectsCluster}}]}""");
        h.Adapter.SetClusterForEndpoint(1, AcmePack.InfoCluster,
            $$"""{"{{AcmePack.ModelCode}}":{{modelCode}},"65531":[{{AcmePack.ModelCode}}],"65529":[],"65528":[]}""");
        var acceptedIds = string.Join(",", accepted ?? [AcmePack.StartEffect, AcmePack.SetSpeed]);
        h.Adapter.SetClusterForEndpoint(1, AcmePack.EffectsCluster,
            $$"""{"{{AcmePack.ActiveEffect}}":4,"65531":[{{AcmePack.ActiveEffect}}],"65529":[{{acceptedIds}}],"65528":[]}""");
    }

    private static void Stage(MatterStateHarness h, uint modelCode, uint[]? accepted, bool plugNotLight)
    {
        h.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":22,"1":1}],"1":[29],"3":[1,2]}""");
        h.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor, plugNotLight
            ? """{"0":[{"0":266,"1":1}],"1":[6,29]}"""
            : """{"0":[{"0":269,"1":1}],"1":[6,8,29]}""");
        h.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0":true}""");
        h.Adapter.SetClusterForEndpoint(1, 8, """{"0":128}""");
        h.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterDescriptor,
            $$"""{"0":[],"1":[29,{{AcmePack.InfoCluster}},{{AcmePack.EffectsCluster}}]}""");
        h.Adapter.SetClusterForEndpoint(2, AcmePack.InfoCluster,
            $$"""{"{{AcmePack.ModelCode}}":{{modelCode}},"65531":[{{AcmePack.ModelCode}}],"65529":[],"65528":[]}""");
        var acceptedIds = string.Join(",", accepted ?? [AcmePack.StartEffect, AcmePack.SetSpeed]);
        h.Adapter.SetClusterForEndpoint(2, AcmePack.EffectsCluster,
            $$"""{"{{AcmePack.ActiveEffect}}":4,"65531":[{{AcmePack.ActiveEffect}}],"65529":[{{acceptedIds}}],"65528":[]}""");
    }
}
