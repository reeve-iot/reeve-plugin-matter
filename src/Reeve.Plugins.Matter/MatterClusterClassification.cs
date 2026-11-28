namespace Reeve.Plugins.Matter;

public enum MatterClusterClass
{
    StandardMapped,

    StandardUnmapped,

    Manufacturer,
}

public sealed record MatterClusterClassified(uint ClusterId, MatterClusterClass Class, ushort? OwnerVendorId);

public static class MatterClusterClassification
{
    public const uint ManufacturerSuffixMin = 0xFC00;

    public const uint ManufacturerSuffixMax = 0xFFFE;

    private const uint GlobalAttributeMin = 0xFFF8;
    private const uint GlobalAttributeMax = 0xFFFD;

    public static MatterClusterClassified Classify(uint clusterId)
    {
        var owner = (ushort)(clusterId >> 16);
        var suffix = clusterId & 0xFFFF;

        if (owner != 0 && suffix is >= ManufacturerSuffixMin and <= ManufacturerSuffixMax)
            return new MatterClusterClassified(clusterId, MatterClusterClass.Manufacturer, owner);

        return new MatterClusterClassified(
            clusterId,
            MatterClusterMapper.IsMappedCluster(clusterId)
                ? MatterClusterClass.StandardMapped
                : MatterClusterClass.StandardUnmapped,
            null);
    }

    public static bool IsGlobalAttribute(uint attributeId) =>
        attributeId is >= GlobalAttributeMin and <= GlobalAttributeMax;

    public static bool IsManufacturerCluster(uint clusterId) =>
        Classify(clusterId).Class == MatterClusterClass.Manufacturer;
}
