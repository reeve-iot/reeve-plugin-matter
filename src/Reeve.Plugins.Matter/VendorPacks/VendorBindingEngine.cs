using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;

namespace Reeve.Plugins.Matter.VendorPacks;

public sealed record PlannedField(
    string TargetSourceId, ushort VendorEndpointId, CompiledPack Pack, CompiledBinding Binding, CompiledTable? Table,
    CompiledClear? Clear)
{
    public IReadOnlyList<string> GetTokens() => Clear is null
        ? Table?.Tokens ?? []
        : [VendorPackManifestReader.ClearToken, .. Table?.Tokens ?? []];

    public string Signature =>
        $"{Binding.Canonical}={string.Join(',', GetTokens())}"
        + $"|{Bound(Binding.Scale?.CanonicalMin)}|{Bound(Binding.Scale?.CanonicalMax)}|{Binding.Slot.Unit}";

    private static string Bound(double? value) => value?.ToString("R", CultureInfo.InvariantCulture) ?? "";
}

public sealed record VendorInvoke(
    ushort EndpointId, uint ClusterId, uint CommandId, string CommandJson, string Canonical);

public sealed class VendorCommandRefusedException(string message) : Exception(message);

public sealed record VendorClusterMatch(
    ushort EndpointId, uint ClusterId, string Pack, string Version, string Hash, string? Profile,
    IReadOnlyList<string> PlannedFields);

public sealed record VendorNodePlan(
    int Generation, DateTimeOffset PlannedAtUtc, ulong NodeId, string StructureHash,
    IReadOnlyList<PlannedField> Fields,
    IReadOnlyDictionary<(ushort EndpointId, uint ClusterId), string> StateRedirects,
    IReadOnlyList<VendorClusterMatch> Matches, IReadOnlyList<VendorPackIssue> Issues)
{
    public IEnumerable<PlannedField> For(string sourceId) =>
        Fields.Where(f => string.Equals(f.TargetSourceId, sourceId, StringComparison.Ordinal));
}

public static class VendorBindingEngine
{
    public const string SelectorLocator = "profiles.selector";

    public static VendorNodePlan Plan(StoredNode node, VendorPackSnapshot snapshot, DateTimeOffset now)
    {
        var issues = new List<VendorPackIssue>();
        var structure = node.EndpointStructure ?? [];
        var fingerprint = StructureHashOf(node);
        var pack = snapshot.ForVendor(node.VendorId);
        var present = Present(pack, structure);
        if (pack is null || present.Count == 0)
            return new(snapshot.Generation, now, node.NodeId, fingerprint, [],
                new Dictionary<(ushort, uint), string>(), [], issues);

        var profile = SelectProfile(pack, present, issues);
        var devices = structure.Select(e => OwnSource(node.NodeId, e)).OfType<string>()
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var silent = structure.Where(Unclassified).Select(e => e.EndpointId).Order().ToArray();
        var candidates = BuildCandidates(node, pack, profile, present, devices, silent, issues);
        var (fields, redirects, planned) = ClaimCandidates(node, pack, candidates, issues);

        var matches = present
            .Select(p => new VendorClusterMatch(p.Endpoint.EndpointId, p.Cluster.ClusterId, pack.Name, pack.Version,
                pack.Hash, profile?.Name, planned.GetValueOrDefault((p.Endpoint.EndpointId, p.Cluster.ClusterId), [])))
            .ToArray();
        return new(snapshot.Generation, now, node.NodeId, fingerprint, fields, redirects, matches, issues);
    }

    private static List<Candidate> BuildCandidates(
        StoredNode node, CompiledPack pack, CompiledProfile? profile,
        List<(StoredEndpointStructure Endpoint, StoredManufacturerCluster Cluster)> present,
        string[] devices, ushort[] silent, List<VendorPackIssue> issues)
    {
        var candidates = new List<Candidate>();
        foreach (var (endpoint, cluster) in present)
        {
            var target = OwnSource(node.NodeId, endpoint)
                ?? (devices.Length == 1 && silent.Length == 0 ? devices[0] : null);
            foreach (var binding in pack.Bindings.Where(b => b.ClusterId == cluster.ClusterId))
            {
                var candidate = TryCandidate(node, pack, profile, endpoint, cluster, binding, target,
                    devices.Length, silent, issues);
                if (candidate is not null) candidates.Add(candidate);
            }
        }
        return candidates;
    }

