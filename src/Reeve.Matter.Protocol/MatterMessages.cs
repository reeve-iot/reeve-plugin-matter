using System.Text;
using System.Text.Json.Serialization;

namespace Reeve.Matter.Protocol;

public static class ErrorReasonCodes
{
    public const string CertificateUntrusted = "untrusted";
    public const string PlainTransportRefused = "insecure";
}


public record MatterDiscoverRequest(
    Guid CorrelationId,
    int? TimeoutSeconds = null
);

public record MatterDiscoverResponse(
    Guid CorrelationId,
    bool Success,
    MatterDiscoveredDevice[] Devices,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    double? DurationMs = null
);

public record MatterDiscoveredDevice(
    string InstanceName,
    ushort VendorId,
    ushort ProductId,
    uint DeviceTypeId,
    ushort Discriminator,
    string? ProductName = null,
    string? VendorName = null,
    IDictionary<string, string>? Metadata = null
);

public record MatterCommissionRequest(
    Guid CorrelationId,
    string SetupPayload,
    string? NodeLabel = null,
    int? TimeoutSeconds = null,
    string? WifiSsid = null,
    string? WifiPassphrase = null
)
{
    protected virtual bool PrintMembers(StringBuilder builder)
    {
        builder.Append("CorrelationId = ").Append(CorrelationId);
        builder.Append(", SetupPayload = ***REDACTED***");
        builder.Append(", NodeLabel = ").Append(NodeLabel);
        builder.Append(", TimeoutSeconds = ").Append(TimeoutSeconds);
        builder.Append(", WifiSsid = ").Append(WifiSsid);
        builder.Append(", WifiPassphrase = ").Append(WifiPassphrase is null ? "null" : "***REDACTED***");
        return true;
    }
}

public record MatterCommissionResponse(
    Guid CorrelationId,
    bool Success,
    ulong NodeId,
    ushort VendorId,
    ushort ProductId,
    uint DeviceTypeId,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    double? DurationMs = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    bool IsIcd = false,
    uint? IcdCounter = null
);

public sealed record MatterCommissionByAddressRequest(
    Guid CorrelationId,
    string IpAddress,
    int Port,
    uint Passcode,
    ushort? Discriminator = null,
    string? NodeLabel = null,
    int? TimeoutSeconds = null
)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("CorrelationId = ").Append(CorrelationId);
        builder.Append(", IpAddress = ").Append(IpAddress);
        builder.Append(", Port = ").Append(Port);
        builder.Append(", Passcode = ***REDACTED***");
        builder.Append(", Discriminator = ").Append(Discriminator);
        builder.Append(", NodeLabel = ").Append(NodeLabel);
        builder.Append(", TimeoutSeconds = ").Append(TimeoutSeconds);
        return true;
    }
}

public record MatterCommissionByAddressResponse(
    Guid CorrelationId,
    bool Success,
    ulong NodeId,
    ushort VendorId,
    ushort ProductId,
    uint DeviceTypeId,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    double? DurationMs = null
);

public sealed record MatterGetThreadDatasetRequest(Guid CorrelationId);

public sealed record MatterSetThreadNetworkRequest(
    Guid CorrelationId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? OperationalDatasetTlv)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("CorrelationId = ").Append(CorrelationId);
        builder.Append(", OperationalDatasetTlv = ").Append(OperationalDatasetTlv is null ? "null" : "***REDACTED***");
        return true;
    }
}

public sealed record MatterSetThreadNetworkResponse(Guid CorrelationId, bool Success, string? ErrorCode = null);

public sealed record MatterReadSharedThreadDatasetRequest(Guid CorrelationId, string SharingCode, string? InstanceName = null)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("CorrelationId = ").Append(CorrelationId);
        builder.Append(", SharingCode = ***REDACTED***, InstanceName = ").Append(InstanceName ?? "null");
        return true;
    }
}

public sealed record MatterSharedDatasetOffer(string InstanceName);

