using System.Reflection;
using System.Reflection.Emit;
using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter.VendorPacks;
using Xunit;

namespace Reeve.Plugins.Matter.Tests.VendorPacks;

public sealed class CanonicalSlotsTests
{
    [Fact]
    public void Light_effect_resolves_to_the_descriptor_and_state_properties()
    {
        var slot = CanonicalSlots.Resolve("light.effect")!;

        slot.Kind.Should().Be(CanonicalSlotKind.OpenEnum);
        slot.DescriptorType.Should().Be(typeof(DiscoveredLightDevice));
        slot.DescriptorProperty.Should().BeSameAs(typeof(DiscoveredLightDevice).GetProperty("Effect"));
        slot.StateType.Should().Be(typeof(LightDevice));
        slot.StateProperty.Should().BeSameAs(typeof(LightDevice).GetProperty("Effect"));
        slot.DisplayName.Should().Be("Effect");
        slot.Unit.Should().BeNull();
    }

    [Fact]
    public void Effect_speed_resolves_exactly_when_the_running_sdk_has_it()
    {
        var present = typeof(LightDevice).GetProperty("EffectSpeed") is not null;

        (CanonicalSlots.Resolve("light.effectSpeed") is not null).Should().Be(present);
    }

    [Fact]
    public void The_music_fields_are_canonical_slots_a_pack_may_bind()
    {
        var mode = CanonicalSlots.Resolve("light.musicMode")!;
        mode.Kind.Should().Be(CanonicalSlotKind.Toggle);
        mode.DescriptorProperty.Should().BeSameAs(typeof(DiscoveredLightDevice).GetProperty("MusicMode"));
        mode.DisplayName.Should().Be("Music mode");

        var effect = CanonicalSlots.Resolve("light.musicEffect")!;
        effect.Kind.Should().Be(CanonicalSlotKind.OpenEnum);
        effect.StateProperty.Should().BeSameAs(typeof(LightDevice).GetProperty("MusicEffect"));
        effect.DisplayName.Should().Be("Music effect");
    }

    [Fact]
    public void An_unlisted_key_does_not_resolve() => CanonicalSlots.Resolve("light.brightness").Should().BeNull();

    [Fact]
    public void The_known_table_lists_light_effect_speed_as_a_number_with_display_name_and_unit()
    {
        var known = CanonicalSlots.Known.Single(k => k.Key == "light.effectSpeed");

        known.Kind.Should().Be(CanonicalSlotKind.Number);
        known.DisplayName.Should().Be("Effect speed");
        known.Unit.Should().Be("percent");
    }

    [Fact]
    public void With_sets_an_init_only_property_on_a_copy()
    {
        var light = new DiscoveredLightDevice("1:1", "Lamp", null, new DiscoveredToggleFeature("on_off", "Power", true));
        var feature = new DiscoveredEnumFeature("light.effect", "Effect", true, ["fire"]);

        var copy = CanonicalSlots.With(light, typeof(DiscoveredLightDevice).GetProperty("Effect")!, feature);

        copy.Effect.Should().BeSameAs(feature);
        light.Effect.Should().BeNull("the original is untouched");
    }

    [Fact]
    public void With_sets_a_property_through_the_abstract_TypedDiscoveredDevice_base()
    {
        var light = new DiscoveredLightDevice("1:1", "Lamp", null, new DiscoveredToggleFeature("on_off", "Power", true));
        var feature = new DiscoveredEnumFeature("light.effect", "Effect", true, ["fire"]);
        var property = typeof(DiscoveredLightDevice).GetProperty(nameof(DiscoveredLightDevice.Effect))!;

        var copy = (DiscoveredLightDevice)CanonicalSlots.With<TypedDiscoveredDevice>(light, property, feature);

        copy.Effect.Should().BeSameAs(feature);
        light.Effect.Should().BeNull("the original is untouched");
    }