    private static Candidate? TryCandidate(
        StoredNode node, CompiledPack pack, CompiledProfile? profile, StoredEndpointStructure endpoint,
        StoredManufacturerCluster cluster, CompiledBinding binding, string? target, int deviceCount, ushort[] silent,
        List<VendorPackIssue> issues)
    {
        var error = Refusal(endpoint, cluster, binding, target, deviceCount, silent);
        CompiledTable? table = null;
        if (error is null && binding.Table is { } name) error = TableRefusal(profile, name, out table);

        if (error is not null)
        {
            issues.Add(new(VendorPackIssueLevel.Binding, pack.Name,
                $"node {node.NodeId} › ep{endpoint.EndpointId} › {binding.Canonical}", error));
            return null;
        }

        var clear = binding.Clear;
        if (clear is not null && !cluster.AcceptedCommandIds.Contains(clear.CommandId))
        {
            issues.Add(new(VendorPackIssueLevel.Binding, pack.Name,
                $"node {node.NodeId} › ep{endpoint.EndpointId} › {binding.Canonical}",
                $"the device does not accept {clear.CommandName}, so {binding.Canonical} is offered "
                + $"without {VendorPackManifestReader.ClearToken}"));
            clear = null;
        }
        return new Candidate(endpoint.EndpointId, cluster.ClusterId, binding, table, target!, clear);
    }

    private static string? TableRefusal(CompiledProfile? profile, string name, out CompiledTable? table)
    {
        table = null;
        if (profile is null) return "no profile is selected for this device";
        if (!profile.Tables.TryGetValue(name, out table) || table.IsEmpty)
            return $"the {ManifestJson.Show(profile.Name)} profile has no {name} entries";
        return null;
    }

    private static (List<PlannedField> Fields, Dictionary<(ushort EndpointId, uint ClusterId), string> Redirects,
        Dictionary<(ushort Endpoint, uint Cluster), List<string>> Planned) ClaimCandidates(
        StoredNode node, CompiledPack pack, List<Candidate> candidates, List<VendorPackIssue> issues)
    {
        var fields = new List<PlannedField>();
        var redirects = new Dictionary<(ushort EndpointId, uint ClusterId), string>();
        var planned = new Dictionary<(ushort Endpoint, uint Cluster), List<string>>();
        foreach (var claim in candidates.GroupBy(c => (c.Target, c.Binding.Canonical)))
        {
            var endpoints = claim.Select(c => c.EndpointId).Distinct().ToArray();
            if (endpoints.Length > 1)
            {
                issues.Add(new(VendorPackIssueLevel.Binding, pack.Name, $"node {node.NodeId} › {claim.Key.Canonical}",
                    $"{string.Join(" and ", endpoints.Order().Select(e => $"ep{e}"))} each map {claim.Key.Canonical} "
                    + $"onto {claim.Key.Target}, so none of them is attached"));
                continue;
            }

            var chosen = claim.First();
            fields.Add(new PlannedField(
                chosen.Target, chosen.EndpointId, pack, chosen.Binding, chosen.Table, chosen.Clear));
            if (!planned.TryGetValue((chosen.EndpointId, chosen.ClusterId), out var list))
                planned[(chosen.EndpointId, chosen.ClusterId)] = list = [];
            list.Add(chosen.Binding.Canonical);
            var own = MatterPlugin.DeviceSourceId(node.NodeId, chosen.EndpointId);
            if (!string.Equals(chosen.Target, own, StringComparison.Ordinal))
                redirects[(chosen.EndpointId, chosen.ClusterId)] = chosen.Target;
        }
        return (fields, redirects, planned);
    }

    public static TypedDiscoveredDevice Decorate(
        TypedDiscoveredDevice device, IEnumerable<PlannedField> fields, List<VendorPackIssue> issues)
    {
        var result = device;
        foreach (var field in fields)
        {
            var slot = field.Binding.Slot;
            if (!slot.DescriptorType.IsInstanceOfType(result))
            {
                issues.Add(new(VendorPackIssueLevel.Binding, field.Pack.Name, $"{device.SourceId} › {slot.Key}",
                    $"{slot.Key} does not apply to a {result.GetType().Name}"));
                continue;
            }
            if (slot.DescriptorProperty.GetValue(result) is not null) continue;

            object feature = slot.Kind switch
            {
                CanonicalSlotKind.OpenEnum => new DiscoveredEnumFeature(slot.Key, slot.DisplayName, true, field.GetTokens()),
                CanonicalSlotKind.Toggle => new DiscoveredToggleFeature(slot.Key, slot.DisplayName, true),
                _ => new DiscoveredNumericFeature(slot.Key, slot.DisplayName, true,
                    field.Binding.Scale!.CanonicalMin, field.Binding.Scale.CanonicalMax, 1, slot.Unit),
            };
            result = CanonicalSlots.With(result, slot.DescriptorProperty, feature);
        }
        return result;
    }

