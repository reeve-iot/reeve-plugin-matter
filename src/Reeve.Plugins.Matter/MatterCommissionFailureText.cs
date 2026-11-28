using Reeve.Matter.Protocol;

namespace Reeve.Plugins.Matter;

internal static class MatterCommissionFailureText
{
    public static string? For(string? errorCode, string? adapterMessage)
    {
        var lead = errorCode switch
        {
            MatterCommissionErrorCodes.WrongPasscode =>
                "The setup code does not match this device. Check the code (scan the QR code again or retype the "
                + "pairing code) and start the action again.",
            MatterCommissionErrorCodes.DeviceNotFound =>
                "No device advertising this setup code was found. Make sure the device is powered on, in pairing mode "
                + "and on the same network as the Matter adapter (or, for a Bluetooth device, within range of its "
                + "Bluetooth radio), then start the action again.",
            MatterCommissionErrorCodes.NoDiscoveryTransport =>
                "The Matter adapter has no way to search for this device: it has no radio for any transport the setup "
                + "code names. A Bluetooth-only device needs a Bluetooth source (an ESPHome board or reeve-ble-proxy) "
                + "configured on the adapter.",
            MatterCommissionErrorCodes.FabricsFull =>
                "The device already belongs to as many ecosystems as it can hold. Remove it from one of them in that "
                + "ecosystem's app, then start the action again.",
            _ => null,
        };
        if (lead is null) return null;
        return string.IsNullOrWhiteSpace(adapterMessage) ? lead : $"{lead} The adapter reported: {adapterMessage}";
    }
}
