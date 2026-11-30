using System.Text;
using AwesomeAssertions;
using Reeve.Matter.Protocol;
using Reeve.Plugins.Matter.VendorPacks;
using Xunit;

namespace Reeve.Plugins.Matter.Tests.VendorPacks;

public sealed class ZapParserTests
{
    private readonly List<VendorPackIssue> _issues = [];

    private ZapDocument Parse(string xml, string file = "acme-effects.xml") =>
        ZapParser.Parse("acme", file, xml, _issues);

    [Fact]
    public void A_short_code_combines_with_the_manufacturer_code_into_full_meis()
    {
        var cluster = Parse(AcmePack.EffectsXml).Clusters.Should().ContainSingle().Subject;

        cluster.Id.Should().Be(AcmePack.EffectsCluster);
        cluster.ManufacturerCode.Should().Be(AcmePack.VendorId);
        cluster.Attributes.Should().ContainSingle(a => a.Id == AcmePack.ActiveEffect && a.Name == "ActiveEffect"
            && a.Type == new VendorSchemaType("uint32"));
        var start = cluster.Commands.Single(c => c.Name == "StartEffect");
        start.Id.Should().Be(AcmePack.StartEffect);
        start.Direction.Should().Be(VendorSchemaDirections.Request);
        start.Response.Should().BeNull();
        start.Fields.Should().Equal(
            new VendorSchemaField(0, "Effect", new VendorSchemaType("uint32"), false, false),
            new VendorSchemaField(1, "Transition", new VendorSchemaType("uint16"), true, false));
        _issues.Should().BeEmpty();
    }

    [Fact]
    public void A_code_written_as_a_full_mei_is_taken_as_is()
    {
        var xml = """
            <configurator><cluster><name>Full</name><code>0xFFF1FC20</code>
              <attribute side="server" code="0xFFF10005" type="int8u">Level</attribute>
            </cluster></configurator>
            """;

        var cluster = Parse(xml).Clusters.Single();

        cluster.Id.Should().Be(0xFFF1FC20);
        cluster.Attributes.Single().Id.Should().Be(0xFFF10005);
    }

    [Fact]
    public void A_struct_travels_with_the_cluster_that_uses_it()
    {
        var cluster = Parse(AcmePack.EffectsXml).Clusters.Single();

        cluster.Commands.Single(c => c.Name == "SetSegments").Fields.Single().Type
            .Should().Be(new VendorSchemaType("list", "AcmeEffectConfig"));
        cluster.Structs.Should().ContainSingle(s => s.Name == "AcmeEffectConfig")
            .Which.Fields.Should().Contain(f => f.Name == "Colors" && f.Type == new VendorSchemaType("list", "uint32"));
    }

