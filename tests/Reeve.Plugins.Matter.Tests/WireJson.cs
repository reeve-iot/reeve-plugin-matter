namespace Reeve.Plugins.Matter.Tests;

internal static class WireJson
{
    public static string Uint(long value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public static string Int(long value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public static string Bool(bool value) => value ? "true" : "false";

    public static readonly System.Text.Json.JsonSerializerOptions ReflectionPayloadOptions = new()
    {
        PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver(),
    };
}