public sealed record MatterReadSharedThreadDatasetResponse(
    Guid CorrelationId,
    bool Success,
    string? OperationalDatasetTlv = null,
    string? ErrorCode = null,
    IReadOnlyList<MatterSharedDatasetOffer>? Offers = null)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("CorrelationId = ").Append(CorrelationId);
        builder.Append(", Success = ").Append(Success);
        builder.Append(", OperationalDatasetTlv = ").Append(OperationalDatasetTlv is null ? "null" : "***REDACTED***");
        builder.Append(", ErrorCode = ").Append(ErrorCode ?? "null");
        return true;
    }
}

public sealed record MatterListSharingCodeOffersRequest(Guid CorrelationId);

public sealed record MatterSharingCodeOffer(string InstanceName, string? NetworkName = null, string? ExtendedPanId = null);

public sealed record MatterListSharingCodeOffersResponse(
    Guid CorrelationId,
    bool Success,
    IReadOnlyList<MatterSharingCodeOffer>? Offers = null);

public static class MatterSharedDatasetErrorCodes
{
    public const string Malformed = "sharing-code-malformed";
    public const string NotOffered = "sharing-code-not-offered";
    public const string Rejected = "sharing-code-rejected";
    public const string Consumed = "sharing-code-consumed";
    public const string NoAnswer = "sharing-code-no-answer";
    public const string Timeout = "sharing-code-timeout";
}

public static class MatterThreadNetworkErrorCodes
{
    public const string SourceConfigured = "source-configured";
    public const string InvalidDataset = "invalid-dataset";
}

public sealed record MatterGetThreadDatasetResponse(
    Guid CorrelationId,
    bool Success,
    string? OperationalDatasetTlv,
    string? BorderAgentId)
{
    public string? ErrorCode { get; init; }

    public string? ErrorMessage { get; init; }

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("CorrelationId = ").Append(CorrelationId);
        builder.Append(", Success = ").Append(Success);
        builder.Append(", OperationalDatasetTlv = ").Append(OperationalDatasetTlv is null ? "null" : "***REDACTED***");
        builder.Append(", BorderAgentId = ").Append(BorderAgentId);
        builder.Append(", ErrorCode = ").Append(ErrorCode);
        builder.Append(", ErrorMessage = ").Append(ErrorMessage);
        return true;
    }
}

public record MatterDecommissionRequest(
    Guid CorrelationId,
    ulong NodeId
);

public record MatterDecommissionResponse(
    Guid CorrelationId,
    bool Success,
    ulong NodeId,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    double? DurationMs = null,
    bool? Confirmed = null,
    bool? Initiated = null
);

public record MatterForgetNodeRequest(
    Guid CorrelationId,
    ulong NodeId
);

public record MatterForgetNodeResponse(
    Guid CorrelationId,
    bool Success,
    ulong NodeId,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    double? DurationMs = null
);

public record MatterClusterReadRequest(
    Guid CorrelationId,
    ulong NodeId,
    ushort EndpointId,
    uint ClusterId,
    uint[]? AttributeIds = null
);

public record MatterClusterReadResponse(
    Guid CorrelationId,
    bool Success,
    ulong NodeId,
    ushort EndpointId,
    uint ClusterId,
    string? AttributeValuesJson = null,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    double? DurationMs = null,
    int? ImStatus = null,
    int? ClusterStatus = null,
    string? AttributeStatusesJson = null
);

public record MatterClusterWriteRequest(
    Guid CorrelationId,
    ulong NodeId,
    ushort EndpointId,
    uint ClusterId,
    uint AttributeId,
    string ValueJson
);

public record MatterClusterWriteResponse(
    Guid CorrelationId,
    bool Success,
    ulong NodeId,
    ushort EndpointId,
    uint ClusterId,
    uint AttributeId,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    double? DurationMs = null,
    int? ImStatus = null,
    int? ClusterStatus = null);

public record MatterClusterInvokeRequest(
    Guid CorrelationId,
    ulong NodeId,
    ushort EndpointId,
    uint ClusterId,
    uint CommandId,
    string CommandJson,
    int? TimedInvokeTimeoutMs = null);

public record MatterClusterInvokeResponse(
    Guid CorrelationId,
    bool Success,
    ulong NodeId,
    ushort EndpointId,
    uint ClusterId,
    uint CommandId,
    string? ResponseJson = null,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    double? DurationMs = null,
    int? ImStatus = null,
    int? ClusterStatus = null);