    [Fact]
    public void Malformed_xml_drops_the_file_with_one_issue()
    {
        Parse("<configurator><cluster>").Clusters.Should().BeEmpty();

        _issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.ZapFile && i.Locator == "acme-effects.xml");
    }

    [Fact]
    public void A_document_type_definition_is_refused()
    {
        var xml = """<?xml version="1.0"?><!DOCTYPE x [<!ENTITY e SYSTEM "file:///etc/passwd">]><configurator>&e;</configurator>""";

        Parse(xml).Clusters.Should().BeEmpty();
        _issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.ZapFile);
    }

    [Fact]
    public void A_cluster_without_a_code_drops_alone()
    {
        var xml = AcmePack.EffectsXml.Replace("</configurator>",
            "<cluster manufacturerCode=\"0xFFF1\"><name>NoCode</name></cluster></configurator>");

        Parse(xml).Clusters.Should().ContainSingle(c => c.Name == "AcmeEffects");
        _issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.Cluster && i.Locator.EndsWith("NoCode"));
    }

    [Fact]
    public void A_standard_cluster_id_is_not_a_vendor_cluster()
    {
        var xml = """<configurator><cluster manufacturerCode="0xFFF1"><name>OnOffish</name><code>0x0006</code></cluster></configurator>""";

        Parse(xml).Clusters.Should().BeEmpty();
        _issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.Cluster);
    }

    [Theory]
    [InlineData("<code>0xFFF10006</code>")]
    [InlineData("<code>0xFFF1FFFF</code>")]
    [InlineData("<code>0x0000FC00</code>")]
    public void A_cluster_id_outside_the_manufacturer_range_drops_that_cluster_only(string code)
    {
        var xml = AcmePack.EffectsXml.Replace("</configurator>",
            $"<cluster><name>Outside</name>{code}</cluster></configurator>");

        Parse(xml).Clusters.Should().ContainSingle(c => c.Name == "AcmeEffects");
        _issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.Cluster
            && i.Locator == "acme-effects.xml › Outside");
    }

    [Fact]
    public void A_cluster_defined_twice_in_a_file_keeps_the_first()
    {
        var xml = AcmePack.EffectsXml.Replace("</configurator>",
            "<cluster manufacturerCode=\"0xFFF1\"><name>Again</name><code>0xFC10</code></cluster></configurator>");

        Parse(xml).Clusters.Should().ContainSingle(c => c.Name == "AcmeEffects");
        _issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.Cluster
            && i.Locator == "acme-effects.xml › Again");
    }

    [Theory]
    [InlineData("name=\"SetSpeed\"", "name=\"SetSpeed&#10;\"")]
    [InlineData("<arg name=\"Speed\"", "<arg name=\"Speed&#10;\"")]
    public void A_name_with_a_trailing_newline_is_not_an_identifier(string original, string withNewline)
    {
        var cluster = Parse(AcmePack.EffectsXml.Replace(original, withNewline)).Clusters.Single();

        cluster.Commands.Select(c => c.Name).Should().BeEquivalentTo("StartEffect", "SetSegments", "StopEffect", "SetMusic");
        _issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.Element);
    }

    [Theory]
    [InlineData("<cluster manufacturerCode=\"0xFFF5\"><name>C</name><code>0xFC00</code></cluster>")]
    [InlineData("<cluster manufacturerCode=\"0xFFFE\"><name>C</name><code>0xFC00</code></cluster>")]
    [InlineData("<cluster manufacturerCode=\"0x0000\"><name>C</name><code>0xFC00</code></cluster>")]
    [InlineData("<cluster><name>C</name><code>0xFFF5FC00</code></cluster>")]
    [InlineData("<cluster><name>C</name><code>0xFFFFFC00</code></cluster>")]
    public void A_vendor_prefix_no_runtime_path_can_use_drops_that_cluster(string cluster)
    {
        Parse($"<configurator>{cluster}</configurator>").Clusters.Should().BeEmpty();

        _issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.Cluster && i.Locator == "acme-effects.xml › C");
    }

    [Theory]
    [InlineData(0xFFF1)]
    [InlineData(0xFFF4)]
    [InlineData(0x1312)]
    public void A_vendor_prefix_matter_js_accepts_is_kept(int vendor)
    {
        var xml = $"<configurator><cluster manufacturerCode=\"0x{vendor:X4}\"><name>C</name><code>0xFC00</code>"
            + "<attribute side=\"server\" code=\"0x0001\" type=\"int8u\">Level</attribute></cluster></configurator>";

        Parse(xml).Clusters.Single().Id.Should().Be(((uint)vendor << 16) | 0xFC00);

        _issues.Should().BeEmpty();
    }

    [Theory]
    [InlineData("", "<attribute side=\"server\" code=\"0x0000\" type=\"int8u\" name=\"Foo&#10;\"/>", "N › Foo\\u000A")]
    [InlineData("", "<command source=\"client\" code=\"0x00\" name=\"Foo&#10;\"/>", "N › Foo\\u000A")]
    [InlineData("", "<command source=\"client\" code=\"0x00\" name=\"Go\"><arg name=\"Foo&#10;\" type=\"int8u\"/></command>", "N › Go")]
    [InlineData("<struct name=\"Foo&#10;\"><item name=\"V\" type=\"int8u\"/></struct>", "", "struct Foo\\u000A")]
    [InlineData("<struct name=\"S\"><item name=\"Foo&#10;\" type=\"int8u\"/></struct>", "", "struct S")]
    public void A_name_ending_in_a_newline_is_refused_where_it_stands(string structs, string element, string locator)
    {
        var xml = $"<configurator>{structs}<cluster manufacturerCode=\"0xFFF1\"><name>N</name><code>0xFC00</code>{element}"
            + "<attribute side=\"server\" code=\"0x0001\" type=\"int8u\">Keep</attribute></cluster></configurator>";

        var cluster = Parse(xml).Clusters.Single();

        cluster.Attributes.Select(a => a.Name).Should().Equal("Keep");
        cluster.Commands.Should().BeEmpty();
        cluster.Structs.Should().BeEmpty();
        _issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.Element
            && i.Locator == $"acme-effects.xml › {locator}");
    }

    [Fact]
    public void An_unknown_type_drops_that_command_and_keeps_its_siblings()
    {
        var xml = AcmePack.EffectsXml.Replace("<arg name=\"Speed\" type=\"int8u\"/>", "<arg name=\"Speed\" type=\"int40u\"/>");

        var cluster = Parse(xml).Clusters.Single();

        cluster.Commands.Select(c => c.Name).Should().BeEquivalentTo("StartEffect", "SetSegments", "StopEffect", "SetMusic");
        _issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.Element
            && i.Locator == "acme-effects.xml › AcmeEffects › SetSpeed");
    }

    [Fact]
    public void A_broken_struct_takes_down_only_what_uses_it()
    {
        var xml = AcmePack.EffectsXml.Replace("entryType=\"int32u\"", "entryType=\"nope\"");

        var cluster = Parse(xml).Clusters.Single();

        cluster.Commands.Select(c => c.Name).Should().BeEquivalentTo("StartEffect", "SetSpeed", "StopEffect", "SetMusic");
        _issues.Should().HaveCount(2, "one for the struct, one for the command that needed it");
    }

    [Fact]
    public void An_id_repeated_within_one_direction_drops_the_repeat_and_keeps_the_first()
    {
        var xml = """
            <configurator><cluster manufacturerCode="0xFFF1"><name>Dup</name><code>0xFC40</code>
              <attribute side="server" code="0x0001" type="int8u">First</attribute>
              <attribute side="server" code="0x0001" type="int8u">Second</attribute>
              <command source="client" code="0x00" name="Go"/>
              <command source="client" code="0x00" name="GoAgain"/>
              <command source="server" code="0x00" name="Went"/>
            </cluster></configurator>
            """;

        var cluster = Parse(xml).Clusters.Single();

        cluster.Attributes.Select(a => a.Name).Should().Equal("First");
        cluster.Commands.Select(c => c.Name).Should().BeEquivalentTo(["Go", "Went"], "a response may share a request's id");
        _issues.Select(i => (i.Level, i.Locator)).Should().BeEquivalentTo(new[]
        {
            (VendorPackIssueLevel.Element, "acme-effects.xml › Dup › Second"),
            (VendorPackIssueLevel.Element, "acme-effects.xml › Dup › GoAgain"),
        });
    }

    [Fact]
    public void A_response_written_before_its_request_keeps_both_and_the_document_order()
    {
        var xml = """
            <configurator><cluster manufacturerCode="0xFFF1"><name>Q</name><code>0xFC30</code>
              <command source="server" code="0x01" name="SetSpeedResponse"><arg name="Ok" type="boolean"/></command>
              <command source="client" code="0x01" name="SetSpeed" response="SetSpeedResponse">
                <arg name="Speed" type="int8u"/></command>
            </cluster></configurator>
            """;

        var cluster = Parse(xml).Clusters.Single();

        cluster.Commands.Select(c => (c.Id, c.Name, c.Direction)).Should().Equal(
            (0xFFF10001u, "SetSpeedResponse", VendorSchemaDirections.Response),
            (0xFFF10001u, "SetSpeed", VendorSchemaDirections.Request));
        _issues.Should().BeEmpty();
    }

    [Fact]
    public void A_server_command_is_a_response_and_a_request_may_name_it()
    {
        var xml = """
            <configurator><cluster manufacturerCode="0xFFF1"><name>Q</name><code>0xFC30</code>
              <command source="client" code="0x00" name="Ask" response="Answer"/>
              <command source="server" code="0x00" name="Answer"><arg name="Value" type="int8u"/></command>
              <command source="client" code="0x01" name="Orphan" response="Missing"/>
            </cluster></configurator>
            """;

        var cluster = Parse(xml).Clusters.Single();

        cluster.Commands.Should().Contain(c => c.Name == "Ask" && c.Response == "Answer");
        cluster.Commands.Should().Contain(c => c.Name == "Answer" && c.Direction == VendorSchemaDirections.Response);
        cluster.Commands.Should().NotContain(c => c.Name == "Orphan");
    }

    [Fact]
    public void A_response_that_names_a_request_drops_the_command_that_named_it()
    {
        var xml = """
            <configurator><cluster manufacturerCode="0xFFF1"><name>Q</name><code>0xFC30</code>
              <command source="client" code="0x00" name="Ask" response="Other"/>
              <command source="client" code="0x01" name="Other"/>
            </cluster></configurator>
            """;

        var cluster = Parse(xml).Clusters.Single();

        cluster.Commands.Select(c => c.Name).Should().Equal("Other");
        _issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.Element
            && i.Locator == "acme-effects.xml › Q › Ask");
    }

    [Fact]
    public void A_struct_declared_twice_keeps_the_first_declaration()
    {
        var xml = AcmePack.EffectsXml.Replace("<cluster manufacturerCode",
            "<struct name=\"AcmeEffectConfig\"><item fieldId=\"0\" name=\"Other\" type=\"int16u\"/></struct><cluster manufacturerCode");

        var cluster = Parse(xml).Clusters.Single();

        cluster.Structs.Should().ContainSingle().Which.Fields.Select(f => f.Name).Should().Equal("Mode", "Colors");
        _issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.Element
            && i.Locator == "acme-effects.xml › struct AcmeEffectConfig");
    }

    [Theory]
    [InlineData("uint8")]
    [InlineData("list")]
    [InlineData("Int8u")]
    [InlineData("array")]
    public void A_struct_named_like_a_base_type_is_refused_and_its_siblings_stay(string name)
    {
        var cluster = Parse(WithStructArgument(name)).Clusters.Single();

        cluster.Commands.Select(c => c.Name).Should().Contain(["StartEffect", "SetSpeed", "SetSegments"]);
        cluster.Structs.Should().NotContain(s => s.Name == name);
        _issues.Should().Contain(i => i.Level == VendorPackIssueLevel.Element
            && i.Locator == $"acme-effects.xml › struct {name}");
    }

    [Theory]
    [InlineData("constructor")]
    [InlineData("toString")]
    public void A_struct_named_like_an_Object_prototype_member_is_kept(string name)
    {
        Parse(WithStructArgument(name)).Clusters.Single().Structs.Should().Contain(s => s.Name == name);
        _issues.Should().BeEmpty();
    }

    [Fact]
    public void Every_type_name_the_adapter_reserves_is_refused_as_a_struct_name()
    {
        var reserved = WireFixtures.Strings("vendor-types", "reservedTypeNames");
        reserved.Should().HaveCountGreaterThan(40, "the adapter's set was read");

        foreach (var name in reserved)
        {
            _issues.Clear();
            Parse(WithStructArgument(name)).Clusters.Single().Structs.Should().NotContain(s => s.Name == name, name);
            _issues.Should().Contain(i => i.Locator.Replace("\\", "") == $"acme-effects.xml › struct {name}", name);
        }
    }

    [Fact]
    public void A_struct_reference_cycle_drops_the_structs_on_it_and_what_depends_on_them()
    {
        var xml = """
            <configurator>
              <struct name="Ping"><item fieldId="0" name="Next" type="Pong"/></struct>
              <struct name="Pong"><item fieldId="0" name="Back" type="array" entryType="Ping"/></struct>
              <struct name="Self"><item fieldId="0" name="Me" type="Self" array="true"/></struct>
              <struct name="Holder"><item fieldId="0" name="Inner" type="Ping"/></struct>
              <struct name="Plain"><item fieldId="0" name="Value" type="int8u"/></struct>
              <cluster manufacturerCode="0xFFF1"><name>Loop</name><code>0xFC50</code>
                <command source="client" code="0x00" name="UsesHolder"><arg name="H" type="Holder"/></command>
                <command source="client" code="0x01" name="UsesPlain"><arg name="P" type="Plain"/></command>
              </cluster>
            </configurator>
            """;

        var cluster = Parse(xml).Clusters.Single();

        cluster.Commands.Select(c => c.Name).Should().Equal("UsesPlain");
        cluster.Structs.Select(s => s.Name).Should().Equal("Plain");
        _issues.Select(i => i.Locator).Should().BeEquivalentTo(
            "acme-effects.xml › struct Ping", "acme-effects.xml › struct Pong", "acme-effects.xml › struct Self",
            "acme-effects.xml › struct Holder", "acme-effects.xml › Loop › UsesHolder");
        _issues.Should().NotBeEmpty().And.OnlyContain(i => i.Level == VendorPackIssueLevel.Element);
    }

    [Theory]
    [InlineData("uint40")]
    [InlineData("int24")]
    [InlineData("int56")]
    [InlineData("map64")]
    [InlineData("struct")]
    [InlineData("temperature")]
    [InlineData("ThreeLevelAutoEnum")]
    public void A_struct_named_like_a_matter_js_seed_type_is_refused(string name)
    {
        var cluster = Parse(WithStructArgument(name)).Clusters.Single();

        cluster.Structs.Should().NotContain(s => s.Name == name);
        cluster.Commands.Should().NotContain(c => c.Name == "UsesReserved");
        _issues.Should().Contain(i => i.Locator == $"acme-effects.xml › struct {name}");
    }

    [Theory]
    [InlineData("any")]
    [InlineData("duration")]
    [InlineData("date")]
    [InlineData("tod")]
    [InlineData("enum32")]
    [InlineData("float")]
    [InlineData("ViewportStruct")]
    public void A_struct_named_like_a_type_matter_js_resolves_later_is_kept(string name)
    {
        var cluster = Parse(WithStructArgument(name)).Clusters.Single();

        cluster.Structs.Should().Contain(s => s.Name == name);
        cluster.Commands.Should().Contain(c => c.Name == "UsesReserved");
        _issues.Should().BeEmpty();
    }

    [Fact]
    public void An_entry_type_on_a_non_array_field_is_no_reference()
    {
        var xml = """
            <configurator>
              <struct name="S"><item fieldId="0" name="V" type="int8u" entryType="S"/></struct>
              <cluster manufacturerCode="0xFFF1"><name>A</name><code>0xFC00</code>
                <command source="client" code="0x00" name="Go"><arg name="S" type="S"/></command>
              </cluster>
            </configurator>
            """;

        var cluster = Parse(xml).Clusters.Single();

        cluster.Commands.Select(c => c.Name).Should().Equal("Go");
        cluster.Structs.Select(s => s.Name).Should().Equal("S");
        _issues.Should().BeEmpty();
    }

    [Fact]
    public void Names_that_meet_under_camel_case_keep_the_first_and_drop_the_later_one()
    {
        var xml = """
            <configurator>
              <struct name="S"><item fieldId="0" name="Mode" type="int8u"/><item fieldId="1" name="mode" type="int8u"/></struct>
              <cluster manufacturerCode="0xFFF1"><name>A</name><code>0xFC00</code>
                <attribute side="server" code="0x0000" type="int8u">Level</attribute>
                <attribute side="server" code="0x0001" type="int8u">level</attribute>
                <attribute side="server" code="0x0002" type="int8u">Foo_Bar</attribute>
                <attribute side="server" code="0x0003" type="int8u">FooBar</attribute>
                <command source="client" code="0x00" name="Go"/>
                <command source="client" code="0x01" name="go"/>
                <command source="client" code="0x02" name="UsesS"><arg name="S" type="S"/></command>
              </cluster>
              <cluster manufacturerCode="0xFFF1"><name>a</name><code>0xFC01</code></cluster>
            </configurator>
            """;

        var cluster = Parse(xml).Clusters.Should().ContainSingle().Subject;

        cluster.Attributes.Select(a => a.Name).Should().Equal("Level", "Foo_Bar");
        cluster.Commands.Select(c => c.Name).Should().Equal("Go");
        _issues.Select(i => i.Locator).Should().BeEquivalentTo(
            "acme-effects.xml › struct S", "acme-effects.xml › A › level", "acme-effects.xml › A › FooBar",
            "acme-effects.xml › A › go", "acme-effects.xml › A › UsesS", "acme-effects.xml › a");
    }

    [Fact]
    public void A_hostile_name_reaches_the_locator_escaped_and_truncated()
    {
        var xml = "<configurator><cluster manufacturerCode=\"0xFFF1\"><name>A</name><code>0xFC00</code>"
            + $"<attribute code=\"0\" type=\"int8u\">line1&#10;[Error] forged {new string('x', 100_000)}</attribute>"
            + "</cluster></configurator>";

        Parse(xml);

        var issue = _issues.Should().ContainSingle().Subject;
        issue.Locator.Should().StartWith("acme-effects.xml › A › line1\\u000A\\[Error\\] forged xx");
        issue.Locator.Length.Should().BeLessThan(100);
        issue.ToString().Should().NotContainAny("\n", "\r");
    }

    [Fact]
    public void A_hostile_cluster_name_and_type_reach_the_issue_escaped_and_truncated()
    {
        var type = new string('z', 5_000) + "&#13;";
        var xml = $"""
            <configurator>
              <cluster manufacturerCode="0xFFF1"><name>Bad&#10;{new string('n', 5_000)}</name><code>0xFC00</code></cluster>
              <cluster manufacturerCode="0xFFF1"><name>A</name><code>0xFC01</code>
                <attribute code="0" type="{type}">Level</attribute>
              </cluster>
            </configurator>
            """;

        Parse(xml);

        _issues.Should().HaveCount(2);
        _issues.Should().OnlyContain(i => i.Locator.Length < 100 && i.Message.Length < 150);
        _issues.Should().OnlyContain(i => !i.ToString().Contains('\n') && !i.ToString().Contains('\r'));
    }

    [Fact]
    public void A_cluster_name_that_forges_a_line_and_reorders_it_reaches_the_issue_escaped_and_bounded()
    {
        var xml = "<configurator><cluster manufacturerCode=\"0xFFF1\">"
            + $"<name>R&#10;&#x202E;{new string('r', 10_000)}</name><code>0xFC00</code></cluster></configurator>";

        Parse(xml).Clusters.Should().BeEmpty();

        var issue = _issues.Should().ContainSingle().Subject;
        issue.Locator.Should().Be($"acme-effects.xml › R\\u000A\\u202E{new string('r', 51)}…");
        issue.ToString().Should().NotContainAny("\n", "\r", "\u202E", "\u2028", "\u2029");
    }

    [Fact]
    public void Issues_past_the_per_file_cap_fold_into_one_summary()
    {
        var sb = new StringBuilder("<configurator><cluster manufacturerCode=\"0xFFF1\"><name>A</name><code>0xFC00</code>");
        for (var i = 0; i < 500; i++) sb.Append($"<attribute code=\"{i}\" type=\"zz\">A{i}</attribute>");
        sb.Append("</cluster></configurator>");

        Parse(sb.ToString()).Clusters.Single().Attributes.Should().BeEmpty();

        _issues.Should().HaveCount(101);
        _issues[^1].Level.Should().Be(VendorPackIssueLevel.ZapFile);
        _issues[^1].Locator.Should().Be("acme-effects.xml");
        _issues[^1].Message.Should().Contain("400");
    }

    [Theory]
    [InlineData("<configurator/>")]
    [InlineData("<configurator><struct name=\"S\"><item name=\"V\" type=\"int8u\"/></struct></configurator>")]
    [InlineData("<cluster manufacturerCode=\"0xFFF1\"><name>A</name><code>0xFC00</code></cluster>")]
    [InlineData("<configurator><Cluster manufacturerCode=\"0xFFF1\"><name>A</name><code>0xFC00</code></Cluster></configurator>")]
    public void A_file_that_yields_nothing_and_says_nothing_gets_an_issue(string xml)
    {
        Parse(xml).Clusters.Should().BeEmpty();

        _issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.ZapFile && i.Locator == "acme-effects.xml");
    }

    [Fact]
    public void A_leading_byte_order_mark_is_ignored()
    {
        Parse("﻿" + AcmePack.EffectsXml).Clusters.Should().ContainSingle();

        _issues.Should().BeEmpty();
    }

    [Fact]
    public void Nesting_deeper_than_any_zap_file_drops_the_file()
    {
        var xml = "<configurator><cluster manufacturerCode=\"0xFFF1\"><name>A</name><code>0xFC00</code>"
            + "<attribute code=\"0\" type=\"int8u\">Level<description>"
            + string.Concat(Enumerable.Repeat("<d>", 40)) + string.Concat(Enumerable.Repeat("</d>", 40))
            + "</description></attribute></cluster></configurator>";

        Parse(xml).Clusters.Should().BeEmpty();

        _issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.ZapFile && i.Locator == "acme-effects.xml");
    }

    [Fact]
    public void A_status_response_means_no_response_command()
    {
        var xml = """
            <configurator><cluster manufacturerCode="0xFFF1"><name>Q</name><code>0xFC30</code>
              <command source="client" code="0x00" name="Go" response="status"/>
            </cluster></configurator>
            """;

        Parse(xml).Clusters.Single().Commands.Should().ContainSingle(c => c.Name == "Go" && c.Response == null);

        _issues.Should().BeEmpty();
    }

    [Fact]
    public void Source_and_side_are_read_without_regard_to_case_and_an_unknown_value_is_reported()
    {
        var xml = """
            <configurator><cluster manufacturerCode="0xFFF1"><name>S</name><code>0xFC60</code>
              <attribute side="CLIENT" code="0x0000" type="int8u">ClientOnly</attribute>
              <attribute side="Server" code="0x0001" type="int8u">Served</attribute>
              <attribute side="both" code="0x0002" type="int8u">Odd</attribute>
              <command source="SERVER" code="0x00" name="Told"/>
              <command source="Client" code="0x00" name="Ask" response="Told"/>
              <command source="elsewhere" code="0x01" name="Lost"/>
            </cluster></configurator>
            """;

        var cluster = Parse(xml).Clusters.Single();

        cluster.Attributes.Select(a => a.Name).Should().Equal("Served");
        cluster.Commands.Should().Contain(c => c.Name == "Told" && c.Direction == VendorSchemaDirections.Response);
        cluster.Commands.Should().Contain(c => c.Name == "Ask" && c.Direction == VendorSchemaDirections.Request);
        _issues.Select(i => (i.Level, i.Locator)).Should().BeEquivalentTo(new[]
        {
            (VendorPackIssueLevel.Element, "acme-effects.xml › S › Odd"),
            (VendorPackIssueLevel.Element, "acme-effects.xml › S › Lost"),
        });
    }

    [Theory]
    [InlineData("0x12340005")]
    [InlineData("0xF000")]
    [InlineData("0xFFFD")]
    [InlineData("0xFFF1FFFD")]
    [InlineData("0x5000")]
    [InlineData("0xEFFF")]
    [InlineData("0xFFFF")]
    [InlineData("0x 01")]
    [InlineData("1 2")]
    public void An_attribute_code_outside_the_vendor_attribute_range_drops_that_attribute(string code)
    {
        var xml = $"""
            <configurator><cluster manufacturerCode="0xFFF1"><name>C</name><code>0xFC70</code>
              <attribute side="server" code="{code}" type="int8u">Bad</attribute>
              <attribute side="server" code="0x4FFF" type="int8u">Good</attribute>
            </cluster></configurator>
            """;

        Parse(xml).Clusters.Single().Attributes.Select(a => a.Name).Should().Equal("Good");

        _issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.Element
            && i.Locator == "acme-effects.xml › C › Bad");
    }

    [Theory]
    [InlineData("0x12340001")]
    [InlineData("0x0100")]
    [InlineData("0xFFF10100")]
    [InlineData("0x 1")]
    public void A_command_code_outside_the_vendor_command_range_drops_that_command(string code)
    {
        var xml = $"""
            <configurator><cluster manufacturerCode="0xFFF1"><name>C</name><code>0xFC70</code>
              <command source="client" code="{code}" name="Bad"/>
              <command source="client" code="0xFF" name="Good"/>
            </cluster></configurator>
            """;

        Parse(xml).Clusters.Single().Commands.Select(c => c.Name).Should().Equal("Good");

        _issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.Element
            && i.Locator == "acme-effects.xml › C › Bad");
    }

    [Theory]
    [InlineData("<cluster manufacturerCode=\"0xFFF1\"><name>C</name><code>0x FC00</code></cluster>")]
    [InlineData("<cluster manufacturerCode=\"0xFFF2\"><name>C</name><code>0xFFF1FC20</code></cluster>")]
    public void A_cluster_code_with_inner_whitespace_or_a_contradicting_manufacturer_drops_that_cluster(string cluster)
    {
        Parse($"<configurator>{cluster}</configurator>").Clusters.Should().BeEmpty();

        _issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.Cluster && i.Locator == "acme-effects.xml › C");
    }

    [Fact]
    public void Whitespace_around_a_code_is_ignored()
    {
        var xml = "<configurator><cluster manufacturerCode=\" 0xFFF1 \"><name>C</name><code>\n  0xFC00\n</code>"
            + "<attribute side=\"server\" code=\" 0x0001 \" type=\"int8u\">Level</attribute></cluster></configurator>";

        Parse(xml).Clusters.Single().Attributes.Should().ContainSingle(a => a.Id == 0xFFF10001);

        _issues.Should().BeEmpty();
    }

    [Fact]
    public void A_cluster_that_would_carry_too_many_structs_drops_alone()
    {
        var chain = new StringBuilder("<struct name=\"S0\"><item name=\"V\" type=\"int8u\"/></struct>");
        for (var i = 1; i <= 300; i++) chain.Append($"<struct name=\"S{i}\"><item name=\"V\" type=\"S{i - 1}\"/></struct>");
        var xml = AcmePack.EffectsXml.Replace("</configurator>",
            $"{chain}<cluster manufacturerCode=\"0xFFF1\"><name>Big</name><code>0xFC11</code>"
            + "<attribute side=\"server\" code=\"0\" type=\"S300\">Tree</attribute></cluster></configurator>");

        Parse(xml).Clusters.Select(c => c.Name).Should().Equal("AcmeEffects");

        _issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.Cluster
            && i.Locator == "acme-effects.xml › Big");
    }

    [Fact]
    public void Structs_past_the_per_file_cap_are_not_read_and_the_file_says_so()
    {
        var sb = new StringBuilder("<configurator>");
        for (var i = 0; i < 1030; i++) sb.Append($"<struct name=\"S{i}\"><item name=\"V\" type=\"int8u\"/></struct>");
        sb.Append("<cluster manufacturerCode=\"0xFFF1\"><name>C</name><code>0xFC00</code>"
            + "<attribute side=\"server\" code=\"0\" type=\"S1023\">Last</attribute>"
            + "<attribute side=\"server\" code=\"1\" type=\"S1024\">Past</attribute></cluster></configurator>");

        var cluster = Parse(sb.ToString()).Clusters.Single();

        cluster.Attributes.Select(a => a.Name).Should().Equal("Last");
        _issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.ZapFile && i.Locator == "acme-effects.xml")
            .Which.Message.Should().Contain("1024").And.Contain("S1024");
        _issues.Should().ContainSingle(i => i.Locator == "acme-effects.xml › C › Past");
    }

    [Fact]
    public void Clusters_past_the_per_file_cap_drop_and_the_file_names_the_first()
    {
        var sb = new StringBuilder("<configurator>");
        for (var c = 0; c < 70; c++)
            sb.Append($"<cluster manufacturerCode=\"0xFFF1\"><name>C{c}</name><code>{0xFC00 + c}</code></cluster>");
        sb.Append("</configurator>");

        Parse(sb.ToString()).Clusters.Select(c => c.Name).Should().Equal(Enumerable.Range(0, 64).Select(c => $"C{c}"));

        _issues.Should().ContainSingle().Which.Should().Match<VendorPackIssue>(i =>
            i.Level == VendorPackIssueLevel.ZapFile && i.Message.Contains("C64") && i.Message.Contains("6 clusters"));
    }

    [Fact]
    public void Clusters_that_together_carry_too_many_structs_drop_from_the_one_that_crosses_the_cap()
    {
        var sb = new StringBuilder("<configurator><struct name=\"S0\"><item name=\"V\" type=\"int8u\"/></struct>");
        for (var i = 1; i < 256; i++) sb.Append($"<struct name=\"S{i}\"><item name=\"V\" type=\"S{i - 1}\"/></struct>");
        for (var c = 0; c < 19; c++)
        {
            sb.Append($"<cluster manufacturerCode=\"0xFFF1\"><name>C{c}</name><code>{0xFC00 + c}</code>"
                + "<attribute side=\"server\" code=\"0\" type=\"S255\">Tree</attribute></cluster>");
        }
        sb.Append("</configurator>");

        var clusters = Parse(sb.ToString()).Clusters;

        clusters.Should().HaveCount(16).And.OnlyContain(c => c.Structs.Count == 256);
        _issues.Should().ContainSingle().Which.Should().Match<VendorPackIssue>(i =>
            i.Level == VendorPackIssueLevel.ZapFile && i.Message.Contains("C16") && i.Message.Contains("3 clusters")
            && i.Message.Contains("4096"));
    }

    [Theory]
    [InlineData("<name>C</name><code>0xFC00</code>", "the same id and name")]
    [InlineData("<name>C_0</name><code>0xFC00</code>", "the same folded name")]
    [InlineData("<name>C</name><code>0xFC00</code><attribute side=\"server\" code=\"0\" type=\"S300\">T</attribute>",
        "a closure over the per-cluster cap")]
    public void Clusters_the_parser_refuses_still_count_against_the_per_file_cap(string body, string _)
    {
        var sb = new StringBuilder("<configurator><struct name=\"S0\"><item name=\"V\" type=\"int8u\"/></struct>");
        for (var i = 1; i <= 300; i++) sb.Append($"<struct name=\"S{i}\"><item name=\"V\" type=\"S{i - 1}\"/></struct>");
        for (var c = 0; c < 70; c++) sb.Append($"<cluster manufacturerCode=\"0xFFF1\">{body}</cluster>");
        sb.Append("</configurator>");

        Parse(sb.ToString());

        _issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.ZapFile)
            .Which.Message.Should().Contain("more than 64 clusters").And.Contain("6 clusters");
    }

    [Fact]
    public void Struct_declarations_the_parser_refuses_still_count_against_the_per_file_cap()
    {
        var sb = new StringBuilder("<configurator>");
        for (var i = 0; i < 1024; i++) sb.Append("<struct name=\"bool\"/>");
        sb.Append("<struct name=\"Real\"><item name=\"V\" type=\"int8u\"/></struct>");
        sb.Append("<cluster manufacturerCode=\"0xFFF1\"><name>C</name><code>0xFC00</code>"
            + "<attribute side=\"server\" code=\"0\" type=\"Real\">Past</attribute></cluster></configurator>");

        Parse(sb.ToString()).Clusters.Single().Attributes.Should().BeEmpty();

        _issues.Should().ContainSingle(i => i.Message.Contains("more than 1024 structs"))
            .Which.Should().Match<VendorPackIssue>(i =>
                i.Level == VendorPackIssueLevel.ZapFile && i.Message.Contains("Real"));
    }

    [Fact]
    public void The_issue_cap_never_hides_the_cluster_cap()
    {
        var sb = new StringBuilder("<configurator><cluster manufacturerCode=\"0xFFF1\"><name>A</name><code>0xFC00</code>");
        for (var i = 0; i < 120; i++) sb.Append($"<attribute side=\"server\" type=\"zz\">B{i}</attribute>");
        sb.Append("</cluster>");
        for (var c = 1; c <= 70; c++)
            sb.Append($"<cluster manufacturerCode=\"0xFFF1\"><name>C{c}</name><code>{0xFC00 + c}</code></cluster>");
        sb.Append("</configurator>");

        Parse(sb.ToString());

        _issues.Should().Contain(i => i.Level == VendorPackIssueLevel.ZapFile
            && i.Message.Contains("more than 64 clusters"));
        _issues.Should().Contain(i => i.Message.Contains("more issues in this file are not listed"));
    }

    [Theory]
    [InlineData("0xE0")]
    [InlineData("0xFE")]
    [InlineData("0xFF")]
    [InlineData("0x0100")]
    public void A_field_id_matter_js_refuses_or_reads_as_global_drops_the_command(string id)
    {
        var xml = $"""
            <configurator><cluster manufacturerCode="0xFFF1"><name>C</name><code>0xFC70</code>
              <command source="client" code="0x01" name="Bad"><arg fieldId="{id}" name="F" type="int8u"/></command>
              <command source="client" code="0x02" name="Good"><arg fieldId="0xDF" name="F" type="int8u"/></command>
            </cluster></configurator>
            """;

        Parse(xml).Clusters.Single().Commands.Select(c => c.Name).Should().Equal("Good");

        _issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.Element
            && i.Locator == "acme-effects.xml › C › Bad");
    }

    [Fact]
    public void A_file_at_the_character_cap_parses_and_one_character_more_is_refused()
    {
        var head = "<configurator><cluster manufacturerCode=\"0xFFF1\"><name>A</name><code>0xFC00</code></cluster>";
        var atCap = head + new string(' ', (1024 * 1024) - head.Length - "</configurator>".Length) + "</configurator>";
        atCap.Length.Should().Be(1024 * 1024);

        Parse(atCap).Clusters.Should().ContainSingle();
        _issues.Should().BeEmpty();

        Parse(atCap.Insert(head.Length, " ")).Clusters.Should().BeEmpty();
        _issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.ZapFile && i.Locator == "acme-effects.xml")
            .Which.Message.Should().Contain("1 MiB");
    }

    [Fact]
    public void A_cluster_past_the_files_closure_budget_drops_while_one_reusing_a_walked_struct_stays()
    {
        var sb = new StringBuilder("<configurator>");
        for (var k = 0; k < 3; k++)
        {
            sb.Append($"<struct name=\"S{k}_0\"><item name=\"V\" type=\"int8u\"/></struct>");
            for (var n = 1; n < 256; n++)
                sb.Append($"<struct name=\"S{k}_{n}\"><item name=\"V\" type=\"S{k}_{n - 1}\"/></struct>");
            sb.Append($"<cluster manufacturerCode=\"0xFFF1\"><name>C{k}</name><code>{0xFC00 + k}</code>"
                + $"<attribute side=\"server\" code=\"0\" type=\"S{k}_255\">Tree</attribute></cluster>");
        }
        sb.Append("<cluster manufacturerCode=\"0xFFF1\"><name>Again</name><code>0xFC10</code>"
            + "<attribute side=\"server\" code=\"0\" type=\"S0_255\">Tree</attribute></cluster></configurator>");

        var clusters = Parse(sb.ToString()).Clusters;

        clusters.Select(c => c.Name).Should().Equal("C0", "Again");
        var carried = clusters[0].Structs;
        carried.Should().HaveCount(256).And.Equal(clusters[1].Structs);
        var names = carried.Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
        carried.SelectMany(s => s.Fields).Select(f => f.Type.Base)
            .Should().NotBeEmpty().And.OnlyContain(t => t == "uint8" || names.Contains(t));
        _issues.Should().HaveCount(2).And.OnlyContain(i => i.Level == VendorPackIssueLevel.Cluster
            && i.Message.Contains("the file has spent the 33920 struct references this parser follows"));
    }

    private static string WithStructArgument(string name) =>
        AcmePack.EffectsXml
            .Replace("<cluster manufacturerCode",
                $"<struct name=\"{name}\"><item fieldId=\"0\" name=\"X\" type=\"int8u\"/></struct><cluster manufacturerCode")
            .Replace("</cluster>",
                $"<command source=\"client\" code=\"0x7F\" name=\"UsesReserved\"><arg name=\"R\" type=\"{name}\"/></command></cluster>");
}
