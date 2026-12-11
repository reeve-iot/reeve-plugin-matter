using System.Text;
using Reeve.Matter.Protocol;

namespace Reeve.Plugins.Matter.VendorPacks;

public sealed record VendorPackSourceInput(
    string Url, VendorPackPointer? Pointer, VendorPackBundle? Bundle, string? Refusal = null);

public sealed record VendorPackSourceState(
    string Url, VendorPackPointer? Pointer, CompiledPack? Pack, IReadOnlyList<VendorPackIssue> Issues);

public sealed record VendorPackSnapshot(
    int Generation, string SchemaHash, IReadOnlyList<VendorPackSourceState> Sources,
    IReadOnlyList<VendorSchemaCluster> Schema, VendorPackIssue? Fault = null)
{
    public static readonly VendorPackSnapshot Empty = new(0, VendorSchemaHash.Of([]), [], []);

    public IEnumerable<CompiledPack> Accepted => Sources.Select(s => s.Pack).OfType<CompiledPack>();

    public CompiledPack? ForVendor(ushort vendorId) => Accepted.FirstOrDefault(p => p.VendorId == vendorId);
}

public sealed class VendorPackRegistry
{
    public const string FaultLocator = "registry";

    public const string ClusterCapLocator = "clusters";

    public const string SchemaSizeLocator = "schema size";

    public const string IssueCapLocator = "issues";

    public const int MaxIssuesPerSource = 200;

    public const int MaxSchemaClusters = 128;

    public const int MaxSchemaWireBytes = MatterAdapterSessionFrames.MaxCommandFrameBytes - 16 * 1024;

    private const int MaxNamedPastCapClusters = 3;

    private const int ShownErrorCodePoints = 200;

    internal const int MaxShownErrorChars = 512;

    private readonly Func<string, string, VendorPackBundle, VendorPackCompileResult> _compile;
    private readonly Dictionary<string, VendorPackCompileResult> _compiled = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();
    private VendorPackSnapshot _current = VendorPackSnapshot.Empty;
    private string _acceptedSignature = "";
    private string? _inputSignature;
    private bool _hasRebuilt;

    public VendorPackRegistry()
        : this((url, hash, bundle) => VendorPackCompiler.Compile(url, hash, bundle.Manifest, bundle.Zap))
    {
    }

    internal VendorPackRegistry(Func<string, string, VendorPackBundle, VendorPackCompileResult> compile) => _compile = compile;

    public VendorPackSnapshot Current => Volatile.Read(ref _current);

    public bool HasRebuilt => Volatile.Read(ref _hasRebuilt);

    public bool Update(IReadOnlyList<VendorPackSourceInput> sources)
    {
        lock (_gate)
        {
            try
            {
                var changed = Rebuild(sources);
                Volatile.Write(ref _hasRebuilt, true);
                return changed;
            }
            catch (Exception ex)
            {
                Volatile.Write(ref _current, Current with
                {
                    Fault = new(VendorPackIssueLevel.Registry, "", FaultLocator, ManifestJson.Show(
                        $"the vendor packs could not be rebuilt ({ex.GetType().Name}); the last view stands",
                        ShownErrorCodePoints)),
                });
                return false;
            }
        }
    }

    private sealed class RebuildState
    {
        public Dictionary<ushort, string> Vendors { get; } = [];
        public SchemaRoom Room { get; } = new();
        public List<string> Signature { get; } = [];
        public HashSet<string> Used { get; } = new(StringComparer.Ordinal);
        public bool Reproducible { get; set; } = true;
    }

    private bool Rebuild(IReadOnlyList<VendorPackSourceInput> sources)
    {
        var inputs = InputSignature(sources);
        if (_current.Fault is null && string.Equals(_inputSignature, inputs, StringComparison.Ordinal)) return false;

        var rebuild = new RebuildState();
        var states = new List<VendorPackSourceState>();
        foreach (var source in sources) states.Add(BuildSourceState(source, rebuild));

        var schema = states.Select(s => s.Pack).OfType<CompiledPack>().SelectMany(p => p.Clusters).OrderBy(c => c.Id).ToArray();
        var schemaHash = VendorSchemaHash.Of(schema);
        var accepted = string.Join("\n\n", rebuild.Signature);
        var changed = !string.Equals(_acceptedSignature, accepted, StringComparison.Ordinal);
        var previous = Current;
        _acceptedSignature = accepted;
        _inputSignature = rebuild.Reproducible ? inputs : null;
        Volatile.Write(ref _current,
            new VendorPackSnapshot(changed ? previous.Generation + 1 : previous.Generation, schemaHash, states, schema));
        foreach (var stale in _compiled.Keys.Where(k => !rebuild.Used.Contains(k)).ToArray()) _compiled.Remove(stale);
        return changed;
    }

