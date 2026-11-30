using System.Text.Json.Nodes;
using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.Plugins.Matter.VendorPacks;
using Xunit;

namespace Reeve.Plugins.Matter.Tests.VendorPacks;

public sealed class VendorBindingClaimTests
{
    private static PlannedField Field(string canonical, string? manifest = null) =>
        VendorBindingEngine
            .Plan(VendorBindingPlanTests.Node(), VendorBindingPlanTests.Snapshot(manifest), DateTimeOffset.UnixEpoch)
            .Fields.Single(f => f.Binding.Canonical == canonical);

    private static PlannedField Effect() => Field("light.effect");

    private static PlannedField Speed() => Field("light.effectSpeed");

    [Fact]
    public void An_effect_token_becomes_the_table_value_on_the_vendor_endpoint()
    {
        var (invokes, rest) = VendorBindingEngine.Claim(
            [DeviceCommandValue.OpenEnum("light.effect", "twinkle"), DeviceCommandValue.Toggle("light.isOn", true)],
            [Effect()]);

        invokes.Should().ContainSingle().Which.Should().Be(
            new VendorInvoke(2, AcmePack.EffectsCluster, AcmePack.StartEffect, """{"0":30}""", "light.effect"));
        rest.Should().ContainSingle(v => v.Key == "light.isOn");
    }

    [Fact]
    public void An_enum_token_is_accepted_as_well_as_an_open_enum_one() =>
        VendorBindingEngine.Claim([DeviceCommandValue.Enum("light.effect", "fire")], [Effect()])
            .Invokes.Single().CommandJson.Should().Be("""{"0":19}""");

    [Fact]
    public void A_value_no_field_claims_is_left_for_the_standard_path()
    {
        var (invokes, rest) = VendorBindingEngine.Claim(
            [DeviceCommandValue.Number("light.brightness", 40)], [Effect()]);

        invokes.Should().BeEmpty();
        rest.Should().ContainSingle(v => v.Key == "light.brightness");
    }

    [Fact]
    public void A_canonical_key_in_another_casing_is_not_the_one_the_pack_bound()
    {
        var (invokes, rest) = VendorBindingEngine.Claim(
            [DeviceCommandValue.OpenEnum("Light.Effect", "fire")], [Effect()]);

        invokes.Should().BeEmpty();
        rest.Should().ContainSingle(v => v.Key == "Light.Effect");
    }

    [Fact]
    public void A_token_the_device_does_not_offer_is_refused_before_anything_is_sent()
    {
        var act = () => VendorBindingEngine.Claim([DeviceCommandValue.OpenEnum("light.effect", "disco")], [Effect()]);

        var message = act.Should().Throw<VendorCommandRefusedException>().WithMessage("*disco*").Which.Message;
        message.Should().Contain("rainbow, fire, twinkle");
    }

    [Fact]
    public void A_refusal_after_a_claim_leaves_no_invoke_behind()
    {
        var claimed = new List<VendorInvoke>();
        var act = () => claimed.AddRange(VendorBindingEngine.Claim(
            [DeviceCommandValue.OpenEnum("light.effect", "fire"),
             DeviceCommandValue.OpenEnum("light.effect", "disco")],
            [Effect()]).Invokes);

        act.Should().Throw<VendorCommandRefusedException>();
        claimed.Should().BeEmpty("a claim is all or nothing, so the first value's invoke never escapes");
    }

    [Fact]
    public void A_token_is_escaped_where_it_is_quoted_back()
    {
        var act = () => VendorBindingEngine.Claim(
            [DeviceCommandValue.OpenEnum("light.effect", "fire‮ocsid")], [Effect()]);

        var message = act.Should().Throw<VendorCommandRefusedException>().Which.Message;
        message.Should().NotContain("‮").And.Contain("\\u202E");
    }

    [Fact]
    public void A_long_offer_list_is_named_only_as_far_as_it_reads()
    {
        var many = string.Join(",", Enumerable.Range(0, 40).Select(i => $"\"t{i}\": {i}"));
        var manifest = AcmePack.ManifestWith(m =>
            m["profiles"]!["entries"]!["7"]!["tables"]!["effects"] = JsonNode.Parse($"{{{many}}}"));

        var act = () => VendorBindingEngine.Claim(
            [DeviceCommandValue.OpenEnum("light.effect", "disco")], [Field("light.effect", manifest)]);

        var message = act.Should().Throw<VendorCommandRefusedException>().Which.Message;
        message.Should().Contain("t0, t1").And.Contain("…").And.NotContain("t20");
    }

    [Fact]
    public void A_list_field_given_no_token_is_refused()
    {
        var act = () => VendorBindingEngine.Claim([DeviceCommandValue.Number("light.effect", 3)], [Effect()]);

        act.Should().Throw<VendorCommandRefusedException>().WithMessage("*light.effect*");
    }

