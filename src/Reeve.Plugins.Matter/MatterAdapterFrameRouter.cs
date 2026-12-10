using System.Text.Json.Serialization.Metadata;
using Reeve.Matter.Protocol;

namespace Reeve.Plugins.Matter;

internal interface IMatterAdapterFrameHandlers
{
    DateTimeOffset NoteAdapterFrameReceived();

    void OnAdapterHealth(string payloadJson);

    Task OnClusterReportAsync(MatterClusterSubscribeEvent report, DateTimeOffset receivedAt);

    void OnSubscriptionKeepAlive(MatterSubscriptionKeepAliveEvent keepAlive, DateTimeOffset receivedAt);

    void OnSubscriptionEstablished(MatterSubscriptionEstablishedEvent established, DateTimeOffset receivedAt);

    Task OnClusterEventAsync(MatterClusterEventReceived clusterEvent, DateTimeOffset receivedAt);

    Task OnCameraSignalAsync(string payloadJson);

    Task OnNodeReachabilityAsync(MatterNodeReachabilityEvent reachability, DateTimeOffset receivedAt);

    Task OnThreadStatusAsync(MatterThreadStatusEvent status, DateTimeOffset receivedAt);

    Task OnIcdCheckinAsync(MatterIcdCheckinEvent checkin, DateTimeOffset receivedAt);

    Task OnBleProxyLinkStatusAsync(MatterBleProxyLinkStatusEvent status);

    Task OnKvRequestAsync(string payloadJson);

    void OnAdapterStarted(string payloadJson);
}

internal sealed class MatterAdapterFrameRouter
{
    private readonly IMatterAdapterFrameHandlers _handlers;

    private readonly Dictionary<string, Func<string, DateTimeOffset, Task>> _routes;

    public MatterAdapterFrameRouter(IMatterAdapterFrameHandlers handlers)
    {
        _handlers = handlers;
        var wire = MatterProtocolJson.Default;
        _routes = new Dictionary<string, Func<string, DateTimeOffset, Task>>(StringComparer.Ordinal)
        {
            [MatterAdapterSessionFrames.DataKinds.AdapterHealth] = (payload, _) => Run(() => handlers.OnAdapterHealth(payload)),
            [MatterAdapterSessionFrames.DataKinds.ClusterSubscribeEvent] =
                When(wire.MatterClusterSubscribeEvent, handlers.OnClusterReportAsync),
            [MatterAdapterSessionFrames.DataKinds.SubscriptionKeepAlive] = When(wire.MatterSubscriptionKeepAliveEvent,
                (keepAlive, at) => Run(() => handlers.OnSubscriptionKeepAlive(keepAlive, at))),
            [MatterAdapterSessionFrames.DataKinds.SubscriptionEstablished] = When(wire.MatterSubscriptionEstablishedEvent,
                (established, at) => Run(() => handlers.OnSubscriptionEstablished(established, at))),
            [MatterAdapterSessionFrames.DataKinds.ClusterEvent] =
                When(wire.MatterClusterEventReceived, handlers.OnClusterEventAsync),
            [MatterAdapterSessionFrames.DataKinds.CameraSignal] = (payload, _) => handlers.OnCameraSignalAsync(payload),
            [MatterAdapterSessionFrames.DataKinds.NodeReachability] =
                When(wire.MatterNodeReachabilityEvent, handlers.OnNodeReachabilityAsync),
            [MatterAdapterSessionFrames.DataKinds.ThreadStatus] =
                When(wire.MatterThreadStatusEvent, handlers.OnThreadStatusAsync),
            [MatterAdapterSessionFrames.DataKinds.IcdCheckin] = When(wire.MatterIcdCheckinEvent, handlers.OnIcdCheckinAsync),
            [MatterAdapterSessionFrames.DataKinds.BleProxyLinkStatus] = When(wire.MatterBleProxyLinkStatusEvent,
                (linkStatus, _) => handlers.OnBleProxyLinkStatusAsync(linkStatus)),
            [MatterAdapterSessionFrames.DataKinds.KvRequest] = (payload, _) => handlers.OnKvRequestAsync(payload),
            [MatterAdapterSessionFrames.DataKinds.AdapterStarted] = (payload, _) => Run(() => handlers.OnAdapterStarted(payload)),
        };
    }

    public async Task RouteAsync(string dataKind, string payloadJson)
    {
        var receivedAt = _handlers.NoteAdapterFrameReceived();

        if (dataKind is not null && _routes.TryGetValue(dataKind, out var route))
            await route(payloadJson, receivedAt);
    }

    private static Func<string, DateTimeOffset, Task> When<T>(JsonTypeInfo<T> type, Func<T, DateTimeOffset, Task> handle)
        where T : class =>
        (payloadJson, receivedAt) => MatterAdapterSessionFrames.ReadPayload(payloadJson, type) is { } message
            ? handle(message, receivedAt)
            : Task.CompletedTask;

    private static Task Run(Action handler)
    {
        handler();
        return Task.CompletedTask;
    }
}
