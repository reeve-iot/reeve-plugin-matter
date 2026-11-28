namespace Reeve.Matter.Protocol;

public record MatterVendorSchemaLoadRequest(
    Guid CorrelationId,
    string SchemaHash,
    IReadOnlyList<VendorSchemaCluster> Clusters);

public record VendorSchemaCluster(
    uint Id,
    string Name,
    IReadOnlyList<VendorSchemaAttribute> Attributes,
    IReadOnlyList<VendorSchemaCommand> Commands,
    IReadOnlyList<VendorSchemaStruct> Structs);

public record VendorSchemaAttribute(uint Id, string Name, VendorSchemaType Type, bool Writable, bool Nullable);

public record VendorSchemaCommand(
    uint Id, string Name, string Direction, string? Response, IReadOnlyList<VendorSchemaField> Fields);

public record VendorSchemaField(uint Id, string Name, VendorSchemaType Type, bool Optional, bool Nullable);

public record VendorSchemaStruct(string Name, IReadOnlyList<VendorSchemaField> Fields);

public record VendorSchemaType(string Base, string? Entry = null);

public record MatterVendorSchemaLoadResponse(
    Guid CorrelationId,
    bool Success,
    string SchemaHash,
    IReadOnlyList<VendorSchemaClusterStatus> Clusters,
    string? ErrorMessage = null);

public record VendorSchemaClusterStatus(uint Id, string Status, string? Message = null);

public static class VendorSchemaDirections
{
    public const string Request = "request";
    public const string Response = "response";
}

public static class VendorSchemaStatuses
{
    public const string Loaded = "loaded";
    public const string Error = "error";
}
