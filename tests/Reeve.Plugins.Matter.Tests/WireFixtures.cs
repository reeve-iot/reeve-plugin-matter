using System.Text.Json.Nodes;

namespace Reeve.Plugins.Matter.Tests;

internal static class WireFixtures
{
    public static JsonNode Load(string file) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "wire", file + ".json")))!;

    public static string[] Strings(string file, string name) =>
        Load(file)[name]!.AsArray().Select(n => n!.GetValue<string>()).ToArray();
}
