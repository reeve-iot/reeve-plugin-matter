using System.Text;
using System.Text.Json;
using FluentAssertions;
using Corvus.Text.Json.RuntimeEvaluator;
using CorvusSchema = Corvus.Text.Json.Validator.JsonSchema;
using Reeve.Plugins.Matter.VendorPacks;
using Xunit;

namespace Reeve.Plugins.Matter.Tests.VendorPacks;

public sealed class VendorPackSchemaAgreementTests
{
    private static readonly string Root = Path.Combine(AppContext.BaseDirectory, "VendorPacks");

    private static readonly Lazy<CorvusSchema> Schema = new(() => CorvusSchema.FromText(
        File.ReadAllText(Path.Combine(Root, "vendor-pack.schema.json")),
        "https://raw.githubusercontent.com/reeve-iot/reeve-plugin-matter/main/src/Reeve.Plugins.Matter/VendorPacks/vendor-pack.schema.json",
        new CorvusSchema.Options(
            additionalSchemaFiles: [],
            allowFileSystemAndHttpResolution: false,
            defaultDialect: JsonSchemaDialect.Draft202012,
            alwaysAssertFormat: false,
            additionalDocumentResolver: null!),
        refreshCache: true));

    private static bool SchemaAccepts(JsonDocument document)
        => Schema.Value.Validate(WithExponentsInRange(document.RootElement.GetRawText()));

    private static string WithExponentsInRange(string json)
    {
        var utf8 = Encoding.UTF8.GetBytes(json);
        var reader = new Utf8JsonReader(utf8);
        var rewritten = new StringBuilder(json.Length);
        var copied = 0;
        while (reader.Read())
        {
            if (reader.TokenType != JsonTokenType.Number)
                continue;

            var token = reader.ValueSpan;
            var marker = token.IndexOfAny((byte)'e', (byte)'E');
            if (marker < 0)
                continue;

            var digitsStart = marker + 1;
            if (digitsStart < token.Length && token[digitsStart] is (byte)'+' or (byte)'-')
                digitsStart++;

            if (token[digitsStart..].TrimStart((byte)'0').Length < 10)
                continue;

            var tokenStart = (int)reader.TokenStartIndex;
            rewritten.Append(Encoding.UTF8.GetString(utf8, copied, tokenStart + digitsStart - copied));
            rewritten.Append(1_000_000_000);
            copied = tokenStart + token.Length;
        }

        return copied == 0 ? json : rewritten.Append(Encoding.UTF8.GetString(utf8, copied, utf8.Length - copied)).ToString();
    }

    public static TheoryData<string> Corpus()
    {
        var data = new TheoryData<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(Root, "Fixtures", "manifests"), "*.json",
                     SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            data.Add(Path.GetRelativePath(Root, file));
        return data;
    }

