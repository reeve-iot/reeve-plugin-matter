using System.Text.Json;
using Reeve.Matter.Protocol;

namespace Reeve.Plugins.Matter;

public sealed record MatterSessionHealthSnapshot(
    int SchemaVersion,
    string ObservedBy,
    DateTimeOffset ObservedAtUtc,
    string? OwnerHealthStatus,
    string? OwnerHealthMessage,
    MatterThreadStatusEvent? ThreadStatus,
    IReadOnlyDictionary<string, MatterNodeHealth> Nodes)
{
    public DateTimeOffset? AdapterHeardAtUtc { get; init; }

    public string? AdapterProcessId { get; init; }

    public IReadOnlyList<string> UnlistedNodes { get; init; } = [];
}

public sealed record MatterNodeHealth(
    DateTimeOffset? LastPushUtc,
    DateTimeOffset? LastLivenessUtc,
    int? GrantedMaxIntervalSeconds,
    int? Failures,
    DateTimeOffset? NextAttemptAtUtc,
    bool HasNoKnownAddress,
    long? TimeOfflineMs,
    bool? IsResolving)
{
    public string? NoRoutePrefix { get; init; }
}

public static class MatterSessionHealth
{
    public const int CurrentSchemaVersion = 1;

    public const string CacheKey = "diagnostics/session-health";

    public static string Serialize(MatterSessionHealthSnapshot snapshot) =>
        JsonSerializer.Serialize(snapshot, MatterPluginWireJson.Default.MatterSessionHealthSnapshot);

    public static MatterSessionHealthSnapshot? Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var parsed = JsonSerializer.Deserialize(json, MatterPluginWireJson.Default.MatterSessionHealthSnapshot);
            return parsed?.SchemaVersion == CurrentSchemaVersion ? parsed : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