    public static CanonicalDevice ApplyState(
        CanonicalDevice device, IReadOnlyDictionary<uint, string> snapshot, IEnumerable<PlannedField> fields,
        Action<VendorPackIssue> onIssue)
    {
        var result = device;
        foreach (var field in fields) result = ApplyField(result, device, snapshot, field, onIssue);
        return result;
    }

    private static CanonicalDevice ApplyField(
        CanonicalDevice result, CanonicalDevice device, IReadOnlyDictionary<uint, string> snapshot, PlannedField field,
        Action<VendorPackIssue> onIssue)
    {
        var slot = field.Binding.Slot;
        if (field.Binding.StateAttributeId is not { } attributeId || !slot.StateType.IsInstanceOfType(result))
            return result;
        if (slot.StateProperty.GetValue(result) is not null) return result;
        if (slot.Kind == CanonicalSlotKind.Toggle) return ApplyToggle(result, device, snapshot, field, attributeId, onIssue);
        if (ReadInteger(snapshot.GetValueOrDefault(field.Binding.ClusterId), attributeId) is not { } raw) return result;

        var value = field.Table is { } table
            ? TableStateValue(field, table, raw, device, onIssue)
            : ScaledStateValue(field, raw);
        return CanonicalSlots.With(result, slot.StateProperty, value);
    }

    private static CanonicalDevice ApplyToggle(
        CanonicalDevice result, CanonicalDevice device, IReadOnlyDictionary<uint, string> snapshot, PlannedField field,
        uint attributeId, Action<VendorPackIssue> onIssue)
    {
        var cluster = snapshot.GetValueOrDefault(field.Binding.ClusterId);
        if (!HasAttribute(cluster, attributeId)) return result;
        var on = ReadBoolean(cluster, attributeId);
        if (on is null)
            onIssue(RuntimeState(field, device, "the device's value for this switch is neither on nor off"));
        return CanonicalSlots.With(result, field.Binding.Slot.StateProperty, on);
    }

    private static object? TableStateValue(
        PlannedField field, CompiledTable table, long raw, CanonicalDevice device, Action<VendorPackIssue> onIssue)
    {
        object? value = table.TokenFor(raw)
            ?? (field.Clear is { } clear && clear.States.Contains(raw)
                ? VendorPackManifestReader.ClearToken
                : null);
        if (value is null)
            onIssue(RuntimeState(field, device, $"device value {raw} is not one this device's list names"));
        return value;
    }

    private static object ScaledStateValue(PlannedField field, long raw)
    {
        var property = field.Binding.Slot.StateProperty.PropertyType;
        return Convert.ChangeType(field.Binding.Scale!.ToCanonical(raw),
            Nullable.GetUnderlyingType(property) ?? property, CultureInfo.InvariantCulture);
    }

    private static VendorPackIssue RuntimeState(PlannedField field, CanonicalDevice device, string message) =>
        new(VendorPackIssueLevel.RuntimeState, field.Pack.Name,
            $"{device.SourceId} › {field.Binding.Slot.Key}", message);

    private const int MaxNamedTokens = 12;

    public static (IReadOnlyList<VendorInvoke> Invokes, IReadOnlyList<DeviceCommandValue> Remaining) Claim(
        IReadOnlyList<DeviceCommandValue> values, IEnumerable<PlannedField> fields)
    {
        var byKey = new Dictionary<string, PlannedField>(StringComparer.Ordinal);
        foreach (var field in fields) byKey.TryAdd(field.Binding.Canonical, field);

        var invokes = new List<VendorInvoke>();
        var rest = new List<DeviceCommandValue>();
        foreach (var value in values)
        {
            if (!byKey.TryGetValue(value.Key, out var field))
            {
                rest.Add(value);
                continue;
            }

            invokes.Add(ClearRequested(field, value)
                ? new VendorInvoke(field.VendorEndpointId, field.Binding.ClusterId, field.Clear!.CommandId,
                    CommandJson(field.Clear.Fields, null), field.Binding.Canonical)
                : new VendorInvoke(field.VendorEndpointId, field.Binding.ClusterId, field.Binding.CommandId,
                    CommandJson(field.Binding.Fields, DeviceValue(field, value)), field.Binding.Canonical));
        }
        return (invokes, rest);
    }

