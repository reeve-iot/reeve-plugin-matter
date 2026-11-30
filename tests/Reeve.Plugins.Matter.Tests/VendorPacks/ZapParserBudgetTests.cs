using System.Diagnostics;
using System.Text;
using AwesomeAssertions;
using Reeve.Plugins.Matter.VendorPacks;
using Xunit;

namespace Reeve.Plugins.Matter.Tests.VendorPacks;

public sealed class ZapParserBudgetTests
{
    private static readonly TimeSpan Backstop = TimeSpan.FromSeconds(10);
    private const int SizeCap = 1024 * 1024;

    private const long BytesAtTheCaps = 6L * 1024 * 1024;

    private const int BytesPerCharacter = 32;
    private const int BytesPerCharacterOnOneElement = 96;

    private readonly List<VendorPackIssue> _issues = [];

    private ZapDocument BoundedParse(string xml, int bytesPerCharacter = BytesPerCharacter)
    {
        var watch = Stopwatch.StartNew();
        var before = GC.GetAllocatedBytesForCurrentThread();
        var document = ZapParser.Parse("acme", "f.xml", xml, _issues);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        watch.Stop();

        allocated.Should().BeLessThan(BytesAtTheCaps + ((long)bytesPerCharacter * xml.Length),
            "{0} characters may not allocate {1} bytes", xml.Length, allocated);
        watch.Elapsed.Should().BeLessThan(Backstop);
        return document;
    }