public record MatterClusterSubscribeRequest(
    Guid CorrelationId,
    ulong NodeId,
    ushort EndpointId,
    uint ClusterId,
    uint[]? AttributeIds = null,
    ushort MinIntervalFloorSeconds = 1,
    ushort MaxIntervalCeilingSeconds = 300,
    bool IncludeEvents = true
);

public record MatterClusterSubscribeResponse(
    Guid CorrelationId,
    bool Success,
    ulong NodeId,
    ushort EndpointId,
    uint ClusterId,
    uint SubscriptionId,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    double? DurationMs = null,
    int? ImStatus = null,
    int? ClusterStatus = null);

public record MatterClusterSubscribeEvent(
    Guid CorrelationId,
    uint SubscriptionId,
    ulong NodeId,
    ushort EndpointId,
    uint ClusterId,
    uint AttributeId,
    string ValueJson,
    DateTimeOffset Timestamp,
    ulong? Seq = null
);

public record MatterSubscriptionKeepAliveEvent(
    Guid CorrelationId,
    uint SubscriptionId,
    ulong NodeId,
    ushort EndpointId,
    uint ClusterId,
    DateTimeOffset Timestamp
);

public record MatterSubscriptionEstablishedEvent(
    Guid CorrelationId,
    uint SubscriptionId,
    ulong NodeId,
    ushort EndpointId,
    uint ClusterId,
    ushort GrantedMaxIntervalSeconds,
    DateTimeOffset Timestamp
);

public record MatterThreadStatusEvent(
    bool IsOnline,
    string? NetworkName,
    string? OtbrVersion,
    DateTimeOffset Timestamp
)
{
    public int? RouterCount { get; init; }

    public int? ChildCount { get; init; }

    public string? Role { get; init; }

    public string? Source { get; init; }

    public string? Transport { get; init; }

    public string? Error { get; init; }

    public string? ErrorReason { get; init; }

    public IReadOnlyList<MatterBorderRouter>? BorderRouters { get; init; }

    public string? ConfiguredExtendedPanId { get; init; }

    public string? ConfiguredBorderAgentId { get; init; }

    public MatterRouteDiagnostic? RouteDiagnostic { get; init; }
}

public sealed record MatterRouteDiagnostic(
    IReadOnlyList<MatterRouteInterface>? Interfaces,
    IReadOnlyList<MatterMeshRoute>? Meshes);

public sealed record MatterRouteInterface(
    string? Name, int? AcceptRa, int? Forwarding, int? AcceptRaRtInfoMaxPlen)
{
    public int? AcceptRaRtrPref { get; init; }
}

public sealed record MatterMeshRoute(
    string? ExtendedPanId, string? NetworkName, string? Prefix, IReadOnlyList<string>? RouterAddresses,
    bool? Routed, string Reason);

public sealed record MatterBleProxyLinkStatusEvent(bool IsConnected,
    string? ErrorReason,
    DateTimeOffset Timestamp);

public sealed record MatterBorderRouter(
    string InstanceName,
    string ExtendedAddress,
    string ExtendedPanId
)
{
    public string? BorderAgentId { get; init; }

    public string? NetworkName { get; init; }

    public string? OmrPrefix { get; init; }

    public string? OmrPrefixStatus { get; init; }

    public string? VendorName { get; init; }

    public string? ModelName { get; init; }

    public string? ThreadVersion { get; init; }

    public string? Role { get; init; }

    public string? PartitionId { get; init; }

    public bool HasActiveTimestamp { get; init; }

    public string? ActiveTimestamp { get; init; }

    public IReadOnlyList<string> Addresses { get; init; } = [];

    public string? RestUrl { get; init; }
}

public static class MatterThreadSources
{
    public const string None = "none";
    public const string Dataset = "dataset";
    public const string Imported = "imported";
    public const string BorderRouter = "border-router";
}

public static class MatterClusterReadErrorCodes
{
    public const string NotReady = "not_ready";

    public const string PeerUnreachable = "peer_unreachable";
}

public static class MatterThreadTransports
{
    public const string Ssh = "ssh";
}

public static class MatterThreadDatasetErrorCodes
{
    public const string ThreadDisabled = "thread_disabled";

