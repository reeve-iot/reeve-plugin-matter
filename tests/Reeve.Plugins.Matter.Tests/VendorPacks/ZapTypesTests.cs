using AwesomeAssertions;
using Reeve.Matter.Protocol;
using Reeve.Plugins.Matter.VendorPacks;
using Xunit;

namespace Reeve.Plugins.Matter.Tests.VendorPacks;

public sealed class ZapTypesTests
{
    private static readonly HashSet<string> Structs = new(StringComparer.Ordinal) { "AcmeEffectConfig" };

    [Theory]
    [InlineData("int8u", "uint8")]
    [InlineData("INT16U", "uint16")]
    [InlineData("int16u", "uint16")]
    [InlineData("int24u", "uint24")]
    [InlineData("int32u", "uint32")]
    [InlineData("int64u", "uint64")]
    [InlineData("int8s", "int8")]
    [InlineData("int16s", "int16")]
    [InlineData("int32s", "int32")]
    [InlineData("int64s", "int64")]
    [InlineData("single", "single")]
    [InlineData("double", "double")]
    [InlineData("boolean", "bool")]
    [InlineData("char_string", "string")]
    [InlineData("long_char_string", "string")]
    [InlineData("octet_string", "octstr")]
    [InlineData("long_octet_string", "octstr")]
    [InlineData("enum8", "enum8")]
    [InlineData("enum16", "enum16")]
    [InlineData("bitmap8", "map8")]
    [InlineData("bitmap16", "map16")]
    [InlineData("bitmap32", "map32")]
    [InlineData("percent", "uint8")]
    [InlineData("percent100ths", "uint16")]
    [InlineData("epoch_s", "uint32")]
    [InlineData("epoch_us", "uint64")]
    [InlineData("utc", "uint32")]
    [InlineData("fabric_idx", "uint8")]
    [InlineData("vendor_id", "uint16")]
    [InlineData("node_id", "uint64")]
    [InlineData("endpoint_no", "uint16")]
    [InlineData("status", "uint8")]
    public void A_scalar_maps_onto_its_matter_js_type(string zap, string matter) =>
        ZapTypes.Resolve(zap, null, false, Structs).Should().Be(new VendorSchemaType(matter));

    [Theory]
    [InlineData("array")]
    [InlineData("ARRAY")]
    public void An_array_attribute_becomes_a_list_of_its_entry_type(string type) =>
        ZapTypes.Resolve(type, "int32u", false, Structs).Should().Be(new VendorSchemaType("list", "uint32"));

    [Fact]
    public void An_array_flag_on_a_struct_argument_becomes_a_list_of_the_struct() =>
        ZapTypes.Resolve("AcmeEffectConfig", null, true, Structs)
            .Should().Be(new VendorSchemaType("list", "AcmeEffectConfig"));

    [Theory]
    [InlineData("int40u", null, false)]
    [InlineData("NoSuchStruct", null, false)]
    [InlineData("array", null, false)]
    [InlineData("array", "nope", false)]
    [InlineData("acmeeffectconfig", null, false)]
    public void An_unknown_type_resolves_to_null(string type, string? entry, bool isArray) =>
        ZapTypes.Resolve(type, entry, isArray, Structs).Should().BeNull();
}
