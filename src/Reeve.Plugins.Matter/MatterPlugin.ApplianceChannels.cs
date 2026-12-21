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
        if (CompositionAnchoredAt(nodeId, endpointId) is not { } composition
            || !composition.Members.Any(m => m.DeviceTypes?.Any(MatterApplianceChannels.IsChildType) == true))
            throw new MatterCommandNotTranslatableException(
                $"'{deviceSourceId}' has no channels; nothing was sent.");

        var actions = MatterApplianceChannelView.Plan(command, ChannelSourcesOf(nodeId, composition, served: true));
        foreach (var action in actions)
        {
            if (action.CommandId is { } commandId)
                await InvokeCommandAsync(nodeId, action.EndpointId, action.ClusterId, commandId, action.Json, ct, null);
            else
                await WriteClusterAttributeAsync(nodeId, action.EndpointId, action.ClusterId, 0, action.Json, ct);
        }

        if (actions.Count > 0) await ReadBackAndEmitAsync(nodeId, ct);
        return command with { Values = command.Values.Where(v => !MatterApplianceChannelView.IsChannelKey(v.Key)).ToList() };
    }
}