    private static bool ClearRequested(PlannedField field, DeviceCommandValue value) =>
        field.Clear is not null
        && (value.TokenValue ?? value.TextValue) is { } token
        && (token.Length == 0
            || string.Equals(token, VendorPackManifestReader.ClearToken, StringComparison.Ordinal));

    private static JsonValue DeviceValue(PlannedField field, DeviceCommandValue value)
    {
        var canonical = field.Binding.Canonical;
        if (field.Binding.Slot.Kind == CanonicalSlotKind.Toggle)
            return value.BoolValue is { } on
                ? JsonValue.Create(on)
                : throw new VendorCommandRefusedException($"{canonical} is on or off, and the command carries neither");
        if (field.Table is { } table)
        {
            var token = value.TokenValue ?? value.TextValue
                ?? throw new VendorCommandRefusedException($"{canonical} is chosen from {Offered(field.GetTokens())}");
            return table.Send(token) is { } sent
                ? JsonValue.Create(sent)
                : throw new VendorCommandRefusedException($"'{ManifestJson.Show(token)}' is not a {canonical} "
                    + $"this device offers; it offers {Offered(field.GetTokens())}");
        }

        if (field.Binding.Scale is not { } scale)
            throw new VendorCommandRefusedException($"{canonical} has neither a list nor a scale to carry a value");
        return value.NumberValue is { } number
            ? JsonValue.Create(scale.ToDevice(number))
            : throw new VendorCommandRefusedException($"{canonical} is a number, and the command carries none");
    }

    private static string Offered(IReadOnlyList<string> tokens) =>
        string.Join(", ", tokens.Take(MaxNamedTokens)) + (tokens.Count > MaxNamedTokens ? ", …" : "");

    private static string CommandJson(IReadOnlyList<CompiledField> fields, JsonNode? deviceValue)
    {
        var json = new JsonObject();
        foreach (var field in fields.OrderBy(f => f.Id))
            json[field.Id.ToString(CultureInfo.InvariantCulture)] = field.Constant is { } constant
                ? JsonNode.Parse(constant.GetRawText())
                : deviceValue?.DeepClone();
        return json.ToJsonString();
    }

    public static string Signature(IEnumerable<PlannedField> fields) =>
        string.Join(";", fields.OrderBy(f => f.Binding.Canonical, StringComparer.Ordinal).Select(f => f.Signature));

    private static string? OwnSource(ulong nodeId, StoredEndpointStructure endpoint) => endpoint.Outcome switch
    {
        MatterEndpointOutcomes.Device => MatterPlugin.DeviceSourceId(nodeId, endpoint.EndpointId),
        MatterEndpointOutcomes.Folded => MatterPlugin.DeviceSourceId(nodeId, MatterPlugin.RootEndpointId),
        _ => null,
    };

    private static bool Unclassified(StoredEndpointStructure endpoint) =>
        endpoint.EndpointId != MatterPlugin.RootEndpointId
        && OwnSource(0, endpoint) is null
        && (!endpoint.DescriptorRead || endpoint.Outcome == MatterEndpointOutcomes.Unreadable);

    private static bool Unanswered(StoredManufacturerCluster cluster) =>
        cluster.AttributeIds.Length == 0 && cluster.AcceptedCommandIds.Length == 0
        && cluster.GeneratedCommandIds.Length == 0 && cluster.AttributeValuesJson is null;

