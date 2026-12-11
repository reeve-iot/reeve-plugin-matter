using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Reeve.Matter.Protocol;

namespace Reeve.Plugins.Matter.VendorPacks;

public sealed record ZapCluster(
    string File, uint Id, ushort ManufacturerCode, string Name,
    IReadOnlyList<VendorSchemaAttribute> Attributes, IReadOnlyList<VendorSchemaCommand> Commands,
    IReadOnlyList<VendorSchemaStruct> Structs);

public sealed record ZapDocument(string File, IReadOnlyList<ZapCluster> Clusters);

public sealed class ZapBudget(int clusters, int structs)
{
    public int Clusters { get; private set; } = clusters;

    public int Structs { get; private set; } = structs;

    public bool IsSpent => Clusters <= 0 || Structs <= 0;

    internal void Spend(int clusters, int structs)
    {
        Clusters -= clusters;
        Structs -= structs;
    }
}

public static partial class ZapParser
{
    private const string ClusterElement = "cluster";

    private const int MaxCharacters = 1024 * 1024;

    private static readonly XmlReaderSettings Settings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = MaxCharacters,
    };

    private const int MaxDepth = 32;
    private const int MaxIssuesPerFile = 100;
    private const int MaxShown = 64;
    private const int MaxShownMessage = 256;

    private const int MaxClustersPerFile = 64;
    private const int MaxCarriedStructs = 4096;

    public const int MaxCarriedStructsPerPack = MaxCarriedStructs;

    public static ZapBudget OneFile() => new(MaxClustersPerFile, MaxCarriedStructs);

    private const uint MaxAttributeSuffix = 0x4FFF;
    private const uint MaxCommandSuffix = 0xFF;

    private const uint MaxFieldId = 0xDF;

    private const uint MaxVendorPrefix = 0xFFF4;

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]{0,127}\\z")]
    private static partial Regex Identifier();

    public static ZapDocument Parse(
        string pack, string file, string xml, List<VendorPackIssue> issues, ZapBudget? budget = null)
    {
        var sink = new IssueSink(pack, file, issues);
        var clusters = Load(sink, xml) is { } root ? ReadClusters(sink, root, budget ?? OneFile()) : [];
        if (clusters.Count == 0 && sink.Count == 0)
            sink.FileIssue("the file defines no <cluster> under its root element");
        sink.Close();
        return new ZapDocument(file, clusters);
    }

    private static XElement? Load(IssueSink sink, string xml)
    {
        if (xml.StartsWith('\uFEFF')) xml = xml[1..];
        if (xml.Length > MaxCharacters)
        {
            sink.FileIssue($"the file is longer than the {MaxCharacters / (1024 * 1024)} MiB this parser reads");
            return null;
        }
        try
        {
            using (var scan = XmlReader.Create(new StringReader(xml), Settings))
            {
                while (scan.Read())
                {
                    if (scan.Depth <= MaxDepth) continue;
                    sink.FileIssue($"the elements nest deeper than {MaxDepth} levels");
                    return null;
                }
            }
            using var reader = XmlReader.Create(new StringReader(xml), Settings);
            return XDocument.Load(reader).Root ?? throw new XmlException("the document has no root element");
        }
        catch (XmlException ex)
        {
            sink.FileIssue($"malformed XML: {Shown(ex.Message, MaxShownMessage)}");
            return null;
        }
    }

    private static List<ZapCluster> ReadClusters(IssueSink sink, XElement root, ZapBudget budget)
    {
        var structs = ReadStructs(sink, root);
        var clusters = new List<ZapCluster>();
        var ids = new HashSet<uint>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var total = root.Elements(ClusterElement).Count();
        var clusterLimit = Math.Min(MaxClustersPerFile, budget.Clusters);
        var structLimit = Math.Min(MaxCarriedStructs, budget.Structs);
        var read = 0;
        var carried = 0;
        foreach (var element in root.Elements(ClusterElement))
        {
            if (++read > clusterLimit)
            {
                sink.FileIssue(ClusterLimitMessage(clusterLimit, element, total - read + 1));
                break;
            }
            if (ReadCluster(sink, element, structs) is not { } cluster) continue;
            if (IsDuplicateCluster(cluster, ids, names))
            {
                sink.Add(VendorPackIssueLevel.Cluster, $"{sink.File} › {cluster.Name}",
                    "the cluster id or name is defined twice in this file");
                continue;
            }
            if (carried + cluster.Structs.Count > structLimit)
            {
                sink.FileIssue(StructLimitMessage(structLimit, cluster.Name, total - read + 1));
                break;
            }
            carried += cluster.Structs.Count;
            ids.Add(cluster.Id);
            names.Add(Fold(cluster.Name));
            clusters.Add(cluster);
        }
        budget.Spend(clusters.Count, carried);
        return clusters;
    }

    private static string ClusterLimitMessage(int clusterLimit, XElement element, int dropped) =>
        (clusterLimit < MaxClustersPerFile
            ? $"the pack has room for only {clusterLimit} more clusters"
            : $"the file defines more than {MaxClustersPerFile} clusters")
        + $"; {Label(element.Element("name")?.Value.Trim(), ClusterElement)} and the {dropped} "
        + "clusters from it on are dropped";

    private static string StructLimitMessage(int structLimit, string clusterName, int dropped) =>
        (structLimit < MaxCarriedStructs
            ? $"the pack has room for only {structLimit} more carried structs"
            : $"the clusters would carry more than {MaxCarriedStructs} structs between them")
        + $"; {clusterName} and the {dropped} clusters from it on are dropped";

    private static bool IsDuplicateCluster(ZapCluster cluster, HashSet<uint> ids, HashSet<string> names) =>
        ids.Contains(cluster.Id) || names.Contains(Fold(cluster.Name));

    private static ZapCluster? ReadCluster(IssueSink sink, XElement element, StructTable structs)
    {
        var name = element.Element("name")?.Value.Trim();
        var locator = $"{sink.File} › {Label(name, ClusterElement)}";
        var code = Number(element.Element("code")?.Value);
        var manufacturer = Number((string?)element.Attribute("manufacturerCode"));

        if (name is null || !Identifier().IsMatch(name)) return Drop("missing or invalid <name>");
        if (code is null) return Drop("missing or invalid <code>");
        uint id;
        if (code > 0xFFFF)
        {
            id = code.Value;
            if (manufacturer is not null && manufacturer != id >> 16)
                return Drop($"its manufacturerCode 0x{manufacturer:X4} differs from the vendor prefix of <code> 0x{id:X8}");
        }
        else if (manufacturer is > 0 and <= 0xFFFE) id = (manufacturer.Value << 16) | code.Value;
        else return Drop("a short <code> needs a manufacturerCode");
        if (!MatterClusterClassification.IsManufacturerCluster(id))
            return Drop($"0x{id:X8} is not a manufacturer-specific cluster id");
        if (id >> 16 > MaxVendorPrefix)
            return Drop($"its vendor prefix 0x{id >> 16:X4} is above 0x{MaxVendorPrefix:X4}, the highest matter.js reads");
        var vendor = (ushort)(id >> 16);

        var attributes = ReadAttributes(sink, locator, element, vendor, structs);
        var commands = DropOrphanResponses(sink, locator, ReadCommands(sink, locator, element, vendor, structs));
        var carried = structs.Carried(
            attributes.Select(a => a.Type).Concat(commands.SelectMany(c => c.Fields).Select(f => f.Type)),
            out var refusal);
        if (carried is null) return Drop(refusal!);
        return new ZapCluster(sink.File, id, vendor, name, attributes, commands, carried);

        ZapCluster? Drop(string message)
        {
            sink.Add(VendorPackIssueLevel.Cluster, locator, message);
            return null;
        }
    }

    private static string? AttributeError(
        string name, string? side, uint? id, string? idError, string? typeError, HashSet<uint> ids, HashSet<string> names) =>
        !Identifier().IsMatch(name) ? "missing or invalid attribute name"
        : side is not null && !Is(side, "server") ? $"unknown side '{Shown(side)}'"
        : idError ?? typeError
          ?? (ids.Contains(id!.Value) || names.Contains(Fold(name)) ? "defined twice" : null);

    private static string? CommandError(
        string? name, string? source, (uint? Id, string Direction) key, string? idError, string? fieldError,
        HashSet<(uint, string)> ids, HashSet<string> names) =>
        name is null || !Identifier().IsMatch(name) ? "missing or invalid command name"
        : source is not null && !Is(source, "client") && !Is(source, "server") ? $"unknown source '{Shown(source)}'"
        : idError ?? fieldError
          ?? (ids.Contains((key.Id!.Value, key.Direction)) || names.Contains(Fold(name)) ? "defined twice" : null);

    private static string? FieldError(
        string? name, uint index, uint? id, string? typeError, HashSet<uint> ids, HashSet<string> names)
    {
        if (name is null || !Identifier().IsMatch(name)) return $"field {index} has no valid name";
        if (id is null) return $"{name}: invalid field id";
        if (id > MaxFieldId)
            return $"{name}: the field id 0x{id:X2} is above 0x{MaxFieldId:X2}, the highest a vendor struct may claim";
        if (typeError is not null) return $"{name}: {typeError}";
        return ids.Contains(id.Value) || names.Contains(Fold(name)) ? $"{name}: defined twice" : null;
    }

    private static List<VendorSchemaAttribute> ReadAttributes(
        IssueSink sink, string locator, XElement cluster, ushort vendor, StructTable structs)
    {
        var attributes = new List<VendorSchemaAttribute>();
        var ids = new HashSet<uint>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var a in cluster.Elements("attribute"))
        {
            var side = (string?)a.Attribute("side");
            if (Is(side, "client")) continue;
            var name = OwnText(a) is { Length: > 0 } text ? text : (string?)a.Attribute("name") ?? "";
            var id = ElementId((string?)a.Attribute("code"), vendor, MaxAttributeSuffix, out var idError);
            var type = structs.Resolve(a, out var typeError);
            var error = AttributeError(name, side, id, idError, typeError, ids, names);
            if (error is not null)
            {
                sink.Add(VendorPackIssueLevel.Element, $"{locator} › {Label(name, "attribute")}", error);
                continue;
            }
            ids.Add(id!.Value);
            names.Add(Fold(name));
            attributes.Add(new VendorSchemaAttribute(id.Value, name, type!, Flag(a, "writable"), Flag(a, "isNullable")));
        }
        return attributes;
    }

    private static List<VendorSchemaCommand> ReadCommands(
        IssueSink sink, string locator, XElement cluster, ushort vendor, StructTable structs)
    {
        var commands = new List<VendorSchemaCommand>();
        var ids = new HashSet<(uint, string)>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in cluster.Elements("command"))
        {
            var name = (string?)c.Attribute("name");
            var source = (string?)c.Attribute("source");
            var direction = Is(source, "server") ? VendorSchemaDirections.Response : VendorSchemaDirections.Request;
            var id = ElementId((string?)c.Attribute("code"), vendor, MaxCommandSuffix, out var idError);
            var fields = structs.ReadCommandFields(c.Elements("arg"), out var fieldError);
            var error = CommandError(name, source, (id, direction), idError, fieldError, ids, names);
            if (error is not null)
            {
                sink.Add(VendorPackIssueLevel.Element, $"{locator} › {Label(name, "command")}", error);
                continue;
            }
            ids.Add((id!.Value, direction));
            names.Add(Fold(name!));
            var response = (string?)c.Attribute("response") is { } named && named != "status" ? named : null;
            commands.Add(new VendorSchemaCommand(id.Value, name!, direction, response, fields));
        }
        return commands;
    }

    private static List<VendorSchemaCommand> DropOrphanResponses(
        IssueSink sink, string locator, List<VendorSchemaCommand> commands)
    {
        var responses = commands.Where(c => c.Direction == VendorSchemaDirections.Response)
            .Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        var kept = new List<VendorSchemaCommand>(commands.Count);
        foreach (var command in commands)
        {
            if (command.Response is null || responses.Contains(command.Response))
            {
                kept.Add(command);
                continue;
            }
            sink.Add(VendorPackIssueLevel.Element, $"{locator} › {command.Name}",
                $"its response {Label(command.Response, "?")} is not defined");
        }
        return kept;
    }

    private static List<VendorSchemaField> ReadFields(
        IEnumerable<XElement> elements, ISet<string> structs, IReadOnlySet<string> dropped, out string? error)
    {
        var fields = new List<VendorSchemaField>();
        var ids = new HashSet<uint>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var index = 0u;
        foreach (var element in elements)
        {
            var name = (string?)element.Attribute("name");
            var id = element.Attribute("fieldId") is { } explicitId ? Number(explicitId.Value) : index;
            var type = ResolveType(element, structs, dropped, out var typeError);
            error = FieldError(name, index, id, typeError, ids, names);
            index++;
            if (error is not null) return fields;
            ids.Add(id!.Value);
            names.Add(Fold(name!));
            fields.Add(new VendorSchemaField(id.Value, name!, type!, Flag(element, "optional"), Flag(element, "isNullable")));
        }
        error = null;
        return fields;
    }

    private static VendorSchemaType? ResolveType(
        XElement element, ISet<string> structs, IReadOnlySet<string> dropped, out string? error)
    {
        var type = (string?)element.Attribute("type") ?? "";
        var entry = (string?)element.Attribute("entryType");
        var resolved = ZapTypes.Resolve(type, entry, Flag(element, "array"), structs);
        var missing = string.Equals(type, "array", StringComparison.OrdinalIgnoreCase) ? entry : type;
        error = resolved is not null ? null
            : missing is null ? "an array needs an entryType"
            : dropped.Contains(missing) ? $"uses struct {missing}, which was dropped"
            : $"unknown type '{Shown(missing)}'";
        return resolved;
    }

    private static uint? ElementId(string? text, ushort vendor, uint maxSuffix, out string? error)
    {
        error = null;
        if (Number(text) is not { } code)
        {
            error = "missing or invalid code";
            return null;
        }
        if (code > 0xFFFF && code >> 16 != vendor)
        {
            error = $"code 0x{code:X8} carries a vendor prefix other than the cluster's 0x{vendor:X4}";
            return null;
        }
        var suffix = code & 0xFFFF;
        if (suffix <= maxSuffix) return ((uint)vendor << 16) | suffix;
        error = maxSuffix == MaxAttributeSuffix && suffix is >= 0xF000 and <= 0xFFFE
            ? $"0x{suffix:X4} is a global attribute id"
            : $"the id suffix 0x{suffix:X4} is outside 0x0000–0x{maxSuffix:X4}";
        return null;
    }

    private static uint? Number(string? text)
    {
        if (text is null) return null;
        var span = text.AsSpan().Trim();
        if (span.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return uint.TryParse(span[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hex) ? hex : null;
        return uint.TryParse(span, NumberStyles.None, CultureInfo.InvariantCulture, out var dec) ? dec : null;
    }

    private static bool Is(string? value, string expected) =>
        string.Equals(value, expected, StringComparison.OrdinalIgnoreCase);

    private static bool Flag(XElement element, string attribute) =>
        string.Equals((string?)element.Attribute(attribute), "true", StringComparison.OrdinalIgnoreCase);

    private static string OwnText(XElement element) =>
        string.Concat(element.Nodes().OfType<XText>().Select(t => t.Value)).Trim();

    private static string Fold(string name) => name.Replace("_", "", StringComparison.Ordinal).ToLowerInvariant();

    private static string Label(string? name, string fallback) =>
        string.IsNullOrEmpty(name) ? fallback : Identifier().IsMatch(name) ? name : Shown(name);

    private static string Shown(string text, int max = MaxShown) =>
        ManifestJson.Show(text, max, quoted: false, chars: max, shorthand: false);

    private sealed class IssueSink(string pack, string file, List<VendorPackIssue> issues)
    {
        private int _suppressed;

        public string File => file;
        public int Count { get; private set; }

        public void Add(VendorPackIssueLevel level, string locator, string message)
        {
            if (++Count > MaxIssuesPerFile && level != VendorPackIssueLevel.ZapFile)
            {
                _suppressed++;
                return;
            }
            issues.Add(new VendorPackIssue(level, pack, locator, message));
        }

        public void FileIssue(string message) => Add(VendorPackIssueLevel.ZapFile, file, message);

        public void Close()
        {
            if (_suppressed > 0)
                issues.Add(new VendorPackIssue(VendorPackIssueLevel.ZapFile, pack, file,
                    $"{_suppressed} more issues in this file are not listed"));
        }
    }
}
