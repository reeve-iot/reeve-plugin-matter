using Reeve.Matter.Protocol;

namespace Reeve.Plugins.Matter.VendorPacks;

public static class ZapTypes
{
    public const string ListBase = "list";

    internal static readonly IReadOnlyDictionary<string, string> Scalars = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["boolean"] = "bool",
        ["int8u"] = "uint8",
        ["int16u"] = "uint16",
        ["int24u"] = "uint24",
        ["int32u"] = "uint32",
        ["int64u"] = "uint64",
        ["int8s"] = "int8",
        ["int16s"] = "int16",
        ["int32s"] = "int32",
        ["int64s"] = "int64",
        ["single"] = "single",
        ["double"] = "double",
        ["char_string"] = "string",
        ["long_char_string"] = "string",
        ["octet_string"] = "octstr",
        ["long_octet_string"] = "octstr",
        ["enum8"] = "enum8",
        ["enum16"] = "enum16",
        ["bitmap8"] = "map8",
        ["bitmap16"] = "map16",
        ["bitmap32"] = "map32",
        ["percent"] = "uint8",
        ["percent100ths"] = "uint16",
        ["epoch_s"] = "uint32",
        ["epoch_us"] = "uint64",
        ["utc"] = "uint32",
        ["fabric_idx"] = "uint8",
        ["vendor_id"] = "uint16",
        ["node_id"] = "uint64",
        ["endpoint_no"] = "uint16",
        ["status"] = "uint8",
    };

    public static string? Scalar(string zapType) => Scalars.GetValueOrDefault(zapType.ToLowerInvariant());

    public static VendorSchemaType? Resolve(string type, string? entryType, bool isArray, ISet<string> structs)
    {
        if (string.Equals(type, "array", StringComparison.OrdinalIgnoreCase))
        {
            return entryType is not null && Single(entryType, structs) is { } entry
                ? new VendorSchemaType(ListBase, entry)
                : null;
        }

        if (Single(type, structs) is not { } single) return null;
        return isArray ? new VendorSchemaType(ListBase, single) : new VendorSchemaType(single);
    }

    private static string? Single(string type, ISet<string> structs) =>
        Scalar(type) ?? (structs.Contains(type) ? type : null);
}
