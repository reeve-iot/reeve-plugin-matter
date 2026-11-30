using System.Text.Json.Nodes;
using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.Plugins.Matter.VendorPacks;
using Xunit;

namespace Reeve.Plugins.Matter.Tests.VendorPacks;

public sealed class VendorPackApplyStateTests
{
    private static readonly Guid DeviceId = Guid.Parse("11111111-2222-3333-4444-555555555555");

    private static string ManifestWithSpeedState() => AcmePack.ManifestWith(manifest =>
        manifest["bindings"]!.AsArray()[1]!["state"] = new JsonObject { ["attribute"] = "ActiveEffect" });

    private static IReadOnlyList<PlannedField> Fields(string? manifest = null) =>
        VendorBindingEngine.Plan(VendorBindingPlanTests.Node(), VendorBindingPlanTests.Snapshot(manifest),
            DateTimeOffset.UnixEpoch).For("42:1").ToList();

    private static PlannedField Field(string canonical, string? manifest = null) =>
        Fields(manifest).Single(f => f.Binding.Canonical == canonical);

    private static Dictionary<uint, string> Snapshot(string activeEffect) =>
        new() { [AcmePack.EffectsCluster] = $$"""{"{{AcmePack.ActiveEffect}}":{{activeEffect}}}""" };

    private static LightDevice Light(string? effect = null) =>
        new(DeviceId, "42:1", "Acme Strip", true, DateTimeOffset.UnixEpoch, IsOn: true, Effect: effect);

    private static (CanonicalDevice Device, List<VendorPackIssue> Issues) Apply(
        CanonicalDevice device, IReadOnlyDictionary<uint, string> snapshot, IEnumerable<PlannedField> fields)
    {
        var issues = new List<VendorPackIssue>();
        return (VendorBindingEngine.ApplyState(device, snapshot, fields, issues.Add), issues);
    }

    [Fact]
    public void A_table_value_becomes_its_token()
    {
        var (device, issues) = Apply(Light(), Snapshot("19"), [Field("light.effect")]);

        ((LightDevice)device).Effect.Should().Be("fire");
        issues.Should().BeEmpty();
    }

    [Fact]
    public void A_scaled_attribute_reads_back_through_its_scale()
    {
        var (device, issues) = Apply(Light(), Snapshot("128"),
            [Field("light.effectSpeed", ManifestWithSpeedState())]);

        ((LightDevice)device).EffectSpeed.Should().Be(50);
        issues.Should().BeEmpty();
    }

    [Fact]
    public void Every_field_of_the_device_reaches_the_same_state()
    {
        var (device, issues) = Apply(Light(), Snapshot("19"), Fields(ManifestWithSpeedState()));

        ((LightDevice)device).Effect.Should().Be("fire");
        ((LightDevice)device).EffectSpeed.Should().Be(7);
        issues.Should().BeEmpty();
    }

    [Fact]
    public void A_value_the_standard_mapping_already_published_is_kept()
    {
        var (device, issues) = Apply(Light(effect: "solid"), Snapshot("19"), [Field("light.effect")]);

        ((LightDevice)device).Effect.Should().Be("solid");
        issues.Should().BeEmpty();
    }

    [Fact]
    public void A_binding_the_pack_gave_no_state_attribute_reads_nothing()
    {
        var (device, issues) = Apply(Light(), Snapshot("128"), [Field("light.effectSpeed")]);

        ((LightDevice)device).EffectSpeed.Should().BeNull();
        issues.Should().BeEmpty();
    }

    [Fact]
    public void A_cluster_the_snapshot_does_not_hold_changes_nothing_and_reports_nothing()
    {
        var (device, issues) = Apply(Light(), new Dictionary<uint, string>(), [Field("light.effect")]);

        ((LightDevice)device).Effect.Should().BeNull();
        issues.Should().BeEmpty();
    }

    [Fact]
    public void A_value_that_is_not_a_number_changes_nothing_and_reports_nothing()
    {
        var (device, issues) = Apply(Light(), Snapshot("\"19\""), [Field("light.effect")]);

        ((LightDevice)device).Effect.Should().BeNull();
        issues.Should().BeEmpty();
    }