    private abstract record FakeBase(string Id);
    private sealed record FakeDescriptor(string Id) : FakeBase(Id) { public DiscoveredNumericFeature? EffectSpeed { get; init; } }
    private sealed record FakeWith(string Id) : FakeBase(Id) { public int? EffectSpeed { get; init; } }
    private sealed record FakeWithout(string Id) : FakeBase(Id);
    private sealed record FakeWrongType(string Id) : FakeBase(Id) { public string? EffectSpeed { get; init; } }
    private sealed record FakeDescriptorWrongType(string Id) : FakeBase(Id) { public string? EffectSpeed { get; init; } }
    private sealed class FakePlain { public int? EffectSpeed { get; init; } }
    private record FakeHiddenBase { public int? EffectSpeed { get; init; } }
    private sealed record FakeHidden : FakeHiddenBase { public new string? EffectSpeed { get; init; } }

    private static IReadOnlyList<CanonicalSlots.KnownSlot> FakeTable(Type descriptorType, Type stateType) =>
    [
        new("fake.speed", CanonicalSlotKind.Number, descriptorType, stateType, "EffectSpeed", "Speed", null),
    ];

    private static IReadOnlyList<CanonicalSlots.KnownSlot> FakeSpeedTable(Type stateType) =>
        FakeTable(typeof(FakeDescriptor), stateType);

    private sealed record FakeToggleDescriptor(string Id) : FakeBase(Id) { public DiscoveredToggleFeature? Music { get; init; } }
    private sealed record FakeToggleState(string Id) : FakeBase(Id) { public bool? Music { get; init; } }
    private sealed record FakeToggleStateNotNullable(string Id) : FakeBase(Id) { public bool Music { get; init; } }
    private sealed record FakeToggleStateNumber(string Id) : FakeBase(Id) { public int? Music { get; init; } }

    private static IReadOnlyList<CanonicalSlots.KnownSlot> FakeToggleTable(Type descriptorType, Type stateType) =>
    [
        new("fake.music", CanonicalSlotKind.Toggle, descriptorType, stateType, "Music", "Music", null),
    ];

    private static Type BuildTypeWithAmbiguousCloneMethod()
    {
        var module = AssemblyBuilder
            .DefineDynamicAssembly(new AssemblyName("CanonicalSlotsTests.Dynamic"), AssemblyBuilderAccess.Run)
            .DefineDynamicModule("Main");
        var type = module.DefineType("FakeAmbiguousClone", TypeAttributes.Public | TypeAttributes.Class);

        var field = type.DefineField("_effectSpeed", typeof(int?), FieldAttributes.Private);
        var property = type.DefineProperty("EffectSpeed", PropertyAttributes.None, typeof(int?), null);

        var getter = type.DefineMethod("get_EffectSpeed",
            MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.HideBySig,
            typeof(int?), Type.EmptyTypes);
        var getterIl = getter.GetILGenerator();
        getterIl.Emit(OpCodes.Ldarg_0);
        getterIl.Emit(OpCodes.Ldfld, field);
        getterIl.Emit(OpCodes.Ret);

        var setter = type.DefineMethod("set_EffectSpeed",
            MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.HideBySig,
            null, [typeof(int?)]);
        var setterIl = setter.GetILGenerator();
        setterIl.Emit(OpCodes.Ldarg_0);
        setterIl.Emit(OpCodes.Ldarg_1);
        setterIl.Emit(OpCodes.Stfld, field);
        setterIl.Emit(OpCodes.Ret);

        property.SetGetMethod(getter);
        property.SetSetMethod(setter);

        foreach (var parameters in new[] { Type.EmptyTypes, [typeof(int)] })
        {
            var clone = type.DefineMethod("<Clone>$", MethodAttributes.Public, type, parameters);
            var cloneIl = clone.GetILGenerator();
            cloneIl.Emit(OpCodes.Ldnull);
            cloneIl.Emit(OpCodes.Ret);
        }

        return type.CreateType();
    }

