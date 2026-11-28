using System.Text.Json.Nodes;

namespace Reeve.Plugins.Matter.Tests.VendorPacks;

internal static class AcmePack
{
    public const ushort VendorId = 0xFFF1;
    public const uint InfoCluster = 0xFFF1FC00;
    public const uint EffectsCluster = 0xFFF1FC10;
    public const uint ModelCode = 0xFFF10000;
    public const uint ActiveEffect = 0xFFF10000;
    public const uint StartEffect = 0xFFF10000;
    public const uint SetSpeed = 0xFFF10001;
    public const uint SetSegments = 0xFFF10002;
    public const uint StopEffect = 0xFFF10003;
    public const uint MusicOn = 0xFFF10001;
    public const uint MusicEffectAttribute = 0xFFF10002;
    public const uint SetMusic = 0xFFF10004;
    public const string Base = "http://packs.test/acme/";
    public const string Url = Base + "pack.json";

    private static string Dir => Path.Combine(AppContext.BaseDirectory, "VendorPacks", "Fixtures", "acme");

    public static string Manifest => File.ReadAllText(Path.Combine(Dir, "pack.json"));
    public static string InfoXml => File.ReadAllText(Path.Combine(Dir, "acme-info.xml"));
    public static string EffectsXml => File.ReadAllText(Path.Combine(Dir, "acme-effects.xml"));

    public static string EffectsXmlWithOneMoreCommandField => EffectsXml.Replace(
        """<arg name="Speed" type="int8u"/>""",
        """<arg name="Speed" type="int8u"/><arg name="Ramp" type="int8u" optional="true"/>""",
        StringComparison.Ordinal);

    public static Dictionary<string, string> Files() => new(StringComparer.Ordinal)
    {
        ["acme-info.xml"] = InfoXml,
        ["acme-effects.xml"] = EffectsXml,
    };

    public static string ManifestWith(Action<JsonObject> edit)
    {
        var node = JsonNode.Parse(Manifest)!.AsObject();
        edit(node);
        return node.ToJsonString();
    }

    public static string WithClear(JsonNode? clear = null) => ManifestWith(m =>
        m["bindings"]!.AsArray()[0]!["clear"] = clear ?? JsonNode.Parse("""{"command":"StopEffect"}"""));

    public static string WithMusic() => ManifestWith(m =>
    {
        m["profiles"]!["entries"]!["7"]!["tables"]!["musicEffects"] =
            JsonNode.Parse("""{ "pulse": 1, "sparkle": 2 }""");
        m["bindings"]!.AsArray().Add(JsonNode.Parse("""
            { "canonical": "light.musicMode", "cluster": "AcmeEffects",
              "command": { "name": "SetMusic", "fields": { "On": "$value" } },
              "state": { "attribute": "MusicOn" } }
            """));
        m["bindings"]!.AsArray().Add(JsonNode.Parse("""
            { "canonical": "light.musicEffect", "cluster": "AcmeEffects", "table": "musicEffects",
              "command": { "name": "SetMusic", "fields": { "On": true, "EffectId": "$value" } },
              "state": { "attribute": "MusicEffect" } }
            """));
    });
}
