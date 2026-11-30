using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using Reeve.Matter.Protocol;
using Reeve.Plugins.Matter.VendorPacks;
using Xunit;

namespace Reeve.Plugins.Matter.Tests.VendorPacks;

public sealed class VendorPackSizeBudgetTests
{
    private const string Url = "http://packs.test/wide/pack.json";

    private static Dictionary<string, string> ZapFiles(int files, int clustersPerFile, int structsPerCluster)
    {
        var made = new Dictionary<string, string>(StringComparer.Ordinal);
        var suffix = 0xFC00u;
        for (var f = 0; f < files; f++)
        {
            var xml = new StringBuilder("<configurator>");
            for (var s = 0; s < structsPerCluster; s++)
            {
                xml.Append($"<struct name=\"S{f}_{s}\">");
                for (var i = 0; i < 4; i++) xml.Append($"<item name=\"f{i}\" type=\"int32u\"/>");
                xml.Append("</struct>");
            }
            for (var c = 0; c < clustersPerFile; c++, suffix++)
            {
                xml.Append($"<cluster manufacturerCode=\"0xFFF1\"><name>W{f}_{c}</name><code>0x{suffix:X4}</code>");
                for (var s = 0; s < structsPerCluster; s++)
                    xml.Append($"<attribute side=\"server\" code=\"0x{s:X4}\" type=\"S{f}_{s}\">A{s}</attribute>");
                xml.Append("</cluster>");
            }
            made[$"w{f}.xml"] = xml.Append("</configurator>").ToString();
        }
        return made;
    }

    private static string Manifest(int files) => $$"""
        { "packFormat": 1, "name": "wide", "version": "1", "vendorId": 65521,
          "zap": [{{string.Join(", ", Enumerable.Range(0, files).Select(f => $"\"w{f}.xml\""))}}],
          "bindings": [] }
        """;

    [Fact]
    public void A_pack_spread_over_its_files_compiles_no_more_clusters_than_the_merged_schema_holds()
    {
        var files = ZapFiles(16, 63, 4);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var result = VendorPackCompiler.Compile(Url, "h1", Manifest(16), files);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        result.Pack!.Clusters.Should().HaveCount(VendorPackRegistry.MaxSchemaClusters,
            "16 files of 63 clusters break no per-file cap, so only a pack-wide one can bound them");
        result.Issues.Should().Contain(i => i.Level == VendorPackIssueLevel.ZapFile
            && i.Message.Contains(VendorPackRegistry.MaxSchemaClusters.ToString()));
        allocated.Should().BeLessThan(32L * 1024 * 1024,
            "the cap has to bite before the schema is built, not after; {0} bytes were allocated", allocated);
    }

    [Fact]
    public void A_pack_spread_over_its_files_carries_no_more_structs_than_one_file_may()
    {
        var result = VendorPackCompiler.Compile(Url, "h1", Manifest(16), ZapFiles(16, 8, 64));

        result.Pack!.Clusters.Sum(c => c.Structs.Count).Should()
            .BeLessThanOrEqualTo(ZapParser.MaxCarriedStructsPerPack,
                "the per-file struct cap multiplies by the 16 files a manifest may name");
        result.Pack.Clusters.Should().NotBeEmpty();
    }

    [Fact]
    public void Hashing_the_same_clusters_again_writes_none_of_them_again()
    {
        var clusters = VendorPackCompiler.Compile(Url, "h1", Manifest(16), ZapFiles(16, 63, 4)).Pack!.Clusters;
        var first = VendorSchemaHash.Of(clusters);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var again = VendorSchemaHash.Of(clusters);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        again.Should().Be(first);
        allocated.Should().BeLessThan(64 * 1024,
            "Compile, Admit and every Rebuild hash the same objects; {0} bytes were allocated", allocated);
    }

    private static VendorSchemaCluster ManyAttributes(uint id, int attributes, string name = "") =>
        new(id, name,
            Enumerable.Range(0, attributes)
                .Select(i => new VendorSchemaAttribute((uint)i, $"A{i}", new VendorSchemaType("uint32"), false, false))
                .ToArray(),
            [], []);

    private static int SentFrameBytes(IReadOnlyList<VendorSchemaCluster> clusters) =>
        MatterAdapterSessionFrames.CommandFrameBytes(MatterAdapterSessionFrames.ToCommand(
            MatterAdapterSessionFrames.CommandKinds.VendorSchemaLoad,
            new MatterVendorSchemaLoadRequest(Guid.NewGuid(), VendorSchemaHash.Of(clusters), clusters), MatterProtocolJson.Default.MatterVendorSchemaLoadRequest, Guid.NewGuid()));

    private static VendorSchemaCluster ClusterOfWireSize(long wireBytes)
    {
        var perAttribute = (VendorSchemaHash.WireBytes(ManyAttributes(1, 2000)) - VendorSchemaHash.WireBytes(ManyAttributes(1, 1000))) / 1000.0;
        var core = ManyAttributes(0xFFF1FC00, (int)(wireBytes / perAttribute * 0.98));
        return core with { Name = new string('x', (int)(wireBytes - VendorSchemaHash.WireBytes(core))) };
    }

    [Fact]
    public void A_cluster_is_measured_by_what_it_adds_to_the_frame_the_host_sends()
    {
        var cluster = new VendorSchemaCluster(0xFFF1FC00, "A \"quoted\" \\ <name> \u00e9",
            [new VendorSchemaAttribute(0, "ModelCode", new VendorSchemaType("uint32"), false, false)], [], []);
        var alone = SentFrameBytes([]);

        SentFrameBytes([cluster]).Should().Be(alone + VendorSchemaHash.WireBytes(cluster),
            "the budget counts the escaped bytes the cluster occupies in the frame");
    }