    private static readonly Dictionary<string, string> Refusals = new(StringComparer.Ordinal)
    {
        ["binding-missing-command.json"] = "bindings[0]: missing 'command'",
        ["binding-not-object.json"] = "bindings[0]: expected an object",
        ["binding-table-not-identifier.json"] = "bindings[0].table: 'effects-1'",
        ["binding-unknown-key.json"] = "bindings[0]: unknown key 'transform'",
        ["bindings-not-array.json"] = "bindings: expected an array",
        ["canonical-pattern.json"] = "bindings[0].canonical: 'light'",
        ["canonical-too-long.json"] = "bindings[0].canonical: invalid length",
        ["command-field-key-not-identifier.json"] = "bindings[0].command.fields: invalid key '1x'",
        ["command-field-null.json"] = "bindings[0].command.fields.Effect: expected a number, string or boolean",
        ["command-field-object.json"] = "bindings[0].command.fields.Effect: expected a number, string or boolean",
        ["command-missing-fields.json"] = "bindings[0].command: missing 'fields'",
        ["command-name-not-identifier.json"] = "bindings[0].command.name: 'go-now'",
        ["command-unknown-key.json"] = "bindings[0].command: unknown key 'timeout'",
        ["clear-command-not-identifier.json"] = "bindings[0].clear.command: 'stop-it'",
        ["clear-missing-command.json"] = "bindings[0].clear: missing 'command'",
        ["clear-state-too-many-values.json"] = "bindings[0].clear.state: expected 1..16 items",
        ["clear-unknown-key.json"] = "bindings[0].clear: unknown key 'when'",
        ["empty-table-array.json"] = "profiles.entries.1.tables.effects.fire: expected 1..",
        ["entries-not-object.json"] = "profiles.entries: expected an object",
        ["field-number-infinite.json"] = "bindings[0].command.fields.Effect: expected a number",
        ["identifier-too-long.json"] = "bindings[0].cluster: 'Caaaa",
        ["label-key-not-token.json"] = "profiles.entries.1.labels: invalid key 'Fire'",
        ["label-too-long.json"] = "profiles.entries.1.labels.fire: invalid length",
        ["label-not-string.json"] = "profiles.entries.1.labels.fire: expected a string",
        ["labels-not-object.json"] = "profiles.entries.1.labels: expected an object",
        ["missing-zap.json"] = "manifest: missing 'zap'",
        ["name-not-string.json"] = "name: expected a string",
        ["name-trailing-newline.json"] = @"name: 'mini\n'",
        ["name-uppercase.json"] = "name: 'Mini'",
        ["pack-format-2.json"] = "packFormat: expected packFormat 1",
        ["pack-format-below-1-past-decimal-precision.json"] = "packFormat: expected packFormat 1",
        ["pack-format-past-decimal-precision.json"] = "packFormat: expected packFormat 1",
        ["pack-format-past-double-precision.json"] = "packFormat: expected packFormat 1",
        ["pack-format-string.json"] = "packFormat: expected packFormat 1",
        ["profile-key-not-digits.json"] = "profiles.entries: 'x' is not a selector value",
        ["profile-key-too-long.json"] = "profiles.entries: '111111111111111111111' is not a selector value",
        ["profile-missing-name.json"] = "profiles.entries.1: missing 'name'",
        ["profile-name-empty.json"] = "profiles.entries.1.name: invalid length",
        ["profile-name-too-long.json"] = "profiles.entries.1.name: invalid length",
        ["profile-not-object.json"] = "profiles.entries.1: expected an object",
        ["profile-unknown-key.json"] = "profiles.entries.1: unknown key 'model'",
        ["profiles-unknown-key.json"] = "profiles: unknown key 'default'",
        ["root-not-object.json"] = "manifest: expected an object",
        ["scale-infinite.json"] = "bindings[0].scale.canonical[1]: expected a number",
        ["scale-missing-device.json"] = "bindings[0].scale: missing 'device'",
        ["scale-not-number.json"] = "bindings[0].scale.canonical[1]: expected a number",
        ["scale-past-safe-limit-by-a-fraction.json"] = "bindings[0].scale.canonical[1]: expected a number",
        ["scale-past-safe-limit.json"] = "bindings[0].scale.device[0]: expected a number",
        ["scale-three-numbers.json"] = "bindings[0].scale.canonical: expected 2..2 items",
        ["scale-unknown-key.json"] = "bindings[0].scale: unknown key 'step'",
        ["selector-cluster-not-identifier.json"] = "profiles.selector.cluster: 'C.D'",
        ["selector-missing-attribute.json"] = "profiles.selector: missing 'attribute'",
        ["sku-empty.json"] = "profiles.entries.1.sku[0]: invalid length",
        ["sku-not-array.json"] = "profiles.entries.1.sku: expected an array",
        ["state-attribute-not-identifier.json"] = "bindings[0].state.attribute: '1A'",
        ["state-unknown-key.json"] = "bindings[0].state: unknown key 'poll'",
        ["table-and-scale.json"] = "bindings[0]: a binding has a table or a scale, not both",
        ["table-item-below-safe-integer.json"] = "profiles.entries.1.tables.effects.fire[1]: -9007199254740992 is out of range",
        ["table-not-object.json"] = "profiles.entries.1.tables.effects: expected an object",
        ["table-row-named-none.json"] = "profiles.entries.1.tables.effects: 'none' is reserved",
        ["table-row-too-many-values.json"] = "profiles.entries.1.tables.effects.fire: expected 1..16 items",
        ["table-too-many-entries.json"] = "profiles.entries.1.tables.effects: expected at most 128 entries",
        ["table-value-above-safe-integer.json"] = "profiles.entries.1.tables.effects.fire: 9007199254740992 is out of range",
        ["table-value-below-decimal-precision.json"] = "profiles.entries.1.tables.effects.fire: expected an integer",
        ["table-value-fractional.json"] = "profiles.entries.1.tables.effects.fire: expected an integer",
        ["table-value-past-decimal-precision.json"] = "profiles.entries.1.tables.effects.fire: expected an integer",
        ["tables-key-not-identifier.json"] = "profiles.entries.1.tables: invalid key '1effects'",
        ["token-not-snake.json"] = "profiles.entries.1.tables.effects: invalid key 'Fire'",
        ["token-too-long.json"] = "profiles.entries.1.tables.effects: invalid key 'aaaa",
        ["unknown-key.json"] = "manifest: unknown key 'extra'",
        ["vendor-above-adapter-max.json"] = "vendorId: 65525 is out of range",
        ["vendor-above-max.json"] = "vendorId: 65535 is out of range",
        ["vendor-not-integer.json"] = "vendorId: expected an integer",
        ["vendor-zero.json"] = "vendorId: 0 is out of range",
        ["version-astral-over-limit.json"] = "version: invalid length",
        ["version-empty.json"] = "version: invalid length",
        ["version-not-string.json"] = "version: expected a string",
        ["zap-absolute-url.json"] = "zap[0]: 'https://x/a.xml'",
        ["zap-duplicates.json"] = "zap: duplicate entries",
        ["zap-empty.json"] = "zap: expected 1..16 items",
        ["zap-escapes.json"] = "zap[0]: '../a.xml'",
        ["zap-not-array.json"] = "zap: expected an array",
        ["zap-path-too-long.json"] = "zap[0]: 'aaaa",
        ["zap-too-many.json"] = "zap: expected 1..16 items",
        ["zap-trailing-newline.json"] = @"zap[0]: 'a.xml\n'",
    };