    internal static string StructureHashOf(StoredNode node) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new StructureHashInput(node.VendorId, node.EndpointStructure ?? []),
            MatterPluginJson.Default.StructureHashInput)));

    internal sealed record StructureHashInput(ushort VendorId, StoredEndpointStructure[] Structure);

    private sealed record Candidate(
        ushort EndpointId, uint ClusterId, CompiledBinding Binding, CompiledTable? Table, string Target,
        CompiledClear? Clear);

    private static List<(StoredEndpointStructure Endpoint, StoredManufacturerCluster Cluster)> Present(
        CompiledPack? pack, StoredEndpointStructure[] structure)
    {
        if (pack is null) return [];
        var known = pack.Clusters.Select(c => c.Id).ToHashSet();
        return structure
            .SelectMany(e => (e.ManufacturerClusters ?? []).Select(c => (Endpoint: e, Cluster: c)))
            .Where(p => known.Contains(p.Cluster.ClusterId))
            .ToList();
    }

    private static string? Refusal(
        StoredEndpointStructure endpoint, StoredManufacturerCluster cluster, CompiledBinding binding, string? target,
        int devices, ushort[] silent)
    {
        if (target is null) return NoTargetRefusal(devices, silent);
        if (!endpoint.ServerList.Contains(binding.ClusterId)) return "the endpoint does not list the cluster";
        if (Unanswered(cluster))
            return "the cluster did not answer when the node was interviewed, so what it supports is not known";
        if (!cluster.AcceptedCommandIds.Contains(binding.CommandId))
            return $"the device does not accept {binding.CommandName}";
        if (binding.StateAttributeId is { } id && !cluster.AttributeIds.Contains(id))
            return "the device does not report the state attribute";
        return null;
    }

    private static string NoTargetRefusal(int devices, ushort[] silent)
    {
        if (devices > 1)
            return $"the cluster sits on an endpoint without a device, and the node has {devices} devices, "
                + "so there is no single one to attach it to";
        if (silent.Length > 0)
            return "the cluster sits on an endpoint without a device, and "
                + $"{string.Join(" and ", silent.Select(e => $"ep{e}"))} did not answer, so the node's "
                + "device endpoints are not known";
        return "the cluster sits on an endpoint without a device, and the node has no device endpoint to "
            + "attach it to";
    }

    private static CompiledProfile? SelectProfile(
        CompiledPack pack, List<(StoredEndpointStructure Endpoint, StoredManufacturerCluster Cluster)> present,
        List<VendorPackIssue> issues)
    {
        if (pack.Profiles is not { } profiles) return null;
        var values = present
            .Where(p => p.Cluster.ClusterId == profiles.SelectorClusterId)
            .Select(p => ReadInteger(p.Cluster.AttributeValuesJson, profiles.SelectorAttributeId))
            .OfType<long>()
            .Distinct()
            .Order()
            .ToArray();
        if (values.Length == 0)
        {
            issues.Add(new(VendorPackIssueLevel.Profile, pack.Name, SelectorLocator,
                "the device's selector attribute has not been read, so no profile applies"));
            return null;
        }

        if (values.Length > 1)
        {
            issues.Add(new(VendorPackIssueLevel.Profile, pack.Name, SelectorLocator,
                $"the node reports {string.Join(" and ", values.Select(v => v.ToString(CultureInfo.InvariantCulture)))} "
                + "as its selector value, so no profile is chosen"));
            return null;
        }

        var key = values[0].ToString(CultureInfo.InvariantCulture);
        if (profiles.Entries.TryGetValue(key, out var profile)) return profile;
        issues.Add(new(VendorPackIssueLevel.Profile, pack.Name, SelectorLocator,
            $"selector value {key} is not in the pack, so this device gets no table fields"));
        return null;
    }

    internal static bool HasAttribute(string? clusterJson, uint attributeId)
    {
        if (string.IsNullOrWhiteSpace(clusterJson)) return false;
        try
        {
            using var doc = JsonDocument.Parse(clusterJson);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty(attributeId.ToString(CultureInfo.InvariantCulture), out _);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            return false;
        }
    }

    internal static bool? ReadBoolean(string? clusterJson, uint attributeId)
    {
        if (string.IsNullOrWhiteSpace(clusterJson)) return null;
        try
        {
            using var doc = JsonDocument.Parse(clusterJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty(attributeId.ToString(CultureInfo.InvariantCulture), out var value))
                return null;
            return value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.Number when value.TryGetInt64(out var n) && n is 0 or 1 => n == 1,
                _ => null,
            };
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            return null;
        }
    }

    internal static long? ReadInteger(string? clusterJson, uint attributeId)
    {
        if (string.IsNullOrWhiteSpace(clusterJson)) return null;
        try
        {
            using var doc = JsonDocument.Parse(clusterJson);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty(attributeId.ToString(CultureInfo.InvariantCulture), out var value)
                && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)
                    ? number
                    : null;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            return null;
        }
    }
}
