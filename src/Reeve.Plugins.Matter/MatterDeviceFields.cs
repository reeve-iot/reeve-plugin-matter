using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;

namespace Reeve.Plugins.Matter;

internal static class MatterDeviceFields
{
    private static readonly HashSet<string> NotFields =
    [
        "SourceId", "FriendlyName", "SourceTopic", "Id", "Type", "Online", "LastUpdateUtc", "ReportedKeys",
        "Replacements", "UnmappedProperties", "EqualityContract",
    ];

    private static readonly HashSet<string> Battery = ["BatteryLevel", "BatteryLow"];

    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> FieldProperties = new();

    public static IReadOnlySet<string> Typed(TypedDiscoveredDevice? device)
    {
        if (device is null) return new HashSet<string>();
        var node = JsonSerializer.SerializeToNode(
            device with { UnmappedProperties = null, Replacements = null }, MatterPluginJson.Default.TypedDiscoveredDevice)!.AsObject();
        return node
            .Where(p => p.Value is not null && p.Key != "deviceKind" && !NotFields.Contains(p.Key) && !Battery.Contains(p.Key))
            .Select(p => p.Key)
            .ToHashSet();
    }

    public static IReadOnlySet<string> Taken(TypedDiscoveredDevice? device) =>
        device is null
            ? new HashSet<string>()
            : Typed(device).Concat((device.UnmappedProperties ?? []).Select(p => "unmapped:" + p.Key)).ToHashSet();

    public static DiscoveredSensorDevice Merge(DiscoveredSensorDevice first, DiscoveredSensorDevice second) =>
        Fill(first, second) with { UnmappedProperties = Union(first.UnmappedProperties, second.UnmappedProperties, p => p.Key) };

    public static SensorDevice Merge(SensorDevice first, SensorDevice second) =>
        Fill(first, second) with { UnmappedProperties = Union(first.UnmappedProperties, second.UnmappedProperties, p => p.Key) };

    private static List<TItem>? Union<TItem>(IEnumerable<TItem>? first, IEnumerable<TItem>? second, Func<TItem, string> key)
    {
        var kept = (first ?? []).ToList();
        var held = kept.Select(key).ToHashSet();
        kept.AddRange((second ?? []).Where(item => held.Add(key(item))));
        return kept.Count == 0 ? null : kept;
    }

    private static T Fill<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicMethods)] T>(
        T first, T second) where T : class
    {
        var merged = (T)typeof(T).GetMethod("<Clone>$")!.Invoke(first, null)!;
        var properties = FieldProperties.GetOrAdd(
            typeof(T), type => PropertiesOf<T>().Where(p => !NotFields.Contains(p.Name)).ToArray());
        foreach (var property in properties)
        {
            if (property.GetValue(merged) is null && property.GetValue(second) is { } value) property.SetValue(merged, value);
        }

        return merged;
    }

    private static PropertyInfo[] PropertiesOf<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] T>() =>
        typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance);
}
