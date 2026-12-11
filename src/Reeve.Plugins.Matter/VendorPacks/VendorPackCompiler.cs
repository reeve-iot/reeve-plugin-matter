using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Reeve.Matter.Protocol;

namespace Reeve.Plugins.Matter.VendorPacks;

public static partial class VendorPackCompiler
{
    private const string ValueToken = "$value";

    internal const int MaxExcerptChars = 40;

    internal const int MaxIssuesPerPack = 100;

    private const int MaxShownMessage = 256;

    private static readonly Dictionary<string, (decimal Min, decimal Max)> IntegerRanges = new(StringComparer.Ordinal)
    {
        ["uint8"] = (0, byte.MaxValue),
        ["uint16"] = (0, ushort.MaxValue),
        ["uint24"] = (0, 0xFFFFFF),
        ["uint32"] = (0, uint.MaxValue),
        ["uint64"] = (0, ulong.MaxValue),
        ["int8"] = (sbyte.MinValue, sbyte.MaxValue),
        ["int16"] = (short.MinValue, short.MaxValue),
        ["int32"] = (int.MinValue, int.MaxValue),
        ["int64"] = (long.MinValue, long.MaxValue),
        ["enum8"] = (0, byte.MaxValue),
        ["enum16"] = (0, ushort.MaxValue),
    };

    private static readonly HashSet<string> BitmapTypes = new(StringComparer.Ordinal) { "map8", "map16", "map32" };

    [GeneratedRegex("^(?:[0-9A-Fa-f]{2})*\\z")] private static partial Regex HexPattern();

    public static VendorPackCompileResult Compile(
        string url, string hash, string manifestJson, IReadOnlyDictionary<string, string> zapFiles) =>
        Compile(url, hash, manifestJson, zapFiles, CanonicalSlots.Resolve);

    internal static VendorPackCompileResult Compile(
        string url, string hash, string manifestJson, IReadOnlyDictionary<string, string> zapFiles,
        Func<string, CanonicalSlot?> resolveSlot)
    {
        var issues = new List<VendorPackIssue>();
        var budget = new IssueBudget(issues);
        VendorPackManifest? manifest = null;
        try
        {
            manifest = VendorPackManifestReader.Read(url, manifestJson, issues);
            if (manifest is null) return new(null, Frozen(issues));

            var clusters = ReadClusters(manifest, zapFiles, budget);
            var selection = SelectProfiles(manifest, clusters, budget);
            var bindings = CompileBindings(manifest, clusters, selection?.TableNames ?? [], resolveSlot, budget);
            var profiles = CompileProfiles(manifest, selection, bindings, budget);
            budget.Close(manifest.Name);
            var schema = clusters.Values
                .Select(c => new VendorSchemaCluster(c.Id, c.Name, c.Attributes, c.Commands, c.Structs))
                .ToArray();

            var frozen = Frozen(issues);
            var pack = new CompiledPack(url, manifest.Name, manifest.Version, hash, VendorSchemaHash.Of(schema),
                manifest.VendorId, schema, bindings, profiles, frozen);
            return new(pack, frozen);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            issues.Add(new(VendorPackIssueLevel.Manifest, manifest?.Name ?? url, "pack.json",
                ManifestJson.Show($"the compiler failed: {ex.GetType().Name}: {ex.Message}", MaxShownMessage,
                    quoted: false, chars: MaxShownMessage)));
            return new(null, Frozen(issues));
        }
    }

    private static ReadOnlyCollection<VendorPackIssue> Frozen(List<VendorPackIssue> issues) => issues.ToArray().AsReadOnly();

    private sealed class IssueBudget(List<VendorPackIssue> issues)
    {
        private int _count;
        private int _suppressed;

        public List<VendorPackIssue> Parsed => issues;

        public void Add(VendorPackIssue issue)
        {
            if (++_count > MaxIssuesPerPack && issue.Level != VendorPackIssueLevel.ZapFile) _suppressed++;
            else issues.Add(issue);
        }

        public void Close(string pack)
        {
            if (_suppressed > 0)
                issues.Add(new VendorPackIssue(VendorPackIssueLevel.Manifest, pack, "pack.json",
                    $"{_suppressed} more issues in this pack are not listed"));
        }
    }

