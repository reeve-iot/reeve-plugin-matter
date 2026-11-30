using System.Text.Json.Nodes;
using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Xunit;

namespace Reeve.Plugins.Matter.Tests.VendorPacks;

public sealed class VendorPackCommandTests
{
    private static DeviceCommand Effect(string token) =>
        DeviceCommand.Single(DeviceType.Light, DeviceCommandValue.OpenEnum("light.effect", token));

    private static void ForgetWhatCommissioningSent(MatterStateHarness h)
    {
        h.Adapter.InvokeRequests.Clear();
        h.Adapter.WriteRequests.Clear();
    }

    [Fact]
    public async Task Choosing_an_effect_invokes_the_vendor_command_on_the_vendor_endpoint()
    {
        var h = await AcmeDevice.CommissionAsync();
        ForgetWhatCommissioningSent(h);

        await h.Plugin.SendDeviceCommandAsync(AcmeDevice.LightSource, Effect("fire"), CancellationToken.None);

        var invoke = h.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.NodeId.Should().Be(AcmeDevice.NodeId);
        invoke.EndpointId.Should().Be((ushort)2);
        invoke.ClusterId.Should().Be(AcmePack.EffectsCluster);
        invoke.CommandId.Should().Be(AcmePack.StartEffect);
        invoke.CommandJson.Should().Be("""{"0":19}""");
    }

    [Fact]
    public async Task Setting_the_speed_scales_it_onto_the_device_range()
    {
        var h = await AcmeDevice.CommissionAsync();
        h.Adapter.InvokeRequests.Clear();

        await h.Plugin.SendDeviceCommandAsync(AcmeDevice.LightSource,
            DeviceCommand.Single(DeviceType.Light, DeviceCommandValue.Number("light.effectSpeed", 50)),
            CancellationToken.None);

        h.Adapter.InvokeRequests.Should().ContainSingle(r =>
            r.EndpointId == 2 && r.CommandId == AcmePack.SetSpeed && r.CommandJson == """{"0":128}""");
    }