    [Fact]
    public void Resolve_matches_a_numeric_state_property_against_the_fake_table() =>
        CanonicalSlots.Resolve("fake.speed", FakeSpeedTable(typeof(FakeWith))).Should().NotBeNull();

    [Fact]
    public void Resolve_returns_null_when_the_state_type_lacks_the_property() =>
        CanonicalSlots.Resolve("fake.speed", FakeSpeedTable(typeof(FakeWithout))).Should().BeNull();

    [Fact]
    public void Resolve_returns_null_when_the_state_property_type_does_not_fit() =>
        CanonicalSlots.Resolve("fake.speed", FakeSpeedTable(typeof(FakeWrongType))).Should().BeNull();

    [Fact]
    public void Resolve_returns_null_when_the_descriptor_property_type_does_not_fit() =>
        CanonicalSlots.Resolve("fake.speed", FakeTable(typeof(FakeDescriptorWrongType), typeof(FakeWith)))
            .Should().BeNull();

    [Fact]
    public void Resolve_returns_null_when_the_state_type_is_not_a_record() =>
        CanonicalSlots.Resolve("fake.speed", FakeSpeedTable(typeof(FakePlain))).Should().BeNull();

    [Fact]
    public void Resolve_returns_null_when_the_property_is_ambiguous() =>
        CanonicalSlots.Resolve("fake.speed", FakeSpeedTable(typeof(FakeHidden))).Should().BeNull();

    [Fact]
    public void A_slot_with_an_ambiguous_clone_method_resolves_to_null_while_other_slots_still_resolve()
    {
        var ambiguous = BuildTypeWithAmbiguousCloneMethod();
        IReadOnlyList<CanonicalSlots.KnownSlot> known =
        [
            new("fake.speed", CanonicalSlotKind.Number, typeof(FakeDescriptor), typeof(FakeWith), "EffectSpeed",
                "Speed", null),
            new("fake.brokenClone", CanonicalSlotKind.Number, typeof(FakeDescriptor), ambiguous, "EffectSpeed",
                "Speed", null),
        ];

        CanonicalSlots.Resolve("fake.brokenClone", known).Should().BeNull();
        CanonicalSlots.Resolve("fake.speed", known).Should().NotBeNull();
    }

    [Fact]
    public void With_sets_through_the_abstract_base_and_leaves_the_original_untouched()
    {
        var original = new FakeWith("x");
        var property = typeof(FakeWith).GetProperty(nameof(FakeWith.EffectSpeed))!;

        var copy = (FakeWith)CanonicalSlots.With<FakeBase>(original, property, 42);

        copy.EffectSpeed.Should().Be(42);
        original.EffectSpeed.Should().BeNull();
    }

    [Fact]
    public void A_toggle_slot_resolves_onto_a_toggle_feature_and_a_bool()
    {
        var slot = CanonicalSlots.Resolve("fake.music",
            FakeToggleTable(typeof(FakeToggleDescriptor), typeof(FakeToggleState)));

        slot.Should().NotBeNull();
        slot!.Kind.Should().Be(CanonicalSlotKind.Toggle);
        slot.DescriptorProperty.PropertyType.Should().Be(typeof(DiscoveredToggleFeature));
    }

    [Fact]
    public void A_toggle_slot_takes_a_non_nullable_bool_too() =>
        CanonicalSlots.Resolve("fake.music",
            FakeToggleTable(typeof(FakeToggleDescriptor), typeof(FakeToggleStateNotNullable))).Should().NotBeNull();

    [Fact]
    public void A_toggle_slot_pointing_at_a_number_does_not_resolve() =>
        CanonicalSlots.Resolve("fake.music",
            FakeToggleTable(typeof(FakeToggleDescriptor), typeof(FakeToggleStateNumber))).Should().BeNull();

    [Fact]
    public void A_toggle_slot_pointing_at_a_numeric_feature_does_not_resolve() =>
        CanonicalSlots.Resolve("fake.music",
            FakeToggleTable(typeof(FakeDescriptor), typeof(FakeToggleState))).Should().BeNull();
}