    private static SortedDictionary<uint, ZapCluster> ReadClusters(
        VendorPackManifest manifest, IReadOnlyDictionary<string, string> files, IssueBudget issues)
    {
        var clusters = new SortedDictionary<uint, ZapCluster>();
        var budget = new ZapBudget(VendorPackRegistry.MaxSchemaClusters, ZapParser.MaxCarriedStructsPerPack);
        foreach (var file in manifest.Zap)
        {
            if (!files.TryGetValue(file, out var xml))
            {
                issues.Add(new(VendorPackIssueLevel.ZapFile, manifest.Name, file, "the file is not in the bundle"));
                continue;
            }

            if (budget.IsSpent)
            {
                issues.Add(new(VendorPackIssueLevel.ZapFile, manifest.Name, file,
                    $"the pack has spent its {VendorPackRegistry.MaxSchemaClusters} clusters or its "
                    + $"{ZapParser.MaxCarriedStructsPerPack} carried structs; this file is not read"));
                continue;
            }

            foreach (var cluster in ZapParser.Parse(manifest.Name, file, xml, issues.Parsed, budget).Clusters)
            {
                var locator = $"{file} › {cluster.Name}";
                var error = ClusterRejection(cluster, manifest, clusters);
                if (error is null) clusters[cluster.Id] = cluster;
                else issues.Add(new(VendorPackIssueLevel.Cluster, manifest.Name, locator, error));
            }
        }
        return clusters;
    }

    private static string? ClusterRejection(
        ZapCluster cluster, VendorPackManifest manifest, SortedDictionary<uint, ZapCluster> clusters)
    {
        if (cluster.ManufacturerCode != manifest.VendorId)
            return $"belongs to vendor 0x{cluster.ManufacturerCode:X4}, not this pack's 0x{manifest.VendorId:X4}";
        if (clusters.TryGetValue(cluster.Id, out var first)) return $"0x{cluster.Id:X8} is already defined in {first.File}";
        if (clusters.Values.FirstOrDefault(c => c.Name == cluster.Name) is { } named)
            return $"the name {cluster.Name} is already taken in {named.File}";
        return null;
    }

    private sealed record ProfileSelection(
        uint ClusterId, uint AttributeId, IReadOnlyList<(string Key, VendorPackProfile Profile)> Entries,
        HashSet<string> TableNames);

    private static ProfileSelection? SelectProfiles(
        VendorPackManifest manifest, SortedDictionary<uint, ZapCluster> clusters, IssueBudget issues)
    {
        if (manifest.Profiles is not { } profiles) return null;

        var selector = $"{profiles.Selector.Cluster}.{profiles.Selector.Attribute}";
        var cluster = clusters.Values.FirstOrDefault(c => c.Name == profiles.Selector.Cluster);
        var attribute = cluster?.Attributes.FirstOrDefault(a => a.Name == profiles.Selector.Attribute);
        var error = cluster is null || attribute is null
            ? $"{selector} is not an attribute of this pack's clusters, so no device can select a profile"
            : IntegerRange(attribute.Type) is null
                ? $"{selector} is {Describe(attribute.Type)}; a profile selector must be an integer attribute"
                : null;
        if (error is not null)
        {
            issues.Add(new(VendorPackIssueLevel.Profile, manifest.Name, "pack.json › profiles.selector", error));
            return null;
        }

        var range = IntegerRange(attribute!.Type)!.Value;
        var entries = new List<(string, VendorPackProfile)>();
        foreach (var (key, profile) in profiles.Entries)
        {
            if (ulong.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
                && value.ToString(CultureInfo.InvariantCulture) == key && value <= range.Max)
                entries.Add((key, profile));
            else
                issues.Add(new(VendorPackIssueLevel.Profile, manifest.Name, $"pack.json › profiles.entries.{key}",
                    $"{selector} is {attribute.Type.Base} and never reads as {key}, so no device selects this profile"));
        }
        var tables = entries.SelectMany(e => e.Item2.Tables.Keys).ToHashSet(StringComparer.Ordinal);
        return new ProfileSelection(cluster!.Id, attribute.Id, entries, tables);
    }