    [Theory]
    [InlineData(140_000)]
    [InlineData((SizeCap - 200) / 7)]
    public void Deep_nesting_is_refused_with_a_file_issue(int depth)
    {
        var sb = new StringBuilder("<configurator><cluster manufacturerCode=\"0xFFF1\"><name>");
        for (var i = 0; i < depth; i++) sb.Append("<a>");
        for (var i = 0; i < depth; i++) sb.Append("</a>");
        sb.Append("</name><code>0xFC00</code></cluster></configurator>");

        BoundedParse(sb.ToString()).Clusters.Should().BeEmpty();

        _issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.ZapFile);
    }

    [Fact]
    public void A_megabyte_struct_chain_ending_in_a_broken_struct_stays_within_budget()
    {
        var sb = new StringBuilder("<configurator>");
        var n = 0;
        for (; sb.Length < 1_000_000; n++) sb.Append($"<struct name=\"S{n}\"><item name=\"x\" type=\"S{n + 1}\"/></struct>");
        sb.Append($"<struct name=\"S{n}\"><item name=\"x\" type=\"nope\"/></struct>");
        sb.Append("<cluster manufacturerCode=\"0xFFF1\"><name>A</name><code>0xFC00</code>");
        sb.Append("<attribute code=\"0\" type=\"S0\">Head</attribute></cluster></configurator>");

        BoundedParse(sb.ToString()).Clusters.Single().Attributes.Should().BeEmpty();
    }

    [Fact]
    public void A_megabyte_valid_struct_chain_stays_within_budget()
    {
        var sb = new StringBuilder("<configurator><struct name=\"S0\"><item name=\"x\" type=\"int8u\"/></struct>");
        var n = 1;
        for (; sb.Length < 1_000_000; n++) sb.Append($"<struct name=\"S{n}\"><item name=\"x\" type=\"S{n - 1}\"/></struct>");
        sb.Append("<cluster manufacturerCode=\"0xFFF1\"><name>A</name><code>0xFC00</code>");
        sb.Append("<attribute code=\"0\" type=\"S0\">Leaf</attribute></cluster></configurator>");

        BoundedParse(sb.ToString()).Clusters.Single().Structs.Should().ContainSingle();
    }

    [Fact]
    public void Eighteen_thousand_attributes_stay_within_budget()
    {
        var sb = new StringBuilder("<configurator><cluster manufacturerCode=\"0xFFF1\"><name>A</name><code>0xFC00</code>");
        for (var i = 0; i < 18_000; i++) sb.Append($"<attribute code=\"{i}\" type=\"int8u\">A{i}</attribute>");
        sb.Append("</cluster></configurator>");

        BoundedParse(sb.ToString()).Clusters.Single().Attributes.Should().HaveCount(18_000);
        _issues.Should().BeEmpty();
    }

    [Fact]
    public void A_megabyte_of_attributes_on_one_element_stays_within_budget()
    {
        var sb = new StringBuilder("<configurator><cluster manufacturerCode=\"0xFFF1\" ");
        for (var i = 0; sb.Length < SizeCap - 200; i++) sb.Append($"a{i}=\"v\" ");
        sb.Append("><name>A</name><code>0xFC00</code></cluster></configurator>");

        BoundedParse(sb.ToString(), BytesPerCharacterOnOneElement).Clusters.Should().ContainSingle();
    }

    [Fact]
    public void A_megabyte_of_arguments_stays_within_budget()
    {
        var sb = new StringBuilder("<configurator><cluster manufacturerCode=\"0xFFF1\"><name>A</name><code>0xFC00</code><command code=\"0\" name=\"C\">");
        for (var i = 0; sb.Length < 1_000_000; i++) sb.Append($"<arg name=\"F{i}\" type=\"int8u\"/>");
        sb.Append("</command></cluster></configurator>");

        BoundedParse(sb.ToString());
    }

    [Fact]
    public void Many_clusters_next_to_many_structs_stay_within_budget()
    {
        var sb = new StringBuilder("<configurator>");
        for (var i = 0; sb.Length < 500_000; i++) sb.Append($"<struct name=\"S{i}\"/>");
        for (var c = 0; sb.Length < 1_000_000; c++)
            sb.Append($"<cluster manufacturerCode=\"0xFFF1\"><name>C{c}</name><code>{0xFC00 + (c % 1000)}</code></cluster>");
        sb.Append("</configurator>");

        BoundedParse(sb.ToString());
    }

    [Fact]
    public void Many_clusters_sharing_a_deep_struct_stay_within_budget()
    {
        var sb = new StringBuilder("<configurator><struct name=\"S0\"><item name=\"x\" type=\"int8u\"/></struct>");
        for (var n = 1; n < 5_000; n++) sb.Append($"<struct name=\"S{n}\"><item name=\"x\" type=\"S{n - 1}\"/></struct>");
        for (var c = 0; sb.Length < 1_000_000; c++)
        {
            sb.Append($"<cluster manufacturerCode=\"0x{1 + (c / 900):X4}\"><name>C{c}</name><code>{0xFC00 + (c % 900)}</code>");
            sb.Append("<attribute code=\"0\" type=\"S4999\">T</attribute></cluster>");
        }
        sb.Append("</configurator>");

        BoundedParse(sb.ToString());
    }

    [Fact]
    public void Many_clusters_each_carrying_a_full_closure_stop_at_the_carried_cap()
    {
        var sb = new StringBuilder("<configurator><struct name=\"S0\"><item name=\"x\" type=\"int8u\"/></struct>");
        for (var n = 1; n < 256; n++) sb.Append($"<struct name=\"S{n}\"><item name=\"x\" type=\"S{n - 1}\"/></struct>");
        for (var c = 0; sb.Length < 1_000_000; c++)
        {
            sb.Append($"<cluster manufacturerCode=\"0x{1 + (c / 900):X4}\"><name>C{c}</name><code>{0xFC00 + (c % 900)}</code>");
            sb.Append("<attribute code=\"0\" type=\"S255\">T</attribute></cluster>");
        }
        sb.Append("</configurator>");

        var document = BoundedParse(sb.ToString());

        document.Clusters.Sum(c => c.Structs.Count).Should().BeLessThanOrEqualTo(4096);
        _issues.Should().Contain(i => i.Level == VendorPackIssueLevel.ZapFile);
    }

    [Fact]
    public void A_megabyte_of_one_repeated_cluster_id_stays_within_budget()
    {
        var sb = new StringBuilder("<configurator>").Append(Chain(256));
        for (var c = 0; sb.Length < 1_000_000; c++)
            sb.Append("<cluster manufacturerCode=\"0xFFF1\"><name>C</name><code>0xFC00</code>"
                + "<attribute code=\"0\" type=\"S255\">T</attribute></cluster>");
        sb.Append("</configurator>");

        BoundedParse(sb.ToString()).Clusters.Should().ContainSingle().Which.Structs.Should().HaveCount(256);

        _issues.Should().Contain(i => i.Level == VendorPackIssueLevel.ZapFile && i.Message.Contains("64 clusters"));
    }

    [Fact]
    public void A_megabyte_of_clusters_repeating_one_folded_name_stays_within_budget()
    {
        var sb = new StringBuilder("<configurator>").Append(Chain(256));
        for (var c = 0; sb.Length < 1_000_000; c++)
            sb.Append($"<cluster manufacturerCode=\"0xFFF1\"><name>C_{c % 2}</name><code>{0xFC00 + (c % 900)}</code>"
                + "<attribute code=\"0\" type=\"S255\">T</attribute></cluster>");
        sb.Append("</configurator>");

        BoundedParse(sb.ToString()).Clusters.Should().HaveCount(2);

        _issues.Should().Contain(i => i.Level == VendorPackIssueLevel.ZapFile && i.Message.Contains("64 clusters"));
    }

    [Fact]
    public void A_megabyte_of_clusters_each_over_the_per_cluster_struct_cap_stays_within_budget()
    {
        var sb = new StringBuilder("<configurator>");
        for (var n = 0; n < 300; n++) sb.Append($"<struct name=\"S{n}\"><item name=\"x\" type=\"int8u\"/></struct>");
        for (var c = 0; sb.Length < 1_000_000; c++)
        {
            sb.Append($"<cluster manufacturerCode=\"0xFFF1\"><name>C{c}</name><code>{0xFC00 + (c % 900)}</code>");
            for (var a = 0; a < 300; a++) sb.Append($"<attribute code=\"{a}\" type=\"S{a}\">A{a}</attribute>");
            sb.Append("</cluster>");
        }
        sb.Append("</configurator>");

        BoundedParse(sb.ToString()).Clusters.Should().BeEmpty();

        _issues.Should().Contain(i => i.Level == VendorPackIssueLevel.ZapFile && i.Message.Contains("64 clusters"));
    }

    [Theory]
    [InlineData(64)]
    [InlineData(200)]
    public void The_smallest_file_that_buys_every_read_cluster_a_full_closure_stays_within_budget(int count)
    {
        var sb = new StringBuilder("<configurator>").Append(Chain(256));
        for (var c = 0; c < count; c++)
            sb.Append("<cluster><name>C</name><code>0xFFF1FC00</code><attribute code=\"0\" type=\"S255\">T</attribute></cluster>");
        sb.Append("</configurator>");

        BoundedParse(sb.ToString()).Clusters.Should().ContainSingle();
    }

    [Fact]
    public void A_small_file_of_refused_struct_declarations_stays_within_budget()
    {
        var sb = new StringBuilder("<configurator>");
        for (var n = 0; n < 5_000; n++) sb.Append("<struct name=\"bool\"/>");
        for (var n = 0; n < 1_024; n++) sb.Append($"<struct name=\"S{n}\"><item name=\"x\" type=\"int8u\"/></struct>");
        sb.Append("<cluster manufacturerCode=\"0xFFF1\"><name>A</name><code>0xFC00</code></cluster></configurator>");

        BoundedParse(sb.ToString());

        _issues.Should().Contain(i => i.Level == VendorPackIssueLevel.ZapFile && i.Message.Contains("1024 structs"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(SizeCap)]
    public void A_fan_out_of_leaf_closures_over_a_deep_spine_stays_within_budget(int padTo)
    {
        var xml = Pad(FanOutOverASpine(255, 765), padTo);

        BoundedParse(xml).Clusters.Should().BeEmpty();

        _issues.Should().HaveCount(4).And.OnlyContain(i => i.Level == VendorPackIssueLevel.Cluster);
        _issues.Should().Contain(i => i.Message.Contains("struct references this parser follows"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(SizeCap)]
    public void Closures_that_overflow_as_they_are_built_stay_within_budget(int padTo)
    {
        var xml = Pad(FanOutOverASpine(256, 764), padTo);

        BoundedParse(xml).Clusters.Should().BeEmpty();

        _issues.Should().HaveCount(4).And.OnlyContain(i => i.Level == VendorPackIssueLevel.Cluster);
    }

    [Fact]
    public void Independent_chains_as_deep_as_a_cluster_may_carry_stay_within_budget()
    {
        var sb = new StringBuilder("<configurator>");
        for (var k = 0; k < 4; k++)
        {
            sb.Append($"<struct name=\"S{k}_0\"><item name=\"x\" type=\"int8u\"/></struct>");
            for (var n = 1; n < 256; n++)
                sb.Append($"<struct name=\"S{k}_{n}\"><item name=\"x\" type=\"S{k}_{n - 1}\"/></struct>");
        }
        for (var c = 0; c < 64; c++)
            sb.Append($"<cluster manufacturerCode=\"0xFFF1\"><name>C{c}</name><code>{0xFC00 + c}</code>"
                + $"<attribute code=\"0\" type=\"S{c % 4}_255\">T</attribute></cluster>");
        sb.Append("</configurator>");

        var clusters = BoundedParse(sb.ToString()).Clusters;

        clusters.Should().HaveCount(16).And.OnlyContain(c => c.Structs.Count == 256);
        _issues.Should().HaveCount(48).And.OnlyContain(i => i.Level == VendorPackIssueLevel.Cluster);
    }

    private static string Chain(int depth)
    {
        var sb = new StringBuilder("<struct name=\"S0\"><item name=\"x\" type=\"int8u\"/></struct>");
        for (var n = 1; n < depth; n++) sb.Append($"<struct name=\"S{n}\"><item name=\"x\" type=\"S{n - 1}\"/></struct>");
        return sb.ToString();
    }

    private static string FanOutOverASpine(int spine, int leaves)
    {
        var sb = new StringBuilder("<configurator>").Append(Chain(spine));
        for (var l = 0; l < leaves; l++)
            sb.Append($"<struct name=\"L{l}\"><item name=\"x\" type=\"S{spine - 1}\"/></struct>");
        for (var f = 0; f * 224 < leaves; f++)
        {
            sb.Append($"<struct name=\"F{f}\">");
            for (var i = 0; i < 224 && (f * 224) + i < leaves; i++)
                sb.Append($"<item name=\"f{i}\" type=\"L{(f * 224) + i}\"/>");
            sb.Append($"</struct><cluster manufacturerCode=\"0xFFF1\"><name>C{f}</name><code>{0xFC00 + f}</code>"
                + $"<attribute code=\"0\" type=\"F{f}\">T</attribute></cluster>");
        }
        return sb.Append("</configurator>").ToString();
    }

    private static string Pad(string xml, int padTo)
    {
        if (padTo == 0) return xml;
        var sb = new StringBuilder(xml[..^"</configurator>".Length]);
        while (sb.Length < padTo - 1100) sb.Append("<!--").Append('p', 1000).Append("-->");
        return sb.Append("</configurator>").ToString();
    }

    [Fact]
    public void A_megabyte_of_broken_attributes_stays_within_budget_under_the_issue_cap()
    {
        var sb = new StringBuilder("<configurator><cluster manufacturerCode=\"0xFFF1\"><name>A</name><code>0xFC00</code>");
        while (sb.Length < 1_000_000) sb.Append("<attribute type=\"zz\"/>");
        sb.Append("</cluster></configurator>");

        BoundedParse(sb.ToString());

        _issues.Should().HaveCount(101);
    }
}