    public const string TbrReadFailed = "tbr_read_failed";
}

public static class MatterCommissionErrorCodes
{
    public const string ThreadDatasetUnavailable = "thread_dataset_unavailable";

    public const string BleRadioNotPowered = "ble_radio_not_powered";

    public const string Canceled = "canceled";

    public const string Busy = "busy";

    public const string SessionLost = "session_lost";

    public const string WrongPasscode = "wrong_passcode";

    public const string DeviceNotFound = "device_not_found";

    public const string NoDiscoveryTransport = "no_discovery_transport";

    public const string FabricsFull = "fabrics_full";
}

public static class MatterDecommissionErrorCodes
{
    public const string RemovePending = "remove_pending";

    public const string UnknownNode = "unknown_node";
}

public record MatterFabricResetRequest(
    Guid CorrelationId
);

public record MatterFabricResetResponse(
    Guid CorrelationId,
    bool Success,
    string? ErrorMessage = null
);

public record MatterCameraIceServer(
    IReadOnlyList<string> Urls,
    string? Username = null,
    string? Credential = null)
{
    public override string ToString() => $"MatterCameraIceServer {{ Urls = {Urls.Count} }}";
}

public record MatterCameraIceCandidate(
    string Candidate,
    string? SdpMid = null,
    int? SdpMLineIndex = null
);

public record MatterCameraProvideOfferRequest(
    Guid CorrelationId,
    ulong NodeId,
    ushort EndpointId,
    string Sdp = "",
    int StreamUsage = 3,
    int? VideoStreamId = null,
    int? AudioStreamId = null,
    IReadOnlyList<MatterCameraIceServer>? IceServers = null,
    string? IceTransportPolicy = null
);

public record MatterCameraProvideOfferResponse(
    Guid CorrelationId,
    bool Success,
    int? WebRtcSessionId = null,
    string? ErrorMessage = null
);

public record MatterCameraSignalAck(
    Guid CorrelationId,
    bool Success,
    string? ErrorMessage = null
);

public record MatterCameraProvideIceCandidatesRequest(
    Guid CorrelationId,
    ulong NodeId,
    ushort EndpointId,
    int WebRtcSessionId = 0,
    IReadOnlyList<MatterCameraIceCandidate>? Candidates = null
);

public record MatterCameraEndSessionRequest(
    Guid CorrelationId,
    ulong NodeId,
    ushort EndpointId,
    int WebRtcSessionId = 0,
    string Reason = "unknownReason"
);

public record MatterCameraSignalEvent(
    string Command = "",
    int? SessionId = null,
    string? PeerNodeId = null,
    string? Sdp = null,
    IReadOnlyList<MatterCameraIceCandidate>? Candidates = null,
    string? Reason = null,
    string? AtUtc = null
);

public record MatterOpenCommissioningWindowRequest(
    Guid CorrelationId,
    ulong NodeId,
    int? TimeoutSeconds = null
);

public record MatterOpenCommissioningWindowResponse(
    Guid CorrelationId,
    bool Success,
    string? ManualCode = null,
    string? QrCode = null,
    int? Discriminator = null,
    string? ErrorMessage = null,
    string? Refusal = null,
    int? ClusterStatus = null
)
{
    protected virtual bool PrintMembers(StringBuilder builder)
    {
        builder.Append("CorrelationId = ").Append(CorrelationId);
        builder.Append(", Success = ").Append(Success);
        builder.Append(", ManualCode = ").Append(ManualCode is null ? "null" : "***REDACTED***");
        builder.Append(", QrCode = ").Append(QrCode is null ? "null" : "***REDACTED***");
        builder.Append(", Discriminator = ").Append(Discriminator);
        builder.Append(", ErrorMessage = ").Append(ErrorMessage);
        builder.Append(", Refusal = ").Append(Refusal);
        builder.Append(", ClusterStatus = ").Append(ClusterStatus);
        return true;
    }
}

public record MatterRevokeCommissioningWindowRequest(
    Guid CorrelationId,
    ulong NodeId
);

public record MatterRevokeCommissioningWindowResponse(
    Guid CorrelationId,
    bool Success,
    string? ErrorMessage = null,
    string? Refusal = null,
    int? ClusterStatus = null
);