    private VendorPackSourceState BuildSourceState(VendorPackSourceInput source, RebuildState rebuild)
    {
        if (string.IsNullOrWhiteSpace(source.Url))
        {
            return new VendorPackSourceState("", null, null,
                [new(VendorPackIssueLevel.Fetch, "", VendorPackFetcher.SourceLocator, "the source has no URL")]);
        }

        if (source.Refusal is { } refusal)
        {
            var refused = VendorPackFetcher.SafeUrl(source.Url);
            return new VendorPackSourceState(refused, null, null,
                [new(VendorPackIssueLevel.Source, refused, VendorPackFetcher.SourceLocator, Escape(refusal))]);
        }

        var url = source.Url;
        var shown = VendorPackFetcher.SafeUrl(url);
        var issues = new List<VendorPackIssue>();
        var pack = LoadPack(source, url, shown, issues, rebuild);

        if (pack is not null) rebuild.Signature.Add($"{url}\n{pack.Hash}");
        var pointer = source.Pointer is { } p
            ? p with
            {
                Url = shown, ETag = VendorPackFetcher.SafeETag(p.ETag),
                LastError = p.LastError is { } e ? Safe(e, url) : null,
            }
            : null;
        return new VendorPackSourceState(shown, pointer, pack, Bounded(issues, shown));
    }

    private CompiledPack? LoadPack(
        VendorPackSourceInput source, string url, string shown, List<VendorPackIssue> issues, RebuildState rebuild)
    {
        try
        {
            if (source.Pointer?.LastError is { } error)
                issues.Add(new(source.Pointer.LastErrorLevel ?? VendorPackIssueLevel.Fetch, shown,
                    VendorPackFetcher.SourceLocator, Safe(error, url)));
            return source.Pointer?.BundleHash is { } hash
                ? AdmitBundle(source, hash, url, shown, issues, rebuild)
                : null;
        }
        catch (Exception ex)
        {
            issues.Add(new(VendorPackIssueLevel.Manifest, shown, VendorPackFetcher.ManifestLocator,
                Safe($"the pack could not be loaded: {ex.Message}", url)));
            return null;
        }
    }

    private CompiledPack? AdmitBundle(
        VendorPackSourceInput source, string hash, string url, string shown, List<VendorPackIssue> issues,
        RebuildState rebuild)
    {
        if (source.Bundle is null)
        {
            issues.Add(new(VendorPackIssueLevel.Fetch, shown, VendorPackFetcher.SourceLocator,
                "the stored bundle is missing or unreadable"));
            return null;
        }

        var key = $"{url}\n{hash}";
        rebuild.Used.Add(key);
        if (!_compiled.TryGetValue(key, out var result))
        {
            var fenced = SafeCompile(url, shown, hash, source.Bundle);
            result = fenced.Result;
            if (fenced.Answered) _compiled[key] = result;
            else rebuild.Reproducible = false;
        }
        issues.AddRange(result.Issues);
        return Admit(result.Pack, shown, rebuild.Vendors, rebuild.Room, issues);
    }

    private static List<VendorPackIssue> Bounded(List<VendorPackIssue> issues, string shown)
    {
        if (issues.Count <= MaxIssuesPerSource) return issues;
        var listed = issues.Take(MaxIssuesPerSource).ToList();
        listed.Add(new(VendorPackIssueLevel.Registry, shown, IssueCapLocator,
            $"{issues.Count - MaxIssuesPerSource} more issues from this source are not listed"));
        return listed;
    }

    private sealed class SchemaRoom
    {
        public Dictionary<uint, string> Owners { get; } = [];

        public long Bytes { get; private set; }

        public void Take(VendorSchemaCluster cluster, string owner)
        {
            Owners[cluster.Id] = owner;
            Bytes += VendorSchemaHash.WireBytes(cluster);
        }
    }

    private static CompiledPack? Admit(
        CompiledPack? pack, string shown, Dictionary<ushort, string> vendors, SchemaRoom room,
        List<VendorPackIssue> issues)
    {
        if (pack is null) return null;
        if (vendors.TryGetValue(pack.VendorId, out var owner))
        {
            issues.Add(new(VendorPackIssueLevel.Manifest, shown, "pack.json › vendorId",
                $"vendor 0x{pack.VendorId:X4} is already claimed by {owner}; one pack per vendor"));
            return null;
        }

        var placement = PlaceClusters(pack, shown, room);
        if (placement.Refusals.Count > 0)
        {
            pack = pack with
            {
                Clusters = placement.Kept.ToArray(),
                SchemaHash = VendorSchemaHash.Of(placement.Kept),
                Bindings = pack.Bindings.Where(b => !placement.Dropped.Contains(b.ClusterId)).ToArray(),
                Issues = pack.Issues.Concat(placement.Refusals).ToArray(),
            };
            issues.AddRange(placement.Refusals);
        }

        pack = DropProfilesOfLostSelector(pack, placement.Dropped, shown, issues);

        vendors[pack.VendorId] = shown;
        foreach (var cluster in pack.Clusters) room.Take(cluster, shown);
        return pack;
    }

