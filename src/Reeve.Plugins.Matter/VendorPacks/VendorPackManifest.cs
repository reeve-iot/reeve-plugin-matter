using System.Text.Json;
using System.Text.RegularExpressions;
using static Reeve.Plugins.Matter.VendorPacks.ManifestJson;

namespace Reeve.Plugins.Matter.VendorPacks;

public sealed record VendorPackManifest(
    int PackFormat, string Name, string Version, ushort VendorId, IReadOnlyList<string> Zap,
    VendorPackProfiles? Profiles, IReadOnlyList<VendorPackBinding> Bindings);

public sealed record VendorPackProfiles(VendorPackSelector Selector, IReadOnlyDictionary<string, VendorPackProfile> Entries);

public sealed record VendorPackSelector(string Cluster, string Attribute);

public sealed record VendorPackProfile(
    string Name, IReadOnlyList<string> Sku,
    IReadOnlyDictionary<string, IReadOnlyList<KeyValuePair<string, long[]>>> Tables,
    IReadOnlyDictionary<string, string> Labels);

public sealed record VendorPackBinding(
    string Canonical, string Cluster, string? Table, VendorPackScale? Scale, VendorPackCommand Command,
    VendorPackState? State, VendorPackClear? Clear);

public sealed record VendorPackClear(
    string Command, IReadOnlyDictionary<string, JsonElement> Fields, IReadOnlyList<long> States);

public sealed record VendorPackScale(double CanonicalMin, double CanonicalMax, double DeviceMin, double DeviceMax);

public sealed record VendorPackCommand(string Name, IReadOnlyDictionary<string, JsonElement> Fields);

public sealed record VendorPackState(string Attribute);

public static partial class VendorPackManifestReader
{
    private const string StateKey = "state";
    private const string NameKey = "name";
    private const string ScaleKey = "scale";
    private const string TableKey = "table";
    private const string AttributeKey = "attribute";
    private const string CommandKey = "command";
    private const string ClusterKey = "cluster";
    private const string CanonicalKey = "canonical";
    private const string FieldsKey = "fields";