    [Fact]
    public async Task Without_the_pack_the_same_effect_is_untranslatable()
    {
        var h = await AcmeDevice.CommissionAsync(loadPacks: false);
        ForgetWhatCommissioningSent(h);

        var act = () => h.Plugin.SendDeviceCommandAsync(AcmeDevice.LightSource, Effect("fire"), CancellationToken.None);

        await act.Should().ThrowAsync<MatterCommandNotTranslatableException>();
        h.Adapter.InvokeRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task An_effect_the_device_does_not_offer_is_refused_and_nothing_is_sent()
    {
        var h = await AcmeDevice.CommissionAsync(modelCode: 8);
        ForgetWhatCommissioningSent(h);

        var act = () => h.Plugin.SendDeviceCommandAsync(
            AcmeDevice.LightSource, Effect("rainbow"), CancellationToken.None);

        await act.Should().ThrowAsync<MatterCommandNotTranslatableException>().WithMessage("*rainbow*");
        h.Adapter.InvokeRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task Turning_music_mode_on_sends_the_vendor_command_with_a_boolean()
    {
        var h = await AcmeDevice.CommissionAsync(music: true,
            http: new StubHttpHandler().ServeAcme(manifest: AcmePack.WithMusic()));
        ForgetWhatCommissioningSent(h);

        await h.Plugin.SendDeviceCommandAsync(AcmeDevice.LightSource,
            DeviceCommand.Single(DeviceType.Light, DeviceCommandValue.Toggle("light.musicMode", true)),
            CancellationToken.None);

        h.Adapter.InvokeRequests.Should().ContainSingle(r =>
            r.EndpointId == 2 && r.CommandId == AcmePack.SetMusic && r.CommandJson == """{"0":true}""");
    }

    [Fact]
    public async Task A_refused_value_beside_a_good_one_stops_the_good_one_too()
    {
        var h = await AcmeDevice.CommissionAsync();
        ForgetWhatCommissioningSent(h);

        var act = () => h.Plugin.SendDeviceCommandAsync(AcmeDevice.LightSource, new DeviceCommand(DeviceType.Light,
            [DeviceCommandValue.OpenEnum("light.effect", "fire"),
             DeviceCommandValue.OpenEnum("light.effect", "disco")]), CancellationToken.None);

        await act.Should().ThrowAsync<MatterCommandNotTranslatableException>().WithMessage("*disco*");
        h.Adapter.InvokeRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_refused_pack_value_holds_back_the_standard_value_beside_it()
    {
        var h = await AcmeDevice.CommissionAsync(modelCode: 8);
        ForgetWhatCommissioningSent(h);

        var act = () => h.Plugin.SendDeviceCommandAsync(AcmeDevice.LightSource, new DeviceCommand(DeviceType.Light,
            [DeviceCommandValue.Toggle("light.isOn", true),
             DeviceCommandValue.OpenEnum("light.effect", "rainbow")]), CancellationToken.None);

        await act.Should().ThrowAsync<MatterCommandNotTranslatableException>().WithMessage("*rainbow*");
        h.Adapter.InvokeRequests.Should().BeEmpty("the whole command is refused before any of it is sent");
        h.Adapter.WriteRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_mixed_command_sends_the_vendor_value_and_the_standard_one()
    {
        var h = await AcmeDevice.CommissionAsync();
        ForgetWhatCommissioningSent(h);

        await h.Plugin.SendDeviceCommandAsync(AcmeDevice.LightSource, new DeviceCommand(DeviceType.Light,
            [DeviceCommandValue.Toggle("light.isOn", true),
             DeviceCommandValue.OpenEnum("light.effect", "rainbow")]), CancellationToken.None);

        h.Adapter.InvokeRequests.Should().ContainSingle(r => r.ClusterId == AcmePack.EffectsCluster
            && r.EndpointId == 2 && r.CommandJson == """{"0":4}""");
        h.Adapter.InvokeRequests.Should().ContainSingle(r => r.ClusterId == MatterClusterMapper.ClusterOnOff
            && r.EndpointId == 1);
    }

    [Fact]
    public async Task A_device_refusal_reaches_the_caller()
    {
        var h = await AcmeDevice.CommissionAsync();
        ForgetWhatCommissioningSent(h);
        h.Adapter.InvokeSuccess = false;

        var act = () => h.Plugin.SendDeviceCommandAsync(AcmeDevice.LightSource, Effect("fire"), CancellationToken.None);

        await act.Should().ThrowAsync<MatterCommandFailedException>();
        h.Adapter.InvokeRequests.Should().ContainSingle("the refusal came from the device, so the invoke was sent");
    }

    [Fact]
    public async Task A_command_carrying_nothing_is_still_untranslatable()
    {
        var h = await AcmeDevice.CommissionAsync();
        ForgetWhatCommissioningSent(h);

        var act = () => h.Plugin.SendDeviceCommandAsync(
            AcmeDevice.LightSource, new DeviceCommand(DeviceType.Light, []), CancellationToken.None);

        await act.Should().ThrowAsync<MatterCommandNotTranslatableException>();
    }

    [Fact]
    public async Task Each_node_plans_for_itself_so_the_effect_goes_to_the_node_addressed()
    {
        var h = await AcmeDevice.CommissionAsync();
        await AcmeDevice.CommissionNodeAsync(h, 43);
        ForgetWhatCommissioningSent(h);

        await h.Plugin.SendDeviceCommandAsync("43:1", Effect("fire"), CancellationToken.None);

        h.Adapter.InvokeRequests.Should().ContainSingle().Which.NodeId.Should().Be(43UL);
    }

    private static async Task<MatterStateHarness> WithClearAsync(JsonNode? clear = null, uint[]? accepted = null) =>
        await AcmeDevice.CommissionAsync(
            accepted: accepted ?? [AcmePack.StartEffect, AcmePack.SetSpeed, AcmePack.StopEffect],
            http: new StubHttpHandler().ServeAcme(manifest: AcmePack.WithClear(clear)));

    [Fact]
    public async Task Choosing_none_sends_the_clear_command_with_no_arguments()
    {
        var h = await WithClearAsync();
        ForgetWhatCommissioningSent(h);

        await h.Plugin.SendDeviceCommandAsync(AcmeDevice.LightSource, Effect("none"), CancellationToken.None);

        var invoke = h.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.ClusterId.Should().Be(AcmePack.EffectsCluster);
        invoke.CommandId.Should().Be(AcmePack.StopEffect);
        invoke.CommandJson.Should().Be("{}");
    }

    [Fact]
    public async Task An_empty_value_clears_the_field_the_way_a_text_control_does()
    {
        var h = await WithClearAsync();
        ForgetWhatCommissioningSent(h);

        await h.Plugin.SendDeviceCommandAsync(AcmeDevice.LightSource, Effect(""), CancellationToken.None);

        h.Adapter.InvokeRequests.Should().ContainSingle(r => r.CommandId == AcmePack.StopEffect);
    }

    [Fact]
    public async Task A_clear_may_carry_constants()
    {
        var h = await WithClearAsync(
            JsonNode.Parse("""{"command":"StartEffect","fields":{"Effect":0,"Transition":7}}"""),
            accepted: [AcmePack.StartEffect, AcmePack.SetSpeed]);
        ForgetWhatCommissioningSent(h);

        await h.Plugin.SendDeviceCommandAsync(AcmeDevice.LightSource, Effect("none"), CancellationToken.None);

        h.Adapter.InvokeRequests.Should().ContainSingle(r =>
            r.CommandId == AcmePack.StartEffect && r.CommandJson == """{"0":0,"1":7}""");
    }

    [Fact]
    public async Task Without_a_clear_none_is_refused_and_is_named_in_no_offered_list()
    {
        var h = await AcmeDevice.CommissionAsync();
        ForgetWhatCommissioningSent(h);

        var act = () => h.Plugin.SendDeviceCommandAsync(AcmeDevice.LightSource, Effect("none"), CancellationToken.None);

        var thrown = await act.Should().ThrowAsync<MatterCommandNotTranslatableException>();
        thrown.Which.Message.Should().Contain("it offers rainbow, fire, twinkle");
        h.Adapter.InvokeRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task With_a_clear_the_refusal_for_an_unknown_token_names_none_among_the_offered()
    {
        var h = await WithClearAsync();
        ForgetWhatCommissioningSent(h);

        var act = () => h.Plugin.SendDeviceCommandAsync(AcmeDevice.LightSource, Effect("disco"), CancellationToken.None);

        var thrown = await act.Should().ThrowAsync<MatterCommandNotTranslatableException>();
        thrown.Which.Message.Should().Contain("it offers none, rainbow, fire, twinkle");
    }
}