public record MatterCancelCommandRequest(
    Guid CorrelationId,
    Guid TargetCorrelationId
);

public record MatterClusterEventReceived(
    Guid CorrelationId,
    ulong NodeId,
    ushort EndpointId,
    uint ClusterId,
    uint EventId,
    ulong EventNumber,
    byte Priority,
    string? PayloadJson,
    DateTimeOffset Timestamp,
    ulong? Seq = null
);

public static class MatterWildcard
{
    public const ushort EndpointId = 0xFFFF;

    public const uint ClusterId = 0xFFFFFFFF;
}

public record MatterIcdCheckinEvent(
    Guid CorrelationId,
    ulong NodeId,
    uint IcdCounter,
    DateTimeOffset Timestamp,
    bool SubscriptionReestablishing = false
);

public record MatterAdapterStartedEvent(
    string ProcessId,
    string? Version,
    DateTimeOffset StartedAtUtc
);

public record MatterNodeReachabilityEvent(
    IReadOnlyList<MatterNodeReachability>? Nodes,
    DateTimeOffset Timestamp
);

public record MatterNodeReachability(
    ulong NodeId,
    int? AddressCount,
    bool? IsReachable,
    bool? IsResolving,
    long? TimeOfflineMs
)
{
    public string? LastKnownAddress { get; init; }
}

public static class MatterOtaErrorCodes
{
    public const string DclUnreachable = "dcl_unreachable";

    public const string StorageFull = "storage_full";

    public const string AlreadyInProgress = "already_in_progress";

    public const string NotApplicable = "not_applicable";

    public const string Timeout = "timeout";
}

public static class MatterOtaCancelResults
{
    public const string Cancelled = "cancelled";

    public const string TooLate = "too_late";

    public const string NothingToCancel = "nothing_to_cancel";
}

public record MatterOtaAvailableRequest(
    Guid CorrelationId,
    ulong? NodeId = null
);

public record MatterOtaAvailableResponse(
    Guid CorrelationId,
    bool Success,
    MatterOtaAvailableUpdate[] Updates,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    double? DurationMs = null
);

public record MatterOtaAvailableUpdate(
    ulong NodeId,
    uint CurrentSoftwareVersion,
    string? CurrentSoftwareVersionString,
    uint AvailableSoftwareVersion,
    string? AvailableSoftwareVersionString,
    string? ReleaseNotesUrl,
    string? Source = null,
    long? ImageSizeBytes = null
);

public record MatterOtaCheckRequest(
    Guid CorrelationId,
    ulong NodeId,
    int? TimeoutSeconds = null
);

public record MatterOtaCheckResponse(
    Guid CorrelationId,
    bool Success,
    bool UpdateAvailable,
    MatterOtaAvailableUpdate? Update = null,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    double? DurationMs = null
);

public record MatterOtaStartRequest(
    Guid CorrelationId,
    ulong NodeId,
    uint TargetSoftwareVersion
);

public record MatterOtaStartResponse(
    Guid CorrelationId,
    bool Success,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    double? DurationMs = null
);

public record MatterOtaStatusRequest(
    Guid CorrelationId,
    ulong? NodeId = null
);

public record MatterOtaStatusResponse(
    Guid CorrelationId,
    bool Success,
    MatterOtaNodeStatus[] Nodes,
    MatterOtaLastOutcome[] Outcomes,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    double? DurationMs = null
);

public record MatterOtaNodeStatus(
    ulong NodeId,
    string Status,
    string? Phase = null,
    uint? TargetSoftwareVersion = null,
    long? TransferredBytes = null,
    long? TotalBytes = null,
    DateTimeOffset? LastProgressUtc = null
);

public record MatterOtaLastOutcome(
    ulong NodeId,
    string Outcome,
    string? LastPhase = null,
    long? LastTransferredBytes = null,
    long? LastTotalBytes = null,
    DateTimeOffset CompletedUtc = default
);

public record MatterOtaCancelRequest(
    Guid CorrelationId,
    ulong NodeId
);

public record MatterOtaCancelResponse(
    Guid CorrelationId,
    bool Success,
    string? Result = null,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    double? DurationMs = null
);
