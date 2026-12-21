using Reeve.Contracts.Devices.Canonical;

namespace Reeve.Plugins.Matter;

public sealed partial class MatterPlugin
{
    private async Task<DeviceCommand> SendApplianceChannelCommandAsync(
        ulong nodeId, ushort endpointId, string deviceSourceId, DeviceCommand command, CancellationToken ct)
    {
        if (!await EnsureCompositionLoadedAsync(nodeId, ct))
            throw new MatterCommandNotTranslatableException(
                $"Node {nodeId} could not be checked for appliance channels, so '{deviceSourceId}' was not sent anything.");
        if (CompositionAnchoredAt(nodeId, endpointId) is not { } composition || !MatterAbsorption.IsChannelComposition(composition))
            throw new MatterCommandNotTranslatableException(
                $"'{deviceSourceId}' has no channels; nothing was sent.");

        var actions = MatterApplianceChannelView.Plan(command, ChannelSourcesOf(nodeId, composition, served: true));
        RefuseWhatEndpointsDoNotAccept(deviceSourceId, actions.GroupBy(a => a.EndpointId).Select(g => (
            g.Key,
            (IReadOnlyList<MatterCommandTranslator.ClusterWrite>)g.Where(a => a.CommandId is null)
                .Select(a => new MatterCommandTranslator.ClusterWrite(a.ClusterId, 0, a.Json)).ToList(),
            (IReadOnlyList<MatterCommandTranslator.ClusterInvoke>)g.Where(a => a.CommandId is not null)
                .Select(a => new MatterCommandTranslator.ClusterInvoke(a.ClusterId, a.CommandId!.Value, a.Json)).ToList(),
            _stateAccumulator.Snapshot(DeviceSourceId(nodeId, g.Key)))));
        foreach (var action in actions)
        {
            if (action.CommandId is { } commandId)
                await InvokeCommandAsync(nodeId, action.EndpointId, action.ClusterId, commandId, action.Json, ct, MatterTimedInteraction.TimeoutFor(action.ClusterId));
            else
                await WriteClusterAttributeAsync(nodeId, action.EndpointId, action.ClusterId, 0, action.Json, ct);
        }

        if (actions.Count > 0) await ReadBackAndEmitAsync(nodeId, ct);
        return command with { Values = command.Values.Where(v => !MatterApplianceChannelView.IsChannelKey(v.Key)).ToList() };
    }
}
