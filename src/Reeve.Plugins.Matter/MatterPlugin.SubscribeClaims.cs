using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Reeve.Matter.Protocol;

namespace Reeve.Plugins.Matter;

public sealed partial class MatterPlugin
{
    private readonly record struct SubscribeClaim(long Generation, DateTimeOffset IssuedAt);

    private readonly ConcurrentDictionary<ulong, SubscribeClaim> _subscribeClaims = new();

    private bool TryClaimSubscribe(ulong nodeId, DateTimeOffset now, bool replace, out SubscribeClaim claim)
    {
        claim = new SubscribeClaim(Interlocked.Read(ref _freshReadGeneration), now);
        while (true)
        {
            if (!_subscribeClaims.TryGetValue(nodeId, out var held))
            {
                if (_subscribeClaims.TryAdd(nodeId, claim)) return true;
                continue;
            }

            if (!replace && ClaimStillCovers(nodeId, held, claim))
            {
                LogSubscribeAlreadyCovered(_logger, _instanceId, nodeId);
                return false;
            }

            if (_subscribeClaims.TryUpdate(nodeId, claim, held)) return true;
        }
    }

    private bool ClaimStillCovers(ulong nodeId, SubscribeClaim held, SubscribeClaim attempt) =>
        held.Generation == attempt.Generation
        && (attempt.IssuedAt - held.IssuedAt < ResubscribeThrottle || PushFresh(nodeId, attempt.IssuedAt));

    private bool PushFresh(ulong nodeId, DateTimeOffset now) =>
        _nodePushFreshness.TryGetValue(nodeId, out var lastPush) && now - lastPush < FreshnessWindowFor(nodeId);

    private async Task SendSubscribeAsync(ulong nodeId, SubscribeClaim claim, CancellationToken ct)
    {
        var correlationId = Guid.NewGuid();
        var request = new MatterClusterSubscribeRequest(
            correlationId,
            nodeId,
            EndpointId: MatterWildcard.EndpointId,
            ClusterId: MatterWildcard.ClusterId,
            AttributeIds: null,
            MinIntervalFloorSeconds: 1,
            MaxIntervalCeilingSeconds: 300,
            IncludeEvents: true);
        var delivered = false;
        try
        {
            delivered = await SendAdapterOpFireAndForgetAsync(
                MatterAdapterSessionFrames.CommandKinds.ClusterSubscribe, correlationId, request,
                Wire.MatterClusterSubscribeRequest, ct).ConfigureAwait(false);
        }
        finally
        {
            if (!delivered)
                _subscribeClaims.TryRemove(new KeyValuePair<ulong, SubscribeClaim>(nodeId, claim));
        }
    }

    private bool NodeKnownUnreachable(ulong nodeId) =>
        _unresolvedSince.ContainsKey(nodeId) || _nodeUnreachableBackoff.ContainsKey(nodeId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] Node {NodeId}: a subscribe was already issued in this adapter session and is live or not yet due for a retry; not subscribing again.")]
    private static partial void LogSubscribeAlreadyCovered(ILogger logger, Guid instanceId, ulong nodeId);
}