    [Fact]
    public void The_merged_schema_stops_at_the_load_frame_size_cap()
    {
        var registry = new VendorPackRegistry((url, hash, _) => new(FatPack(url, hash), []));

        registry.Update([Source("http://packs.test/a/pack.json"), Source("http://packs.test/b/pack.json")]);

        SentFrameBytes(registry.Current.Schema).Should()
            .BeLessThanOrEqualTo(MatterAdapterSessionFrames.MaxCommandFrameBytes,
                "the whole schema goes to the adapter in one frame");
        registry.Current.Schema.Should().NotBeEmpty();
        registry.Current.Sources.Should().Contain(s =>
            s.Issues.Any(i => i.Locator == VendorPackRegistry.SchemaSizeLocator));
    }

    [Fact]
    public void A_realistic_schema_at_the_budget_loads_and_one_byte_over_it_is_refused()
    {
        var under = ClusterOfWireSize(VendorPackRegistry.MaxSchemaWireBytes);
        var over = under with { Name = under.Name + "x" };
        VendorSchemaHash.WireBytes(under).Should().Be(VendorPackRegistry.MaxSchemaWireBytes);

        var accepted = RegistryFor(under);
        accepted.Current.Schema.Should().ContainSingle().Which.Should().Be(under);
        var frame = SentFrameBytes(accepted.Current.Schema);
        frame.Should().BeLessThanOrEqualTo(MatterAdapterSessionFrames.MaxCommandFrameBytes,
            "an accepted schema has to fit the adapter's inbound frame cap once the host has escaped and wrapped it");
        frame.Should().BeGreaterThan(JsonSerializer.SerializeToUtf8Bytes(
            under, MatterAdapterSessionFrames.PayloadOptions).Length * 3 / 2,
            "the quotes of a real schema are escaped again on the wire, which a raw-size budget never counts");

        var refused = RegistryFor(over);
        refused.Current.Schema.Should().BeEmpty();
        refused.Current.Sources.Single().Issues.Should().Contain(i => i.Locator == VendorPackRegistry.SchemaSizeLocator);
    }

    private static VendorPackRegistry RegistryFor(VendorSchemaCluster cluster)
    {
        var registry = new VendorPackRegistry((url, hash, _) =>
        {
            var clusters = new[] { cluster };
            return new(new CompiledPack(url, "pack", "1", $"{url}\n{hash}",
                VendorSchemaHash.Of(clusters), 0xFFF1, clusters, [], null, []), []);
        });
        registry.Update([Source(Url)]);
        return registry;
    }

    [Fact]
    public void A_tick_that_changes_nothing_does_far_less_work_than_one_that_changes_a_pack()
    {
        var registry = new VendorPackRegistry((url, hash, _) => new(FatPack(url, hash), []));
        var first = Source("http://packs.test/a/pack.json");
        registry.Update([first]);

        var before = GC.GetAllocatedBytesForCurrentThread();
        registry.Update([first]).Should().BeFalse();
        var idle = GC.GetAllocatedBytesForCurrentThread() - before;

        before = GC.GetAllocatedBytesForCurrentThread();
        registry.Update([Source("http://packs.test/a/pack.json", "h2")]).Should().BeTrue();
        var busy = GC.GetAllocatedBytesForCurrentThread() - before;

        idle.Should().BeLessThan(busy / 50,
            "the tick calls Update every five minutes whether anything moved or not; {0} against {1} bytes",
            idle, busy);
    }

    [Fact]
    public void A_source_whose_pointer_moved_is_rebuilt_though_its_bundle_did_not()
    {
        const string url = "http://packs.test/a/pack.json";
        var registry = new VendorPackRegistry((u, hash, _) => new(FatPack(u, hash), []));
        registry.Update([Source(url)]);

        registry.Update([Source(url) with
        {
            Pointer = new VendorPackPointer(url, "h1", null, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch,
                "the manifest answered 404"),
        }]);

        registry.Current.Sources.Single().Issues.Should()
            .ContainSingle(i => i.Message.Contains("404", StringComparison.Ordinal));
    }

    private static VendorPackSourceInput Source(string url, string hash = "h1") =>
        new(url, new VendorPackPointer(url, hash, null, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, null),
            new VendorPackBundle("{}", new SortedDictionary<string, string>(StringComparer.Ordinal)));

    private static CompiledPack FatPack(string url, string hash)
    {
        var vendor = (ushort)(url.Contains("/b/", StringComparison.Ordinal) ? 0xFFF2 : 0xFFF1);
        var fields = Enumerable.Range(0, 16)
            .Select(i => new VendorSchemaField((uint)i, $"Field{i}Name", new VendorSchemaType("uint32"), false, false))
            .ToArray();
        var structs = Enumerable.Range(0, 128)
            .Select(i => new VendorSchemaStruct($"StructNumber{i}", fields)).ToArray();
        var clusters = Enumerable.Range(0, 64)
            .Select(i => new VendorSchemaCluster(((uint)vendor << 16) | (0xFC00u + (uint)i),
                $"Cluster{i}", [], [], structs))
            .ToArray();
        return new CompiledPack(url, "fat", "1", $"{url}\n{hash}", VendorSchemaHash.Of(clusters), vendor,
            clusters, [], null, []);
    }
}
