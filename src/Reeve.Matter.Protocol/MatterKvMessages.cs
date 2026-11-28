using System.Text;

namespace Reeve.Matter.Protocol;

public static class MatterKvOps
{
    public const string Load = "load";

    public const string Save = "save";

    public const string Check = "check";

    public static readonly IReadOnlyList<string> All = [Load, Save, Check];
}

public static class MatterKvErrorCodes
{
    public const string GenerationConflict = "generation_conflict";

    public const string StorageUnavailable = "storage_unavailable";

    public const string MigrationInProgress = "migration_in_progress";

    public const string MalformedRequest = "malformed_request";

    public const string Internal = "internal_error";
}

public sealed record MatterKvRequest(
    Guid RequestId,
    string Op,
    long ExpectedGeneration = 0,
    Guid WriterId = default,
    byte[]? Store = null)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("RequestId = ").Append(RequestId);
        builder.Append(", Op = ").Append(Op);
        builder.Append(", ExpectedGeneration = ").Append(ExpectedGeneration);
        builder.Append(", WriterId = ").Append(WriterId);
        builder.Append(", Store = ").Append(Store is null ? "null" : $"***REDACTED*** ({Store.Length} bytes)");
        return true;
    }
}

public sealed record MatterKvResponse(
    Guid RequestId,
    bool Success,
    long Generation = 0,
    Guid WriterId = default,
    byte[]? Store = null,
    string? ErrorCode = null,
    string? ErrorMessage = null)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("RequestId = ").Append(RequestId);
        builder.Append(", Success = ").Append(Success);
        builder.Append(", Generation = ").Append(Generation);
        builder.Append(", WriterId = ").Append(WriterId);
        builder.Append(", Store = ").Append(Store is null ? "null" : $"***REDACTED*** ({Store.Length} bytes)");
        builder.Append(", ErrorCode = ").Append(ErrorCode);
        builder.Append(", ErrorMessage = ").Append(ErrorMessage);
        return true;
    }
}
