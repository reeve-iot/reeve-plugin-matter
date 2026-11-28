using System.Collections.Concurrent;
using System.Globalization;
using Reeve.Matter.Protocol;

namespace Reeve.Plugins.Matter;

public enum MatterCameraSignalRouting
{
    Delivered,
    NoViewer,
    AmbiguousCaller,
}

public sealed class MatterCameraSessionRegistry
{
    private readonly ConcurrentDictionary<(ulong NodeId, int SessionId), MatterCameraWebRtcSession> _live = new();

    public void Track(ulong nodeId, int sessionId, MatterCameraWebRtcSession session) =>
        _live[(nodeId, sessionId)] = session;

    public void Forget(ulong nodeId, int sessionId, MatterCameraWebRtcSession session) =>
        _live.TryRemove(KeyValuePair.Create((nodeId, sessionId), session));

    public async Task<MatterCameraSignalRouting> RouteAsync(
        MatterCameraSignalEvent inbound, CancellationToken cancellationToken = default)
    {
        if (inbound.SessionId is not { } sessionId)
        {
            return MatterCameraSignalRouting.NoViewer;
        }

        MatterCameraWebRtcSession? session;
        if (TryReadNodeId(inbound.PeerNodeId, out var nodeId))
        {
            if (!_live.TryGetValue((nodeId, sessionId), out session))
            {
                return MatterCameraSignalRouting.NoViewer;
            }
        }
        else
        {
            var holders = _live.Where(entry => entry.Key.SessionId == sessionId).Take(2).ToArray();
            if (holders.Length != 1)
            {
                return holders.Length == 0
                    ? MatterCameraSignalRouting.NoViewer
                    : MatterCameraSignalRouting.AmbiguousCaller;
            }

            session = holders[0].Value;
        }

        await session.ReceiveAsync(inbound, cancellationToken).ConfigureAwait(false);
        return MatterCameraSignalRouting.Delivered;
    }

    private static bool TryReadNodeId(string? peerNodeId, out ulong nodeId) =>
        ulong.TryParse(peerNodeId, NumberStyles.None, CultureInfo.InvariantCulture, out nodeId);
}