    [Fact]
    public void A_field_that_does_not_apply_to_this_device_is_skipped()
    {
        var outlet = new OutletDevice(DeviceId, "42:1", "Acme Strip", true, DateTimeOffset.UnixEpoch, []);

        var (device, issues) = Apply(outlet, Snapshot("19"), [Field("light.effect")]);

        device.Should().BeSameAs(outlet);
        issues.Should().BeEmpty();
    }

    [Fact]
    public void An_unknown_device_value_names_the_pack_the_field_and_the_value()
    {
        var (device, issues) = Apply(Light(), Snapshot("77"), [Field("light.effect")]);

        ((LightDevice)device).Effect.Should().BeNull();
        var issue = issues.Should().ContainSingle().Subject;
        issue.Level.Should().Be(VendorPackIssueLevel.RuntimeState);
        issue.Pack.Should().Be("acme");
        issue.Locator.Should().Be("42:1 › light.effect");
        issue.Message.Should().Contain("77");
    }

    private static PlannedField ClearingEffect(string manifest) =>
        VendorBindingEngine.Plan(
                VendorBindingPlanTests.Node(accepted: [AcmePack.StartEffect, AcmePack.SetSpeed, AcmePack.StopEffect]),
                VendorBindingPlanTests.Snapshot(manifest), DateTimeOffset.UnixEpoch)
            .For("42:1").Single(f => f.Binding.Canonical == "light.effect");

    [Fact]
    public void A_device_value_the_clear_names_reads_back_as_none_and_raises_no_issue()
    {
        var field = ClearingEffect(AcmePack.WithClear(
            JsonNode.Parse("""{"command":"StopEffect","state":[0,65535]}""")));

        var (device, issues) = Apply(Light(), Snapshot("65535"), [field]);

        ((LightDevice)device).Effect.Should().Be("none");
        issues.Should().BeEmpty();
    }

    [Fact]
    public void A_table_value_wins_over_a_clear_that_also_names_it()
    {
        var field = ClearingEffect(AcmePack.WithClear(
            JsonNode.Parse("""{"command":"StopEffect","state":19}""")));

        var (device, issues) = Apply(Light(), Snapshot("19"), [field]);

        ((LightDevice)device).Effect.Should().Be("fire");
        issues.Should().BeEmpty();
    }

    [Fact]
    public void A_device_value_nobody_names_still_reads_null_and_raises_one_issue()
    {
        var field = ClearingEffect(AcmePack.WithClear());

        var (device, issues) = Apply(Light(), Snapshot("999"), [field]);

        ((LightDevice)device).Effect.Should().BeNull();
        issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.RuntimeState);
    }

    private static PlannedField MusicMode() =>
        VendorBindingEngine.Plan(
                VendorBindingPlanTests.Node(accepted: [AcmePack.StartEffect, AcmePack.SetSpeed, AcmePack.SetMusic],
                    reported: [AcmePack.ActiveEffect, AcmePack.MusicOn, AcmePack.MusicEffectAttribute]),
                VendorBindingPlanTests.Snapshot(AcmePack.WithMusic()), DateTimeOffset.UnixEpoch)
            .For("42:1").Single(f => f.Binding.Canonical == "light.musicMode");

    private static Dictionary<uint, string> MusicSnapshot(string on) =>
        new() { [AcmePack.EffectsCluster] = $$"""{"{{AcmePack.MusicOn}}":{{on}}}""" };

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    [InlineData("1", true)]
    [InlineData("0", false)]
    public void An_on_off_attribute_reads_back_as_a_boolean(string reported, bool expected)
    {
        var (device, issues) = Apply(Light(), MusicSnapshot(reported), [MusicMode()]);

        ((LightDevice)device).MusicMode.Should().Be(expected);
        issues.Should().BeEmpty();
    }

    [Fact]
    public void An_on_off_attribute_reporting_neither_reads_null_and_raises_one_issue()
    {
        var (device, issues) = Apply(Light(), MusicSnapshot("7"), [MusicMode()]);

        ((LightDevice)device).MusicMode.Should().BeNull();
        issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.RuntimeState && i.Message.Contains("on"));
    }

    [Fact]
    public void An_on_off_attribute_not_yet_reported_is_a_field_still_waiting()
    {
        var (device, issues) = Apply(Light(), Snapshot("19"), [MusicMode()]);

        ((LightDevice)device).MusicMode.Should().BeNull();
        issues.Should().BeEmpty();
    }
}
