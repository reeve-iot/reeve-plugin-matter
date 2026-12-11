using System.Xml.Linq;
using Reeve.Matter.Protocol;

namespace Reeve.Plugins.Matter.VendorPacks;

public static partial class ZapParser
{
    private const int MaxStructsPerCluster = 256;
    private const int MaxStructsPerFile = 1024;

    private const int MaxClosureEntriesPerFile =
        (MaxStructsPerCluster * (MaxStructsPerCluster + 1) / 2) + (4 * MaxStructsPerCluster);

    private static readonly HashSet<string> NoStructs = new(StringComparer.Ordinal);

    private static readonly HashSet<string> MatterGlobalTypeNames = new(StringComparer.Ordinal)
    {
        "bool", "currency", "double", "enum8", "enum16", "hwadr", "int8", "int16", "int24", "int32", "int40",
        "int48", "int56", "int64", "ipadr", "ipv4adr", "ipv6adr", "ipv6pre", "list", "locationdesc", "map8",
        "map16", "map32", "map64", "money", "namespace", "octstr", "percent", "percent100ths", "price", "priority",
        "semtag", "single", "status", "string", "struct", "tag", "temperature", "uint8", "uint16", "uint24",
        "uint32", "uint40", "uint48", "uint56", "uint64", "ThreeLevelAutoEnum",
    };

    private static bool IsReservedTypeName(string name) =>
        MatterGlobalTypeNames.Contains(name) || ZapTypes.Scalar(name) is not null
        || string.Equals(name, "array", StringComparison.OrdinalIgnoreCase);

    private static StructTable ReadStructs(IssueSink sink, XElement root)
    {
        var declared = new Dictionary<string, StructNode>(StringComparer.Ordinal);
        var nodes = DeclareStructs(sink, root, declared);
        LinkStructFields(nodes, declared);
        new CycleMarker().Run(nodes);
        DropUsersOfDroppedStructs(nodes);
        return CollectStructTable(sink, nodes);
    }

    private static List<StructNode> DeclareStructs(IssueSink sink, XElement root, Dictionary<string, StructNode> declared)
    {
        var nodes = new List<StructNode>();
        var read = 0;
        foreach (var element in root.Elements("struct"))
        {
            var name = (string?)element.Attribute("name");
            if (++read > MaxStructsPerFile)
            {
                sink.FileIssue($"the file declares more than {MaxStructsPerFile} structs; {Label(name, "?")} and the "
                    + "ones after it are not read, so a type that names one reads as unknown");
                break;
            }
            var error = StructDeclarationError(name, declared);
            if (error is not null)
            {
                sink.Add(VendorPackIssueLevel.Element, $"{sink.File} › struct {Label(name, "?")}", error);
                continue;
            }
            var node = new StructNode(name!, element);
            declared.Add(node.Name, node);
            nodes.Add(node);
        }
        return nodes;
    }

    private static string? StructDeclarationError(string? name, Dictionary<string, StructNode> declared) =>
        name is null || !Identifier().IsMatch(name) ? "missing or invalid struct name"
        : IsReservedTypeName(name) ? "a struct cannot reuse a type name"
        : declared.ContainsKey(name) ? "the struct name is declared twice; the first declaration stays"
        : null;

    private static void LinkStructFields(List<StructNode> nodes, Dictionary<string, StructNode> declared)
    {
        var names = declared.Keys.ToHashSet(StringComparer.Ordinal);
        foreach (var node in nodes)
        {
            node.Fields = ReadFields(node.Element.Elements("item"), names, NoStructs, out node.Error);
            if (node.Error is not null) continue;
            foreach (var field in node.Fields) LinkFieldTypes(node, field, declared);
        }
    }

    private static void LinkFieldTypes(StructNode node, VendorSchemaField field, Dictionary<string, StructNode> declared)
    {
        foreach (var type in (ReadOnlySpan<string?>)[field.Type.Base, field.Type.Entry])
        {
            if (type is null || !declared.TryGetValue(type, out var target)) continue;
            node.Uses.Add(target);
            target.UsedBy.Add((node, field.Name));
        }
    }

    private static void DropUsersOfDroppedStructs(List<StructNode> nodes)
    {
        var pending = new Queue<StructNode>(nodes.Where(n => n.Error is not null));
        while (pending.TryDequeue(out var bad))
        {
            foreach (var (user, field) in bad.UsedBy)
            {
                if (user.Error is not null) continue;
                user.Error = $"{field}: uses struct {bad.Name}, which was dropped";
                pending.Enqueue(user);
            }
        }
    }