    [Fact]
    public void A_number_is_scaled()
    {
        VendorBindingEngine.Claim([DeviceCommandValue.Number("light.effectSpeed", 50)], [Speed()])
            .Invokes.Single().Should().Be(
                new VendorInvoke(2, AcmePack.EffectsCluster, AcmePack.SetSpeed, """{"0":128}""", "light.effectSpeed"));
    }

    [Theory]
    [InlineData(1000d, 255)]
    [InlineData(-1000d, 1)]
    [InlineData(double.NaN, 1)]
    public void A_number_outside_the_canonical_range_is_clamped_to_what_the_device_takes(double asked, int sent) =>
        VendorBindingEngine.Claim([DeviceCommandValue.Number("light.effectSpeed", asked)], [Speed()])
            .Invokes.Single().CommandJson.Should().Be($$"""{"0":{{sent}}}""");

    [Fact]
    public void A_number_field_given_no_number_is_refused()
    {
        var act = () => VendorBindingEngine.Claim(
            [DeviceCommandValue.OpenEnum("light.effectSpeed", "fast")], [Speed()]);

        act.Should().Throw<VendorCommandRefusedException>().WithMessage("*light.effectSpeed*");
    }

    [Fact]
    public void A_field_with_neither_a_list_nor_a_scale_is_refused_rather_than_faulting()
    {
        var speed = Speed();
        var neither = speed with { Binding = speed.Binding with { Scale = null } };

        var act = () => VendorBindingEngine.Claim(
            [DeviceCommandValue.Number("light.effectSpeed", 50)], [neither]);

        act.Should().Throw<VendorCommandRefusedException>().WithMessage("*light.effectSpeed*");
    }

    [Fact]
    public void A_second_field_for_one_canonical_is_ignored_rather_than_fatal()
    {
        var effect = Effect();
        var duplicate = effect with { VendorEndpointId = 9 };

        var invokes = VendorBindingEngine.Claim(
            [DeviceCommandValue.OpenEnum("light.effect", "fire")], [effect, duplicate]).Invokes;

        invokes.Should().ContainSingle().Which.EndpointId.Should().Be((ushort)2);
    }

    [Fact]
    public void A_constant_in_the_template_rides_along()
    {
        var manifest = AcmePack.ManifestWith(m =>
            m["bindings"]![0]!["command"]!["fields"] = new JsonObject
            {
                ["Transition"] = 4,
                ["Effect"] = "$value",
            });

        VendorBindingEngine.Claim(
                [DeviceCommandValue.OpenEnum("light.effect", "fire")], [Field("light.effect", manifest)])
            .Invokes.Single().CommandJson.Should().Be("""{"0":19,"1":4}""");
    }

    private static readonly uint[] MusicCommands = [AcmePack.StartEffect, AcmePack.SetSpeed, AcmePack.SetMusic];

    private static PlannedField Music(string canonical) =>
        VendorBindingEngine
            .Plan(VendorBindingPlanTests.Node(accepted: MusicCommands,
                    reported: [AcmePack.ActiveEffect, AcmePack.MusicOn, AcmePack.MusicEffectAttribute]),
                VendorBindingPlanTests.Snapshot(AcmePack.WithMusic()), DateTimeOffset.UnixEpoch)
            .Fields.Single(f => f.Binding.Canonical == canonical);

    [Fact]
    public void An_on_off_value_goes_out_as_a_json_boolean() =>
        VendorBindingEngine.Claim([DeviceCommandValue.Toggle("light.musicMode", true)], [Music("light.musicMode")])
            .Invokes.Single().Should().Be(new VendorInvoke(
                2, AcmePack.EffectsCluster, AcmePack.SetMusic, """{"0":true}""", "light.musicMode"));

    [Fact]
    public void A_boolean_constant_rides_beside_a_table_value() =>
        VendorBindingEngine.Claim(
                [DeviceCommandValue.OpenEnum("light.musicEffect", "sparkle")], [Music("light.musicEffect")])
            .Invokes.Single().CommandJson.Should().Be("""{"0":true,"1":2}""");

    [Fact]
    public void An_on_off_field_given_anything_but_on_or_off_is_refused()
    {
        var act = () => VendorBindingEngine.Claim(
            [DeviceCommandValue.Number("light.musicMode", 1)], [Music("light.musicMode")]);

        act.Should().Throw<VendorCommandRefusedException>().WithMessage("*on or off*");
    }

    [Fact]
    public void Nothing_at_all_claims_nothing_at_all()
    {
        var (invokes, rest) = VendorBindingEngine.Claim([], [Effect()]);

        invokes.Should().BeEmpty();
        rest.Should().BeEmpty();
    }
}