    public const int SupportedPackFormat = 1;

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,63}\\z")] private static partial Regex NamePattern();
    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]{0,127}\\z")] private static partial Regex IdentifierPattern();
    [GeneratedRegex("^[a-z0-9]+(_[a-z0-9]+)*\\z")] private static partial Regex TokenPattern();
    [GeneratedRegex("^[a-z]+\\.[A-Za-z]+\\z")] private static partial Regex CanonicalPattern();
    [GeneratedRegex("^(?!/)(?!.*\\.\\.)(?!.*:)[A-Za-z0-9._/-]{1,200}\\z")] private static partial Regex PathPattern();
    [GeneratedRegex("^[0-9]{1,20}\\z")] private static partial Regex ProfileKeyPattern();

    private const int IdentifierLength = 128;
    private const int TokenLength = 64;
    private const int CanonicalLength = 64;

    private const int DisplayLength = 64;

    public const int MaxTableEntries = 128;

    public const int MaxTableRowValues = 16;

    public const string ClearToken = "none";

    public const long MaxSafeInteger = 9007199254740991;

    private const int MaxShownFault = 256;

    public static VendorPackManifest? Read(string pack, string json, List<VendorPackIssue> issues) =>
        Read(pack, json, issues, out _);

    public static VendorPackManifest? Read(
        string pack, string json, List<VendorPackIssue> issues, out string? fault)
    {
        try
        {
            using var doc = Parse(json);
            Unambiguous(doc.RootElement, ManifestPath.Root);
            fault = null;
            return ReadManifest(doc.RootElement);
        }
        catch (JsonException ex)
        {
            fault = Clip(ex.Message, MaxShownFault, MaxShownFault);
            issues.Add(new VendorPackIssue(VendorPackIssueLevel.Manifest, pack, "pack.json", Show(ex.Message, MaxShownFault)));
            return null;
        }
        catch (ManifestException ex)
        {
            fault = ex.Raw;
            issues.Add(new VendorPackIssue(VendorPackIssueLevel.Manifest, pack, "pack.json", ex.Message));
            return null;
        }
    }

    private static VendorPackManifest ReadManifest(JsonElement root)
    {
        var at = ManifestPath.Root;
        Shape(root, at, ["packFormat", NameKey, "version", "vendorId", "zap", "bindings"], ["profiles"]);
        if (!TryInteger(root.GetProperty("packFormat"), out var format) || format != SupportedPackFormat)
            throw Fail(at.Key("packFormat"), $"expected packFormat {SupportedPackFormat}");
        var name = Text(root.GetProperty(NameKey), at.Key(NameKey), NamePattern());
        var version = Text(root.GetProperty("version"), at.Key("version"), null, 64);
        var vendor = (ushort)Integer(root.GetProperty("vendorId"), at.Key("vendorId"), 1, 0xFFF4);
        var zapAt = at.Key("zap");
        var zap = Items(root.GetProperty("zap"), zapAt, 1, 16).Select((e, i) => Text(e, zapAt.Item(i), PathPattern())).ToList();
        if (zap.Distinct(StringComparer.Ordinal).Count() != zap.Count) throw Fail(zapAt, "duplicate entries");
        var profiles = root.TryGetProperty("profiles", out var p) ? ReadProfiles(p, at.Key("profiles")) : null;
        var bindingsAt = at.Key("bindings");
        var bindings = Items(root.GetProperty("bindings"), bindingsAt, 0, int.MaxValue)
            .Select((e, i) => ReadBinding(e, bindingsAt.Item(i))).ToList();
        return new VendorPackManifest((int)format, name, version, vendor, zap, profiles, bindings);
    }

    private static VendorPackProfiles ReadProfiles(JsonElement element, ManifestPath at)
    {
        Shape(element, at, ["selector", "entries"], []);
        var selector = element.GetProperty("selector");
        var selectorAt = at.Key("selector");
        Shape(selector, selectorAt, [ClusterKey, AttributeKey], []);
        var entries = element.GetProperty("entries");
        var entriesAt = at.Key("entries");
        if (entries.ValueKind != JsonValueKind.Object) throw Fail(entriesAt, "expected an object");
        var profiles = new Dictionary<string, VendorPackProfile>(StringComparer.Ordinal);
        foreach (var entry in entries.EnumerateObject())
        {
            if (!ProfileKeyPattern().IsMatch(entry.Name))
                throw Fail(entriesAt, "'", entry.Name, "' is not a selector value");
            profiles[entry.Name] = ReadProfile(entry.Value, entriesAt.Key(entry.Name));
        }
        return new VendorPackProfiles(
            new VendorPackSelector(
                Text(selector.GetProperty(ClusterKey), selectorAt.Key(ClusterKey), IdentifierPattern()),
                Text(selector.GetProperty(AttributeKey), selectorAt.Key(AttributeKey), IdentifierPattern())),
            profiles);
    }

    private static VendorPackProfile ReadProfile(JsonElement element, ManifestPath at)
    {
        Shape(element, at, [NameKey], ["sku", "tables", "labels"]);
        var skuAt = at.Key("sku");
        List<string> sku = element.TryGetProperty("sku", out var s)
            ? Items(s, skuAt, 0, int.MaxValue).Select((e, i) => Text(e, skuAt.Item(i), null)).ToList()
            : [];
        var tables = element.TryGetProperty("tables", out var t)
            ? ReadTables(t, at.Key("tables"))
            : new Dictionary<string, IReadOnlyList<KeyValuePair<string, long[]>>>(StringComparer.Ordinal);
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        var labelsAt = at.Key("labels");
        if (element.TryGetProperty("labels", out var l))
            foreach (var label in Members(l, labelsAt, TokenPattern(), TokenLength))
                labels[label.Name] = Text(label.Value, labelsAt.Key(label.Name), null, DisplayLength, allowEmpty: true);
        return new VendorPackProfile(
            Text(element.GetProperty(NameKey), at.Key(NameKey), null, DisplayLength), sku, tables, labels);
    }

    private static Dictionary<string, IReadOnlyList<KeyValuePair<string, long[]>>> ReadTables(
        JsonElement element, ManifestPath tablesAt)
    {
        var tables = new Dictionary<string, IReadOnlyList<KeyValuePair<string, long[]>>>(StringComparer.Ordinal);
        foreach (var table in Members(element, tablesAt, IdentifierPattern(), IdentifierLength))
            tables[table.Name] = ReadTableRows(table.Value, tablesAt.Key(table.Name));
        return tables;
    }

    private static List<KeyValuePair<string, long[]>> ReadTableRows(JsonElement element, ManifestPath tableAt)
    {
        var rows = new List<KeyValuePair<string, long[]>>();
        foreach (var row in Members(element, tableAt, TokenPattern(), TokenLength))
        {
            if (row.Name == ClearToken)
                throw Fail(tableAt, $"'{ClearToken}' is reserved: a binding declares it with clear");
            if (rows.Count == MaxTableEntries)
                throw Fail(tableAt, $"expected at most {MaxTableEntries} entries");
            rows.Add(new(row.Name, IntegerOrList(row.Value, tableAt.Key(row.Name))));
        }
        return rows;
    }

    private static long[] IntegerOrList(JsonElement element, ManifestPath at) =>
        element.ValueKind == JsonValueKind.Array
            ? Items(element, at, 1, MaxTableRowValues).Select((e, i) => Integer(e, at.Item(i), -MaxSafeInteger, MaxSafeInteger)).ToArray()
            : [Integer(element, at, -MaxSafeInteger, MaxSafeInteger)];

    private static VendorPackBinding ReadBinding(JsonElement element, ManifestPath at)
    {
        Shape(element, at, [CanonicalKey, ClusterKey, CommandKey], [TableKey, ScaleKey, StateKey, "clear"]);
        if (element.TryGetProperty(TableKey, out _) && element.TryGetProperty(ScaleKey, out _))
            throw Fail(at, "a binding has a table or a scale, not both");

        var command = element.GetProperty(CommandKey);
        var commandAt = at.Key(CommandKey);
        Shape(command, commandAt, [NameKey, FieldsKey], []);
        var fields = ReadFields(command.GetProperty(FieldsKey), commandAt.Key(FieldsKey));

        VendorPackScale? scale = null;
        if (element.TryGetProperty(ScaleKey, out var s))
        {
            var scaleAt = at.Key(ScaleKey);
            Shape(s, scaleAt, [CanonicalKey, "device"], []);
            var canonical = Range(s.GetProperty(CanonicalKey), scaleAt.Key(CanonicalKey));
            var device = Range(s.GetProperty("device"), scaleAt.Key("device"));
            scale = new VendorPackScale(canonical[0], canonical[1], device[0], device[1]);
        }

        VendorPackState? state = null;
        if (element.TryGetProperty(StateKey, out var st))
        {
            var stateAt = at.Key(StateKey);
            Shape(st, stateAt, [AttributeKey], []);
            state = new VendorPackState(Text(st.GetProperty(AttributeKey), stateAt.Key(AttributeKey), IdentifierPattern()));
        }

        VendorPackClear? clear = null;
        if (element.TryGetProperty("clear", out var cl))
        {
            var clearAt = at.Key("clear");
            Shape(cl, clearAt, [CommandKey], [FieldsKey, StateKey]);
            var clearFields = cl.TryGetProperty(FieldsKey, out var cf)
                ? ReadFields(cf, clearAt.Key(FieldsKey))
                : [];
            long[] states = [];
            if (cl.TryGetProperty(StateKey, out var cs))
            {
                states = IntegerOrList(cs, clearAt.Key(StateKey));
            }
            clear = new VendorPackClear(
                Text(cl.GetProperty(CommandKey), clearAt.Key(CommandKey), IdentifierPattern()), clearFields, states);
        }

        return new VendorPackBinding(
            Text(element.GetProperty(CanonicalKey), at.Key(CanonicalKey), CanonicalPattern(), CanonicalLength),
            Text(element.GetProperty(ClusterKey), at.Key(ClusterKey), IdentifierPattern()),
            element.TryGetProperty(TableKey, out var t) ? Text(t, at.Key(TableKey), IdentifierPattern()) : null,
            scale,
            new VendorPackCommand(Text(command.GetProperty(NameKey), commandAt.Key(NameKey), IdentifierPattern()), fields),
            state, clear);
    }

    private static Dictionary<string, JsonElement> ReadFields(JsonElement element, ManifestPath at)
    {
        var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var field in Members(element, at, IdentifierPattern(), IdentifierLength))
        {
            var fieldAt = at.Key(field.Name);
            if (field.Value.ValueKind == JsonValueKind.Number) Number(field.Value, fieldAt);
            else if (field.Value.ValueKind == JsonValueKind.String) Decode(() => field.Value.GetString()!, fieldAt);
            else if (field.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw Fail(fieldAt, "expected a number, string or boolean");
            fields[field.Name] = field.Value.Clone();
        }
        return fields;
    }

    private static void Shape(JsonElement element, ManifestPath at, string[] required, string[] optional)
    {
        if (element.ValueKind != JsonValueKind.Object) throw Fail(at, "expected an object");
        foreach (var property in element.EnumerateObject())
            if (!required.Contains(property.Name) && !optional.Contains(property.Name))
                throw Fail(at, "unknown key '", property.Name, "'");
        foreach (var key in required)
            if (!element.TryGetProperty(key, out _)) throw Fail(at, $"missing '{key}'");
    }

    private static IEnumerable<JsonProperty> Members(JsonElement element, ManifestPath at, Regex keys, int maxLength)
    {
        if (element.ValueKind != JsonValueKind.Object) throw Fail(at, "expected an object");
        foreach (var property in element.EnumerateObject())
        {
            if (Exceeds(property.Name, maxLength) || !keys.IsMatch(property.Name))
                throw Fail(at, "invalid key '", property.Name, "'");
            yield return property;
        }
    }

    private static List<JsonElement> Items(JsonElement element, ManifestPath at, int min, int max)
    {
        if (element.ValueKind != JsonValueKind.Array) throw Fail(at, "expected an array");
        var items = element.EnumerateArray().ToList();
        if (items.Count < min || items.Count > max) throw Fail(at, $"expected {min}..{max} items");
        return items;
    }

    private static double[] Range(JsonElement element, ManifestPath at) =>
        Items(element, at, 2, 2).Select((e, i) => Number(e, at.Item(i))).ToArray();
}