    private sealed class ClusterPlacement
    {
        public List<VendorSchemaCluster> Kept { get; } = [];
        public HashSet<uint> Dropped { get; } = [];
        public List<VendorPackIssue> Refusals { get; } = [];
        public List<VendorSchemaCluster> PastCap { get; } = [];
        public List<VendorSchemaCluster> PastSize { get; } = [];
    }

    private static ClusterPlacement PlaceClusters(CompiledPack pack, string shown, SchemaRoom room)
    {
        var placement = new ClusterPlacement();
        var bytes = room.Bytes;
        foreach (var cluster in pack.Clusters)
        {
            if (room.Owners.TryGetValue(cluster.Id, out var holder))
            {
                placement.Dropped.Add(cluster.Id);
                placement.Refusals.Add(new(VendorPackIssueLevel.Cluster, shown,
                    $"{ManifestJson.Show(cluster.Name)} (0x{cluster.Id:X8})",
                    $"cluster 0x{cluster.Id:X8} is already loaded from {holder}; this copy and its bindings are dropped"));
                continue;
            }

            var size = VendorSchemaHash.WireBytes(cluster);
            var past = room.Owners.Count + placement.Kept.Count >= MaxSchemaClusters ? placement.PastCap
                : bytes + size > MaxSchemaWireBytes ? placement.PastSize
                : null;
            if (past is not null)
            {
                past.Add(cluster);
                placement.Dropped.Add(cluster.Id);
                continue;
            }
            bytes += size;
            placement.Kept.Add(cluster);
        }

        if (placement.PastCap.Count > 0)
            placement.Refusals.Add(PastRoom(shown, ClusterCapLocator, placement.PastCap,
                $"{placement.PastCap.Count} clusters are past the {MaxSchemaClusters}-cluster schema cap"));
        if (placement.PastSize.Count > 0)
            placement.Refusals.Add(PastRoom(shown, SchemaSizeLocator, placement.PastSize,
                $"{placement.PastSize.Count} clusters are past the {MaxSchemaWireBytes / (1024.0 * 1024):0.0} MiB schema size cap"));
        return placement;
    }

    private static CompiledPack DropProfilesOfLostSelector(
        CompiledPack pack, HashSet<uint> dropped, string shown, List<VendorPackIssue> issues)
    {
        if (pack.Profiles is not { } profiles || !dropped.Contains(profiles.SelectorClusterId)) return pack;

        var lost = new VendorPackIssue(VendorPackIssueLevel.Profile, shown, "pack.json › profiles.selector",
            $"the selector cluster 0x{profiles.SelectorClusterId:X8} was dropped, so the profiles and every "
            + "binding that reads one of their tables are dropped");
        issues.Add(lost);
        return pack with
        {
            Profiles = null,
            Bindings = pack.Bindings.Where(b => b.Table is null).ToArray(),
            Issues = pack.Issues.Append(lost).ToArray(),
        };
    }

    private static VendorPackIssue PastRoom(
        string shown, string locator, List<VendorSchemaCluster> past, string reason)
    {
        var named = past.Take(MaxNamedPastCapClusters).Select(c => $"{ManifestJson.Show(c.Name)} (0x{c.Id:X8})");
        var rest = past.Count - Math.Min(MaxNamedPastCapClusters, past.Count);
        return new VendorPackIssue(VendorPackIssueLevel.Cluster, shown, locator,
            $"{reason}; neither they nor their bindings are loaded: " + string.Join(", ", named)
            + (rest > 0 ? $", and {rest} more" : ""));
    }

    private static string InputSignature(IReadOnlyList<VendorPackSourceInput> sources)
    {
        var text = new StringBuilder();
        foreach (var source in sources)
            text.Append(source.Url).Append('\u001f').Append(source.Refusal).Append('\u001f')
                .Append(source.Pointer).Append('\u001f').Append(source.Bundle is null ? '-' : 'b')
                .Append('\u001e');
        return text.ToString();
    }

    private (VendorPackCompileResult Result, bool Answered) SafeCompile(
        string url, string shown, string hash, VendorPackBundle bundle)
    {
        try
        {
            return (_compile(shown, hash, bundle), true);
        }
        catch (Exception ex)
        {
            return (new(null, [new(VendorPackIssueLevel.Manifest, shown, VendorPackFetcher.ManifestLocator,
                Safe($"the compiler failed: {ex.Message}", url))]), false);
        }
    }

    private static string Safe(string text, string url) =>
        ManifestJson.Show(VendorPackFetcher.WithoutCredentials(text, url), ShownErrorCodePoints, quoted: false,
            chars: MaxShownErrorChars);

    private static string Escape(string text) =>
        ManifestJson.Show(text, ShownErrorCodePoints, quoted: false, chars: MaxShownErrorChars);
}