    private static List<CompiledBinding> CompileBindings(
        VendorPackManifest manifest, SortedDictionary<uint, ZapCluster> clusters, HashSet<string> tableNames,
        Func<string, CanonicalSlot?> resolveSlot, IssueBudget issues)
    {
        var compiled = new List<CompiledBinding>();
        var mapped = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < manifest.Bindings.Count; i++)
        {
            var binding = manifest.Bindings[i];
            var error = TryCompile(binding, clusters, tableNames, resolveSlot, out var result);
            if (error is null && !mapped.Add(binding.Canonical))
                error = "another binding already maps this canonical field";

            if (error is null) compiled.Add(result!);
            else issues.Add(new(VendorPackIssueLevel.Binding, manifest.Name,
                $"pack.json › bindings[{i}] ({binding.Canonical})", error));
        }
        return compiled;
    }

    private static string? TryCompile(
        VendorPackBinding binding, SortedDictionary<uint, ZapCluster> clusters, HashSet<string> tableNames,
        Func<string, CanonicalSlot?> resolveSlot, out CompiledBinding? result)
    {
        result = null;
        if (resolveSlot(binding.Canonical) is not { } slot)
            return $"{binding.Canonical} is not a field this Reeve version accepts from a pack";
        if (clusters.Values.FirstOrDefault(c => c.Name == binding.Cluster) is not { } cluster)
            return $"no cluster named {binding.Cluster}";
        if (cluster.Commands.FirstOrDefault(c => c.Name == binding.Command.Name
                && c.Direction == VendorSchemaDirections.Request) is not { } command)
            return $"{binding.Cluster} has no request command named {binding.Command.Name}";

        if (CompileTemplate(binding, slot, command, out var fields, out var valueType) is { } templateError) return templateError;
        if (CompileMapping(binding, slot, valueType!, tableNames, out var scale) is { } mappingError) return mappingError;
        if (CompileState(binding, slot, cluster, out var stateId) is { } stateError) return stateError;
        if (CompileClear(binding, slot, cluster, stateId, out var clear) is { } clearError) return clearError;

        result = new CompiledBinding(binding.Canonical, slot, cluster.Id, cluster.Name, command.Id, command.Name,
            fields, binding.Table, scale, stateId, clear);
        return null;
    }

    private static string? CompileTemplate(
        VendorPackBinding binding, CanonicalSlot slot, VendorSchemaCommand command, out List<CompiledField> fields,
        out VendorSchemaType? valueType)
    {
        fields = [];
        valueType = null;
        var valueSlots = 0;
        foreach (var (name, template) in binding.Command.Fields)
        {
            if (command.Fields.FirstOrDefault(f => f.Name == name) is not { } field)
                return $"{command.Name} has no field named {name}";
            if (template.ValueKind == JsonValueKind.String && template.GetString() == ValueToken)
            {
                if (ValueFieldRefusal(binding, slot, command, name, field) is { } valueError) return valueError;
                valueSlots++;
                valueType = field.Type;
                fields.Add(new CompiledField(field.Id, field.Type, null));
            }
            else if (ConstantMismatch(template, field.Type) is { } mismatch)
            {
                return $"{command.Name}.{name} is {Describe(field.Type)} and {mismatch}; the template gives {Excerpt(template)}";
            }
            else
            {
                fields.Add(new CompiledField(field.Id, field.Type, template.Clone()));
            }
        }
        if (valueSlots != 1) return "the command template must place $value exactly once";
        var placed = fields.Select(c => c.Id).ToHashSet();
        if (command.Fields.FirstOrDefault(f => !f.Optional && !placed.Contains(f.Id)) is { } missing)
            return $"{command.Name}.{missing.Name} is mandatory and the template leaves it out";
        return null;
    }

    private static string? ValueFieldRefusal(
        VendorPackBinding binding, CanonicalSlot slot, VendorSchemaCommand command, string name, VendorSchemaField field)
    {
        if (slot.Kind == CanonicalSlotKind.Toggle)
            return IsBoolean(field.Type)
                ? null
                : $"{command.Name}.{name} is {Describe(field.Type)}; {binding.Canonical} is on or off "
                    + "and fills a boolean field";
        return IntegerRange(field.Type) is null
            ? $"{command.Name}.{name} is {Describe(field.Type)}; $value can only fill an integer field"
            : null;
    }

    private static string? CompileMapping(
        VendorPackBinding binding, CanonicalSlot slot, VendorSchemaType valueType, HashSet<string> tableNames,
        out CompiledScale? scale)
    {
        scale = null;
        if (slot.Kind == CanonicalSlotKind.Toggle)
            return binding.Table is null && binding.Scale is null
                ? null
                : $"{binding.Canonical} is on or off, so the binding needs neither a table nor a scale";

        if (slot.Kind == CanonicalSlotKind.OpenEnum)
        {
            if (binding.Table is null || binding.Scale is not null)
                return $"{binding.Canonical} is chosen from a list, so the binding needs a table and no scale";
            return tableNames.Contains(binding.Table) ? null : $"no profile carries a table named {binding.Table}";
        }

        if (binding.Scale is not { } s || binding.Table is not null)
            return $"{binding.Canonical} is a number, so the binding needs a scale and no table";
        return CompileScale(slot, valueType, s, out scale);
    }

    private static string? CompileScale(
        CanonicalSlot slot, VendorSchemaType valueType, VendorPackScale s, out CompiledScale? scale)
    {
        scale = null;
        if (CompiledScale.TryCreate(s.CanonicalMin, s.CanonicalMax, s.DeviceMin, s.DeviceMax) is not { } created)
            return "the scale ranges are empty or reversed";
        if (SlotRange(slot) is { } limits && (s.CanonicalMin < limits.Min || s.CanonicalMax > limits.Max))
            return $"the scale's canonical range reaches outside {slot.Key}'s {limits.Min} to {limits.Max}";

        var range = IntegerRange(valueType)!.Value;
        long[] ends = [created.ToDevice(s.CanonicalMin), created.ToDevice(s.CanonicalMax)];
        if (ends.Any(v => v < range.Min || v > range.Max))
            return $"the scale sends {ends[0]} to {ends[1]}, outside {valueType.Base}'s {range.Min} to {range.Max}";
        scale = created;
        return null;
    }

    private static string? CompileState(
        VendorPackBinding binding, CanonicalSlot slot, ZapCluster cluster, out uint? stateId)
    {
        stateId = null;
        if (binding.State is not { } state) return null;
        if (cluster.Attributes.FirstOrDefault(a => a.Name == state.Attribute) is not { } attribute)
            return $"{binding.Cluster} has no attribute named {state.Attribute}";
        if (slot.Kind == CanonicalSlotKind.Toggle)
        {
            if (!IsBoolean(attribute.Type))
                return $"{binding.Cluster}.{state.Attribute} is {Describe(attribute.Type)}; an on/off state "
                    + "attribute must be a boolean";
        }
        else if (IntegerRange(attribute.Type) is null)
        {
            return $"{binding.Cluster}.{state.Attribute} is {Describe(attribute.Type)}; a state attribute must be an integer";
        }
        stateId = attribute.Id;
        return null;
    }

    private static bool IsBoolean(VendorSchemaType type) => type.Entry is null && type.Base == "bool";

    private static string? CompileClear(
        VendorPackBinding binding, CanonicalSlot slot, ZapCluster cluster, uint? stateId, out CompiledClear? clear)
    {
        clear = null;
        if (binding.Clear is not { } spec) return null;
        if (slot.Kind != CanonicalSlotKind.OpenEnum)
            return $"{binding.Canonical} is not chosen from a list, so it has nothing to clear";
        if (cluster.Commands.FirstOrDefault(c => c.Name == spec.Command
                && c.Direction == VendorSchemaDirections.Request) is not { } command)
            return $"{binding.Cluster} has no request command named {spec.Command}";

        if (CompileClearFields(spec, command, out var fields) is { } fieldError) return fieldError;

        var placed = fields.Select(f => f.Id).ToHashSet();
        if (command.Fields.FirstOrDefault(f => !f.Optional && !placed.Contains(f.Id)) is { } missing)
            return $"{command.Name}.{missing.Name} is mandatory and the clear leaves it out";

        if (spec.States.Count > 0 && ClearStatesRefusal(spec, cluster, stateId) is { } stateError) return stateError;

        clear = new CompiledClear(command.Id, command.Name, fields, spec.States);
        return null;
    }

    private static string? CompileClearFields(
        VendorPackClear spec, VendorSchemaCommand command, out List<CompiledField> fields)
    {
        fields = [];
        foreach (var (name, template) in spec.Fields)
        {
            if (command.Fields.FirstOrDefault(f => f.Name == name) is not { } field)
                return $"{command.Name} has no field named {name}";
            if (template.ValueKind == JsonValueKind.String && template.GetString() == ValueToken)
                return $"{command.Name}.{name} is filled with {ValueToken}, and a clear carries no {ValueToken}";
            if (ConstantMismatch(template, field.Type) is { } mismatch)
                return $"{command.Name}.{name} is {Describe(field.Type)} and {mismatch}; the template gives {Excerpt(template)}";
            fields.Add(new CompiledField(field.Id, field.Type, template.Clone()));
        }
        return null;
    }

    private static string? ClearStatesRefusal(VendorPackClear spec, ZapCluster cluster, uint? stateId)
    {
        if (stateId is not { } id)
            return "the clear names device values to read back, and the binding reads no state attribute";
        var type = cluster.Attributes.First(a => a.Id == id).Type;
        var range = IntegerRange(type)!.Value;
        foreach (var value in spec.States)
            if (value < range.Min || value > range.Max)
                return $"the clear reads back {value}, outside {type.Base}'s {range.Min} to {range.Max}";
        return null;
    }

    private static CompiledProfiles? CompileProfiles(
        VendorPackManifest manifest, ProfileSelection? selection, IReadOnlyList<CompiledBinding> bindings,
        IssueBudget issues)
    {
        if (selection is null) return null;

        var senders = bindings.Where(b => b.Table is not null).ToLookup(b => b.Table!, StringComparer.Ordinal);
        var entries = new Dictionary<string, CompiledProfile>(StringComparer.Ordinal);
        foreach (var (key, profile) in selection.Entries)
        {
            var tables = new Dictionary<string, CompiledTable>(StringComparer.Ordinal);
            foreach (var (name, rows) in profile.Tables)
                tables[name] = CompileTable(manifest.Name, $"pack.json › profiles.entries.{key}.tables.{name}", rows,
                    senders[name].ToList(), issues);
            entries[key] = new CompiledProfile(key, profile.Name, tables);
        }
        return new CompiledProfiles(selection.ClusterId, selection.AttributeId, entries);
    }

    private static CompiledTable CompileTable(
        string pack, string locator, IReadOnlyList<KeyValuePair<string, long[]>> rows, List<CompiledBinding> senders,
        IssueBudget issues)
    {
        var kept = new List<KeyValuePair<string, long[]>>();
        var owners = new Dictionary<long, string>();
        foreach (var row in rows)
        {
            var error = RowOutOfRange(row.Value, senders) ?? RowClash(row, owners);
            if (error is not null)
            {
                issues.Add(new(VendorPackIssueLevel.Profile, pack, $"{locator}.{row.Key}", error));
                continue;
            }
            foreach (var value in row.Value) owners.TryAdd(value, row.Key);
            kept.Add(row);
        }
        return new CompiledTable(kept);
    }

    private static string? RowOutOfRange(long[] values, List<CompiledBinding> senders)
    {
        foreach (var sender in senders)
        {
            var type = sender.Fields.First(f => f.Constant is null).Type;
            var range = IntegerRange(type)!.Value;
            foreach (var value in values)
                if (value < range.Min || value > range.Max)
                    return $"{value} does not fit {type.Base} ({range.Min} to {range.Max}), which {sender.Canonical} sends it in";
        }
        return null;
    }

    private static string? RowClash(KeyValuePair<string, long[]> row, Dictionary<long, string> owners)
    {
        foreach (var value in row.Value)
            if (owners.TryGetValue(value, out var first))
                return $"{value} is already {first}'s value, so {first} and {row.Key} could not be told apart; {first} keeps it";
        return null;
    }

    private static string? ConstantMismatch(JsonElement value, VendorSchemaType type)
    {
        if (type.Entry is not null) return "cannot take a constant";
        if (IntegerRanges.TryGetValue(type.Base, out var range))
            return WholeNumber(value) is { } n && n >= range.Min && n <= range.Max
                ? null
                : $"needs an integer from {range.Min} to {range.Max}";
        if (BitmapTypes.Contains(type.Base))
            return WholeNumber(value) == 0 ? null : "needs 0; this pack's schema names no bits";
        return ScalarConstantMismatch(value, type.Base);
    }

    private static string? ScalarConstantMismatch(JsonElement value, string baseType) => baseType switch
    {
        "bool" => value.ValueKind is JsonValueKind.True or JsonValueKind.False ? null : "needs true or false",
        "string" => value.ValueKind == JsonValueKind.String ? null : "needs a string",
        "octstr" => value.ValueKind == JsonValueKind.String && HexPattern().IsMatch(value.GetString()!)
            ? null
            : "needs a string of hex digit pairs",
        "single" or "double" => value.ValueKind == JsonValueKind.Number ? null : "needs a number",
        _ => "cannot take a constant",
    };

    private static long? WholeNumber(JsonElement value)
    {
        const NumberStyles whole = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;
        return value.ValueKind == JsonValueKind.Number
            && long.TryParse(value.GetRawText(), whole, CultureInfo.InvariantCulture, out var n) ? n : null;
    }

    private static (decimal Min, decimal Max)? IntegerRange(VendorSchemaType type) =>
        type.Entry is null && IntegerRanges.TryGetValue(type.Base, out var range) ? range : null;

    private static (double Min, double Max)? SlotRange(CanonicalSlot slot) =>
        slot.Unit == "percent" ? (0, 100) : null;

    private static string Describe(VendorSchemaType type) => type.Entry is null ? type.Base : $"a list of {type.Entry}";

    private static string Excerpt(JsonElement value) =>
        ManifestJson.Show(value.GetRawText(), MaxExcerptChars, quoted: false, chars: MaxExcerptChars);
}
