using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Reeve.Adapters.Protocol;
using Reeve.Adapters.Protocol.Session;

namespace Reeve.Matter.Protocol;

public static class MatterAdapterSessionFrames
{
    public const string AdapterType = "matter";

    public static JsonSerializerOptions PayloadOptions => MatterProtocolJson.Default.Options;

    public static class CommandKinds
    {
        public const string Discover = "matter.discover";
        public const string Commission = "matter.commission";

        public const string CommissionByAddress = "matter.commission.by-address";
        public const string Decommission = "matter.decommission";
        public const string ClusterRead = "matter.cluster.read";
        public const string ClusterWrite = "matter.cluster.write";
        public const string ClusterInvoke = "matter.cluster.invoke";
        public const string ClusterSubscribe = "matter.cluster.subscribe";
        public const string FabricReset = "matter.fabric.reset";
        public const string OpenCommissioningWindow = "matter.commissioning.open-window";

        public const string RevokeCommissioningWindow = "matter.commissioning.revoke-window";

        public const string GetThreadDataset = "matter.thread.get-dataset";
        public const string SetThreadNetwork = "matter.thread.set-network";
        public const string ReadSharedThreadDataset = "matter.thread.read-shared-dataset";
        public const string ListSharingCodeOffers = "matter.thread.list-sharing-code-offers";

        public const string OtaAvailable = "matter.ota.available";

        public const string OtaCheck = "matter.ota.check";

        public const string OtaStart = "matter.ota.start";

        public const string OtaStatus = "matter.ota.status";

        public const string OtaCancel = "matter.ota.cancel";

        public const string CameraProvideOffer = "matter.camera.provide-offer";

        public const string CameraProvideIceCandidates = "matter.camera.provide-ice-candidates";

        public const string CameraEndSession = "matter.camera.end-session";

        public const string VendorSchemaLoad = "matter.vendor-schema.load";

        public const string ForgetNode = "matter.node.forget";

        public static readonly IReadOnlyList<string> All =
        [
            Discover, Commission, Decommission, ClusterRead, ClusterWrite, ClusterInvoke,
            ClusterSubscribe, FabricReset, OpenCommissioningWindow,
            CommissionByAddress, GetThreadDataset, SetThreadNetwork, ReadSharedThreadDataset, ListSharingCodeOffers,
            OtaAvailable, OtaCheck, OtaStart, OtaStatus, OtaCancel,
            CameraProvideOffer, CameraProvideIceCandidates, CameraEndSession,
            RevokeCommissioningWindow, VendorSchemaLoad, ForgetNode,
        ];

        public static bool IsFastLane(string commandKind) => commandKind is
            ClusterRead or ClusterWrite or ClusterInvoke or ClusterSubscribe or GetThreadDataset
            or OtaAvailable or OtaStatus or OtaCancel;
    }

    public static class DataKinds
    {
        public const string AdapterHealth = "health";
        public const string ClusterSubscribeEvent = "matterClusterSubscribeEvent";
        public const string ClusterEvent = "matterClusterEvent";
        public const string ThreadStatus = "matterThreadStatus";
        public const string BleProxyLinkStatus = "matterBleProxyLinkStatus";
        public const string IcdCheckin = "matterIcdCheckin";

        public const string KvRequest = "matterKvRequest";

        public const string AdapterStarted = "matterAdapterStarted";

        public const string NodeReachability = "matterNodeReachability";

        public const string CameraSignal = "matterCameraSignal";

        public const string SubscriptionKeepAlive = "matterSubscriptionKeepAlive";

        public const string SubscriptionEstablished = "matterSubscriptionEstablished";
    }

    public static class ControlCommandKinds
    {
        public const string CancelCommand = "matter.command.cancel";
    }

    public static class ReverseCommandKinds
    {
        public const string KvResponse = "matter.kv.response";

        public static readonly IReadOnlyList<string> All = [KvResponse];
    }

    public static AdapterCommand ToCommand<TRequest>(
        string commandKind, TRequest request, JsonTypeInfo<TRequest> requestType, Guid correlationId,
        DateTimeOffset? expiresAtUtc = null) =>
        new(commandKind, correlationId, JsonSerializer.Serialize(request, requestType), expiresAtUtc);

    public const int MaxCommandFrameBytes = 4 * 1024 * 1024 - 256 * 1024;

    public static int CommandFrameBytes(AdapterCommand command) =>
        SessionProtocol.SerializeToUtf8Bytes(SessionProtocol.CreateCommand(command)).Length;

    public static AdapterCommandResponse ToResponse<TResponse>(
        TResponse response, JsonTypeInfo<TResponse> responseType, Guid correlationId, bool success,
        string? errorCode = null, string? errorMessage = null, double? durationMs = null) =>
        new(correlationId, success, errorCode, errorMessage,
            JsonSerializer.Serialize(response, responseType), durationMs);

    public static TPayload? ReadPayload<TPayload>(string? payloadJson, JsonTypeInfo<TPayload> payloadType)
    {
        if (string.IsNullOrEmpty(payloadJson)) return default;
        try
        {
            return JsonSerializer.Deserialize(payloadJson, payloadType);
        }
        catch (JsonException)
        {
            return default;
        }
    }

    public static SessionEnvelope ToSubscribeEventFrame(MatterClusterSubscribeEvent evt) =>
        SessionProtocol.CreateData(evt, DataKinds.ClusterSubscribeEvent, MatterProtocolJson.Default.MatterClusterSubscribeEvent);

    public static SessionEnvelope ToSubscriptionKeepAliveFrame(MatterSubscriptionKeepAliveEvent evt) =>
        SessionProtocol.CreateData(evt, DataKinds.SubscriptionKeepAlive, MatterProtocolJson.Default.MatterSubscriptionKeepAliveEvent);

    public static SessionEnvelope ToSubscriptionEstablishedFrame(MatterSubscriptionEstablishedEvent evt) =>
        SessionProtocol.CreateData(evt, DataKinds.SubscriptionEstablished, MatterProtocolJson.Default.MatterSubscriptionEstablishedEvent);

    public static SessionEnvelope ToClusterEventFrame(MatterClusterEventReceived evt) =>
        SessionProtocol.CreateData(evt, DataKinds.ClusterEvent, MatterProtocolJson.Default.MatterClusterEventReceived);

    public static SessionEnvelope ToThreadStatusFrame(MatterThreadStatusEvent status) =>
        SessionProtocol.CreateData(status, DataKinds.ThreadStatus, MatterProtocolJson.Default.MatterThreadStatusEvent);

    public static SessionEnvelope ToIcdCheckinFrame(MatterIcdCheckinEvent checkin) =>
        SessionProtocol.CreateData(checkin, DataKinds.IcdCheckin, MatterProtocolJson.Default.MatterIcdCheckinEvent);

    public static SessionEnvelope ToKvRequestFrame(MatterKvRequest request) =>
        SessionProtocol.CreateData(request, DataKinds.KvRequest, MatterProtocolJson.Default.MatterKvRequest);

    public static AdapterCommand ToKvResponseCommand(MatterKvResponse response) =>
        ToCommand(ReverseCommandKinds.KvResponse, response, MatterProtocolJson.Default.MatterKvResponse, response.RequestId);
}