    [Theory]
    [MemberData(nameof(Corpus))]
    public void The_schema_and_the_reader_agree(string relative)
    {
        var text = File.ReadAllText(Path.Combine(Root, relative));
        var expectValid = relative.Contains($"{Path.DirectorySeparatorChar}valid{Path.DirectorySeparatorChar}");

        using var document = JsonDocument.Parse(text);
        var schemaSays = SchemaAccepts(document);
        var issues = new List<VendorPackIssue>();
        var readerSays = VendorPackManifestReader.Read("corpus", text, issues) is not null;

        (Schema: schemaSays, Reader: readerSays).Should().Be((expectValid, expectValid), "both verdicts on {0}", relative);
        if (expectValid) return;
        Refusals.Should().ContainKey(Path.GetFileName(relative), "every invalid file names the rule it breaks");
        issues.Should().ContainSingle().Which.Message.Should().StartWith(Refusals[Path.GetFileName(relative)]);
    }

    [Fact]
    public void Every_expected_refusal_has_its_corpus_file()
    {
        var invalid = Directory.EnumerateFiles(Path.Combine(Root, "Fixtures", "manifests", "invalid"), "*.json").Select(Path.GetFileName);

        Refusals.Keys.Should().BeEquivalentTo(invalid);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-0")]
    [InlineData("0e0")]
    [InlineData("2.0")]
    [InlineData("1E+2")]
    [InlineData("0.1e1")]
    [InlineData("1.5")]
    [InlineData("1e-400")]
    [InlineData("1.00000000000000000001")]
    [InlineData("1.0000000000000000000000000000001")]
    [InlineData("0.99999999999999999999999999999")]
    [InlineData("10000000000000000000000000000001e-31")]
    [InlineData("9007199254740991")]
    [InlineData("-9007199254740991")]
    [InlineData("9007199254740992")]
    [InlineData("9.007199254740991e15")]
    [InlineData("1e400")]
    public void The_schema_and_the_reader_agree_on_an_integer_literal(string literal)
    {
        var text = TableCell(literal);

        using var document = JsonDocument.Parse(text);
        var schemaSays = SchemaAccepts(document);
        var readerSays = VendorPackManifestReader.Read("literal", text, []) is not null;

        readerSays.Should().Be(schemaSays, "both read {0} exactly", literal);
    }

    [Theory]
    [InlineData("65521", "10e-1")]
    [InlineData("65521", "100e-2")]
    [InlineData("65521", "1000000000000000000000000000000e-30")]
    [InlineData("655210e-1", "1")]
    public void An_integral_literal_with_a_negative_exponent_is_an_integer_to_both(
        string vendorId, string cell)
    {
        var text = TableCell(cell).Replace("\"vendorId\": 65521", $"\"vendorId\": {vendorId}", StringComparison.Ordinal);

        using var document = JsonDocument.Parse(text);
        var schemaSays = SchemaAccepts(document);
        var readerSays = VendorPackManifestReader.Read("literal", text, []) is not null;

        (Schema: schemaSays, Reader: readerSays).Should().Be((true, true), "both read {0} / {1} as integers", vendorId, cell);
    }

    private static string TableCell(string literal) => $$"""
        { "packFormat": 1, "name": "mini", "version": "1", "vendorId": 65521, "zap": ["a.xml"], "bindings": [],
          "profiles": { "selector": { "cluster": "C", "attribute": "A" },
            "entries": { "1": { "name": "p", "tables": { "effects": { "fire": {{literal}} } } } } } }
        """;

    [Theory]
    [InlineData("0")]
    [InlineData("-0.0")]
    [InlineData("1e-400")]
    [InlineData("9007199254740991")]
    [InlineData("-9007199254740991.000")]
    [InlineData("9007199254740991.4")]
    [InlineData("9007199254740991.00000000000000000000000000000001")]
    [InlineData("9.007199254740991e15")]
    [InlineData("9.0071992547409911e15")]
    [InlineData("90071992547409910e-1")]
    [InlineData("90071992547409911e-1")]
    [InlineData("0.9007199254740992E16")]
    [InlineData("1e400")]
    [InlineData("1e9999999999")]
    [InlineData("1.5e-9999999999")]
    public void The_schema_and_the_reader_agree_on_a_scale_bound(string literal)
    {
        var text = $$"""
            { "packFormat": 1, "name": "mini", "version": "1", "vendorId": 65521, "zap": ["a.xml"],
              "bindings": [ { "canonical": "light.effectSpeed", "cluster": "C",
                "scale": { "canonical": [0, {{literal}}], "device": [1, 255] },
                "command": { "name": "Go", "fields": { "Step": {{literal}} } } } ] }
            """;

        using var document = JsonDocument.Parse(text);
        var schemaSays = SchemaAccepts(document);
        var readerSays = VendorPackManifestReader.Read("literal", text, []) is not null;

        readerSays.Should().Be(schemaSays, "both read {0} exactly", literal);
    }

    [Fact]
    public void The_corpus_is_not_empty() =>
        ((IEnumerable<object[]>)Corpus()).Count().Should().BeGreaterThan(10);
}