    private static StructTable CollectStructTable(IssueSink sink, List<StructNode> nodes)
    {
        var valid = new Dictionary<string, StructNode>(StringComparer.Ordinal);
        var dropped = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in nodes)
        {
            if (node.Error is null)
            {
                valid.Add(node.Name, node);
                continue;
            }
            dropped.Add(node.Name);
            sink.Add(VendorPackIssueLevel.Element, $"{sink.File} › struct {node.Name}", node.Error);
        }
        return new StructTable(valid, dropped);
    }

    private sealed class CycleMarker
    {
        private readonly Stack<StructNode> _open = new();
        private readonly Stack<(StructNode Node, int Edge)> _work = new();
        private int _next;

        public void Run(List<StructNode> nodes)
        {
            foreach (var start in nodes)
            {
                if (start.Error is not null || start.Index >= 0) continue;
                Enter(start);
                while (_work.TryPop(out var frame)) Step(frame.Node, frame.Edge);
            }
        }

        private void Step(StructNode node, int edge)
        {
            if (edge < node.Uses.Count) Follow(node, edge);
            else Finish(node);
        }

        private void Follow(StructNode node, int edge)
        {
            _work.Push((node, edge + 1));
            var target = node.Uses[edge];
            if (target.Error is not null) return;
            if (target.Index < 0) Enter(target);
            else if (target.OnStack) node.Low = Math.Min(node.Low, target.Index);
        }

        private void Finish(StructNode node)
        {
            if (_work.TryPeek(out var parent)) parent.Node.Low = Math.Min(parent.Node.Low, node.Low);
            if (node.Low != node.Index) return;

            var members = new List<StructNode>();
            StructNode member;
            do
            {
                member = _open.Pop();
                member.OnStack = false;
                members.Add(member);
            } while (member != node);
            if (members.Count == 1 && !node.Uses.Contains(node)) return;
            foreach (var m in members) m.Error = "its fields refer back to it through a struct reference cycle";
        }

        private void Enter(StructNode node)
        {
            node.Index = node.Low = _next++;
            node.OnStack = true;
            _open.Push(node);
            _work.Push((node, 0));
        }
    }

    private sealed class StructNode(string name, XElement element)
    {
        public string Name { get; } = name;
        public XElement Element { get; } = element;
        public List<VendorSchemaField> Fields { get; set; } = [];
        public string? Error;
        public List<StructNode> Uses { get; } = [];
        public List<(StructNode User, string Field)> UsedBy { get; } = [];
        public int Index { get; set; } = -1;
        public int Low { get; set; }
        public bool OnStack { get; set; }
    }

    private sealed class StructTable(Dictionary<string, StructNode> valid, HashSet<string> dropped)
    {
        private readonly HashSet<string> _names = valid.Keys.ToHashSet(StringComparer.Ordinal);
        private readonly Dictionary<string, HashSet<string>?> _closures = new(StringComparer.Ordinal);
        private int _closureEntries;

        public VendorSchemaType? Resolve(XElement element, out string? error) =>
            ResolveType(element, _names, dropped, out error);

        public List<VendorSchemaField> ReadCommandFields(IEnumerable<XElement> elements, out string? error) =>
            ZapParser.ReadFields(elements, _names, dropped, out error);

        public List<VendorSchemaStruct>? Carried(IEnumerable<VendorSchemaType> types, out string? refusal)
        {
            refusal = null;
            var carried = new HashSet<string>(StringComparer.Ordinal);
            foreach (var type in types)
            {
                var name = type.Entry ?? type.Base;
                if (!valid.ContainsKey(name) || carried.Contains(name)) continue;
                if (ClosureOf(name) is not { } closure)
                {
                    refusal = _closureEntries > MaxClosureEntriesPerFile
                        ? $"the file has spent the {MaxClosureEntriesPerFile} struct references this parser follows"
                        : TooMany;
                    return null;
                }
                carried.UnionWith(closure);
                if (carried.Count > MaxStructsPerCluster)
                {
                    refusal = TooMany;
                    return null;
                }
            }
            return carried.Order(StringComparer.Ordinal)
                .Select(n => new VendorSchemaStruct(n, valid[n].Fields)).ToList();
        }

        private static string TooMany => $"it would carry more than {MaxStructsPerCluster} structs";

        private void SettleClosure(StructNode node)
        {
            var closure = new HashSet<string>(StringComparer.Ordinal) { node.Name };
            var kept = true;
            foreach (var used in node.Uses)
            {
                if (_closures[used.Name] is not { } sub) { kept = false; break; }
                closure.UnionWith(sub);
                if (closure.Count > MaxStructsPerCluster) { kept = false; break; }
            }
            _closureEntries += closure.Count;
            _closures[node.Name] = kept ? closure : null;
        }

        private HashSet<string>? ClosureOf(string root)
        {
            if (_closures.TryGetValue(root, out var known)) return known;
            var work = new Stack<(StructNode Node, int Edge)>();
            work.Push((valid[root], 0));
            while (work.TryPop(out var frame))
            {
                if (_closureEntries > MaxClosureEntriesPerFile) return null;
                var (node, edge) = frame;
                if (_closures.ContainsKey(node.Name)) continue;
                if (edge < node.Uses.Count)
                {
                    work.Push((node, edge + 1));
                    if (!_closures.ContainsKey(node.Uses[edge].Name)) work.Push((node.Uses[edge], 0));
                    continue;
                }
                SettleClosure(node);
            }
            return _closures[root];
        }
    }
}
