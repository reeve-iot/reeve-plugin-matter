using System.Collections.Concurrent;
using System.Globalization;
using Reeve.Matter.Protocol;

namespace Reeve.Plugins.Matter;

public enum MatterCameraSignalRouting
{
    Delivered,
    Held,
    NoViewer,
    AmbiguousCaller,
}

public sealed class MatterCameraSessionRegistry(Action<MatterCameraSignalEvent>? discarded = null)
{
    internal const int ParkedLimitPerNode = 16;

    private readonly object _gate = new();
    private readonly ConcurrentDictionary<(ulong NodeId, int SessionId), MatterCameraWebRtcSession> _live = new();
    private readonly Dictionary<ulong, int> _expecting = [];
    private readonly Dictionary<ulong, List<MatterCameraSignalEvent>> _parked = [];

    public void Expect(ulong nodeId)
    {
        lock (_gate)
        {
            _expecting[nodeId] = _expecting.GetValueOrDefault(nodeId) + 1;
        }
    }

    public void Withdraw(ulong nodeId)
    {
        List<MatterCameraSignalEvent> dropped;
        lock (_gate)
        {
            dropped = Resolve(nodeId);
        }

        Report(dropped);
    }

    public IReadOnlyList<MatterCameraSignalEvent> Adopt(ulong nodeId, int sessionId, MatterCameraWebRtcSession session)
    {
        List<MatterCameraSignalEvent> mine = [];
        List<MatterCameraSignalEvent> dropped;
        lock (_gate)
        {
            _live[(nodeId, sessionId)] = session;
            if (_parked.TryGetValue(nodeId, out var parked))
            {
                mine = parked.Where(signal => signal.SessionId == sessionId).ToList();
                parked.RemoveAll(signal => signal.SessionId == sessionId);
            }

            dropped = Resolve(nodeId);
        }

        Report(dropped);
        return mine;
    }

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
            lock (_gate)
            {
                if (!_live.TryGetValue((nodeId, sessionId), out session))
                {
                    return Park(nodeId, inbound)
                        ? MatterCameraSignalRouting.Held
                        : MatterCameraSignalRouting.NoViewer;
                }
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

    private List<MatterCameraSignalEvent> Resolve(ulong nodeId)
    {
        var remaining = _expecting.GetValueOrDefault(nodeId) - 1;
        if (remaining > 0)
        {
            _expecting[nodeId] = remaining;
            return [];
        }

        _expecting.Remove(nodeId);
        return _parked.Remove(nodeId, out var dropped) ? dropped : [];
    }

    private void Report(List<MatterCameraSignalEvent> dropped)
    {
        foreach (var signal in dropped)
        {
            discarded?.Invoke(signal);
        }
    }

    private bool Park(ulong nodeId, MatterCameraSignalEvent inbound)
    {
        if (!_expecting.ContainsKey(nodeId))
        {
            return false;
        }

        if (!_parked.TryGetValue(nodeId, out var parked))
        {
            parked = [];
            _parked[nodeId] = parked;
        }

        if (parked.Count >= ParkedLimitPerNode)
        {
            return false;
        }

        parked.Add(inbound);
        return true;
    }

    private static bool TryReadNodeId(string? peerNodeId, out ulong nodeId) =>
        ulong.TryParse(peerNodeId, NumberStyles.None, CultureInfo.InvariantCulture, out nodeId);
}
