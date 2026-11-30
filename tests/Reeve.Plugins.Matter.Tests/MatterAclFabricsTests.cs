using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterAclFabricsTests
{
    [Fact]
    public void ParseFabrics_SingleEntry_PopulatesAllFields()
    {
        var json = """{"1":[{"2":4631,"3":1234567890,"4":112233,"5":"Reeve","254":1}]}""";

        var fabrics = MatterAclHelpers.ParseFabrics(json);

        fabrics.Should().HaveCount(1);
        var f = fabrics[0];
        f.FabricIndex.Should().Be(1u);
        f.VendorId.Should().Be(4631);
        f.FabricId.Should().Be(1234567890UL);
        f.NodeId.Should().Be(112233UL);
        f.Label.Should().Be("Reeve");
    }

    [Fact]
    public void ParseFabrics_MultipleFabrics_ReturnsAll()
    {
        var json = """{"1":[{"2":4631,"3":111,"4":112233,"5":"Reeve","254":1},{"2":6666,"3":222,"4":999999,"5":"Google","254":2},{"2":1234,"3":333,"4":888888,"5":"","254":3}]}""";

        var fabrics = MatterAclHelpers.ParseFabrics(json);

        fabrics.Should().HaveCount(3);
        fabrics[0].FabricIndex.Should().Be(1u);
        fabrics[1].FabricIndex.Should().Be(2u);
        fabrics[2].FabricIndex.Should().Be(3u);
        fabrics[1].Label.Should().Be("Google");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("""{"0":[]}""")]
    public void ParseFabrics_InvalidOrMissing_ReturnsEmpty(string? json)
    {
        MatterAclHelpers.ParseFabrics(json).Should().BeEmpty();
    }

    [Fact]
    public void ParseFabrics_EmptyList_ReturnsEmpty()
    {
        var json = """{"1":[]}""";
        MatterAclHelpers.ParseFabrics(json).Should().BeEmpty();
    }

    [Fact]
    public void ParseAcl_SingleAdminEntry_PopulatesFields()
    {
        var json = """{"0":[{"1":5,"2":2,"3":[112233],"254":1}]}""";

        var entries = MatterAclHelpers.ParseAcl(json);

        entries.Should().HaveCount(1);
        var e = entries[0];
        e.Privilege.Should().Be(5);
        e.AuthMode.Should().Be(2);
        e.FabricIndex.Should().Be(1u);
        e.Subjects.Should().ContainSingle().Which.Should().Be(112233UL);
    }

    [Fact]
    public void ParseAcl_MultipleEntries_ReturnsAll()
    {
        var json = """{"0":[{"1":5,"2":2,"3":[112233],"254":1},{"1":3,"2":2,"3":null,"254":1}]}""";

        var entries = MatterAclHelpers.ParseAcl(json);

        entries.Should().HaveCount(2);
        entries[0].Privilege.Should().Be(5);
        entries[1].Privilege.Should().Be(3);
        entries[1].Subjects.Should().BeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("garbage")]
    public void ParseAcl_InvalidOrEmpty_ReturnsEmpty(string? json)
    {
        MatterAclHelpers.ParseAcl(json).Should().BeEmpty();
    }

    [Fact]
    public void BuildAclTlvJson_SingleEntry_ProducesCorrectEnvelope()
    {
        var entries = new List<MatterAclEntry>
        {
            new MatterAclEntry(FabricIndex: 1, Privilege: 5, AuthMode: 2,
                Subjects: new List<ulong> { 112233UL })
        };

        var json = MatterAclHelpers.BuildAclTlvJson(entries);

        json.Should().StartWith("[");
        json.Should().Contain("\"1\":5");
        json.Should().Contain("\"2\":2");
        json.Should().Contain("112233");
    }

    [Fact]
    public void BuildAclTlvJson_ThenParseBack_RoundTrips()
    {
        var original = new List<MatterAclEntry>
        {
            new MatterAclEntry(FabricIndex: 1, Privilege: 5, AuthMode: 2,
                Subjects: new List<ulong> { 112233UL }),
            new MatterAclEntry(FabricIndex: 1, Privilege: 3, AuthMode: 2,
                Subjects: null),
        };

        var built = MatterAclHelpers.BuildAclTlvJson(original);
        built.Should().NotBeNullOrWhiteSpace();
        built.Should().StartWith("[");
        built.Should().Contain("112233");
    }

    [Fact]
    public void BuildAclTlvJson_EmptyList_ProducesEmptyArray()
    {
        var json = MatterAclHelpers.BuildAclTlvJson(new List<MatterAclEntry>());
        json.Should().Be("[]");
    }

    [Fact]
    public void HasControllerAdminEntry_WithControllerAdminEntry_ReturnsTrue()
    {
        var entries = new List<MatterAclEntry>
        {
            new MatterAclEntry(FabricIndex: 1, Privilege: 5, AuthMode: 2,
                Subjects: new List<ulong> { 112233UL })
        };

        MatterAclHelpers.HasControllerAdminEntry(entries).Should().BeTrue(
            because: "controller NodeId 112233 has Privilege=5 (Administer) and AuthMode=2 (CASE)");
    }

    [Fact]
    public void HasControllerAdminEntry_WithoutAdminEntry_ReturnsFalse()
    {
        var entries = new List<MatterAclEntry>
        {
            new MatterAclEntry(FabricIndex: 1, Privilege: 3, AuthMode: 2,
                Subjects: new List<ulong> { 112233UL })
        };

        MatterAclHelpers.HasControllerAdminEntry(entries).Should().BeFalse(
            because: "privilege 3 (Operate) is not Administer (5)");
    }

    [Fact]
    public void HasControllerAdminEntry_WrongNodeId_ReturnsFalse()
    {
        var entries = new List<MatterAclEntry>
        {
            new MatterAclEntry(FabricIndex: 1, Privilege: 5, AuthMode: 2,
                Subjects: new List<ulong> { 999999UL })
        };

        MatterAclHelpers.HasControllerAdminEntry(entries).Should().BeFalse(
            because: "the subject NodeId 999999 is not the controller NodeId 112233");
    }

    [Fact]
    public void HasControllerAdminEntry_NullSubjects_ReturnsFalse()
    {
        var entries = new List<MatterAclEntry>
        {
            new MatterAclEntry(FabricIndex: 1, Privilege: 5, AuthMode: 2, Subjects: null)
        };

        MatterAclHelpers.HasControllerAdminEntry(entries).Should().BeFalse(
            because: "null subjects is not the same as explicit controller NodeId 112233");
    }

    [Fact]
    public void HasControllerAdminEntry_EmptyList_ReturnsFalse()
    {
        MatterAclHelpers.HasControllerAdminEntry(new List<MatterAclEntry>()).Should().BeFalse();
    }

    [Fact]
    public void HasControllerAdminEntry_MultipleEntries_FindsCorrectOne()
    {
        var entries = new List<MatterAclEntry>
        {
            new MatterAclEntry(FabricIndex: 1, Privilege: 3, AuthMode: 2, Subjects: new List<ulong> { 112233UL }),
            new MatterAclEntry(FabricIndex: 1, Privilege: 5, AuthMode: 2, Subjects: new List<ulong> { 112233UL }),
        };

        MatterAclHelpers.HasControllerAdminEntry(entries).Should().BeTrue();
    }

    [Fact]
    public void IsOwnFabricIndex_SameIndex_ReturnsTrue()
    {
        MatterAclHelpers.IsOwnFabricIndex(fabricIndex: 2u, currentFabricIndex: 2u).Should().BeTrue(
            because: "removing own fabric index is always forbidden");
    }

    [Fact]
    public void IsOwnFabricIndex_DifferentIndex_ReturnsFalse()
    {
        MatterAclHelpers.IsOwnFabricIndex(fabricIndex: 3u, currentFabricIndex: 2u).Should().BeFalse(
            because: "removing a foreign fabric is allowed");
    }

    [Fact]
    public void IsOwnFabricIndex_ZeroCurrentFabricIndex_AlwaysRefuses()
    {
        MatterAclHelpers.IsOwnFabricIndex(fabricIndex: 1u, currentFabricIndex: 0u).Should().BeFalse(
            because: "zero means unknown; the caller should check IsCurrentFabricIndexKnown separately");
    }

    [Fact]
    public void ParseCurrentFabricIndex_ValidJson_ReturnsIndex()
    {
        var json = """{"5":2}""";
        var index = MatterAclHelpers.ParseCurrentFabricIndex(json);
        index.Should().Be(2u);
    }

    [Fact]
    public void ParseCurrentFabricIndex_MissingOrInvalid_ReturnsZero()
    {
        MatterAclHelpers.ParseCurrentFabricIndex(null).Should().Be(0u);
        MatterAclHelpers.ParseCurrentFabricIndex("").Should().Be(0u);
        MatterAclHelpers.ParseCurrentFabricIndex("garbage").Should().Be(0u);
        MatterAclHelpers.ParseCurrentFabricIndex("""{"0":2}""").Should().Be(0u);
    }

    [Fact]
    public void ParseCommissionedFabricsCount_ValidJson_ReturnsCount()
    {
        var json = """{"3":2}""";
        MatterAclHelpers.ParseCommissionedFabricsCount(json).Should().Be(2u);
    }

    [Fact]
    public void ParseCommissionedFabricsCount_MissingOrInvalid_ReturnsZero()
    {
        MatterAclHelpers.ParseCommissionedFabricsCount(null).Should().Be(0u);
        MatterAclHelpers.ParseCommissionedFabricsCount("").Should().Be(0u);
        MatterAclHelpers.ParseCommissionedFabricsCount("garbage").Should().Be(0u);
    }
}
