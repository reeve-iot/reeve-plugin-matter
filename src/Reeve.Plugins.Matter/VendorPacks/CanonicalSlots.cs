using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;

namespace Reeve.Plugins.Matter.VendorPacks;

public enum CanonicalSlotKind { OpenEnum, Number, Toggle }

public sealed record CanonicalSlot(
    string Key, CanonicalSlotKind Kind, Type DescriptorType, PropertyInfo DescriptorProperty,
    Type StateType, PropertyInfo StateProperty, string DisplayName, string? Unit);

public static class CanonicalSlots
{
    internal sealed record KnownSlot(string Key, CanonicalSlotKind Kind,
        [DynamicallyAccessedMembers(SlotMembers)][property: DynamicallyAccessedMembers(SlotMembers)] Type Descriptor,
        [DynamicallyAccessedMembers(SlotMembers)][property: DynamicallyAccessedMembers(SlotMembers)] Type State,
        string Property, string DisplayName, string? Unit);

    private const DynamicallyAccessedMemberTypes SlotMembers =
        DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicMethods;

    internal static readonly IReadOnlyList<KnownSlot> Known =
    [
        new("light.effect", CanonicalSlotKind.OpenEnum, typeof(DiscoveredLightDevice), typeof(LightDevice), "Effect",
            "Effect", null),
        new("light.effectSpeed", CanonicalSlotKind.Number, typeof(DiscoveredLightDevice), typeof(LightDevice),
            "EffectSpeed", "Effect speed", "percent"),
        new("light.musicMode", CanonicalSlotKind.Toggle, typeof(DiscoveredLightDevice), typeof(LightDevice),
            "MusicMode", "Music mode", null),
        new("light.musicEffect", CanonicalSlotKind.OpenEnum, typeof(DiscoveredLightDevice), typeof(LightDevice),
            "MusicEffect", "Music effect", null),
    ];

    private static readonly ConcurrentDictionary<Type, MethodInfo?> CloneMethods = new();
    private static readonly Lazy<IReadOnlyDictionary<string, CanonicalSlot>> ResolvedKnown = new(() => BuildTable(Known));

    public static CanonicalSlot? Resolve(string key) => ResolvedKnown.Value.GetValueOrDefault(key);

    internal static CanonicalSlot? Resolve(string key, IReadOnlyList<KnownSlot> known) =>
        BuildTable(known).GetValueOrDefault(key);

    private static IReadOnlyDictionary<string, CanonicalSlot> BuildTable(IReadOnlyList<KnownSlot> known)
    {
        var table = new Dictionary<string, CanonicalSlot>(StringComparer.Ordinal);
        foreach (var slot in known)
        {
            var resolved = ResolveSlot(slot);
            if (resolved is not null) table[slot.Key] = resolved;
        }
        return table;
    }

    private static CanonicalSlot? ResolveSlot(KnownSlot known)
    {
        try
        {
            var descriptor = known.Descriptor.GetProperty(known.Property);
            var state = known.State.GetProperty(known.Property);

            if (descriptor?.SetMethod is null || state?.SetMethod is null) return null;
            if (!DescriptorTypeFits(known.Kind, descriptor.PropertyType)) return null;
            if (!StateTypeFits(known.Kind, state.PropertyType)) return null;
            if (CloneMethod(known.Descriptor) is null) return null;
            if (CloneMethod(known.State) is null) return null;

            return new CanonicalSlot(known.Key, known.Kind, known.Descriptor, descriptor, known.State, state,
                known.DisplayName, known.Unit);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    private static bool DescriptorTypeFits(CanonicalSlotKind kind, Type type) => kind switch
    {
        CanonicalSlotKind.OpenEnum => type == typeof(DiscoveredEnumFeature),
        CanonicalSlotKind.Number => type == typeof(DiscoveredNumericFeature),
        CanonicalSlotKind.Toggle => type == typeof(DiscoveredToggleFeature),
        _ => false,
    };

    private static bool StateTypeFits(CanonicalSlotKind kind, Type type)
    {
        if (kind == CanonicalSlotKind.OpenEnum) return type == typeof(string);
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        if (kind == CanonicalSlotKind.Toggle) return underlying == typeof(bool);
        return underlying == typeof(int) || underlying == typeof(long) || underlying == typeof(double);
    }

    private static MethodInfo? CloneMethod([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)] Type type)
    {
        if (CloneMethods.TryGetValue(type, out var known)) return known;
        var method = type.GetMethod("<Clone>$");
        CloneMethods.TryAdd(type, method);
        return method;
    }

    public static T With<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)] T>(
        T record, PropertyInfo property, object? value) where T : class
    {
        var type = record.GetType();
        if (!property.DeclaringType!.IsInstanceOfType(record))
            throw new InvalidOperationException(
                $"{property.Name} is declared on {property.DeclaringType.Name}, not on {type.Name}.");

        var clone = CloneMethod(typeof(T))
            ?? throw new InvalidOperationException($"{typeof(T).Name} is not a record: no <Clone>$ method.");
        var copy = (T)clone.Invoke(record, null)!;
        property.SetValue(copy, value);
        return copy;
    }
}
