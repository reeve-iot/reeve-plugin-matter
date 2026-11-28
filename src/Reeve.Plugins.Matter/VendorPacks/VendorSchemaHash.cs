using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using Reeve.Matter.Protocol;

namespace Reeve.Plugins.Matter.VendorPacks;

public static class VendorSchemaHash
{
    private static readonly ConditionalWeakTable<VendorSchemaCluster, Written> Cache = new();

    public static string Of(IReadOnlyList<VendorSchemaCluster> clusters)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var cluster in clusters) hash.AppendData(Write(cluster).Digest);
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    public static int WireBytes(VendorSchemaCluster cluster) => Write(cluster).WireBytes;

    private static Written Write(VendorSchemaCluster cluster)
    {
        if (Cache.TryGetValue(cluster, out var known)) return known;
        var utf8 = JsonSerializer.SerializeToUtf8Bytes(cluster, MatterProtocolJson.Default.VendorSchemaCluster);
        var wire = (long)utf8.Length;
        foreach (var b in utf8) wire += b == (byte)'"' ? 5 : b == (byte)'\\' ? 1 : 0;
        var written = new Written((int)Math.Min(wire, int.MaxValue), SHA256.HashData(utf8));
        Cache.AddOrUpdate(cluster, written);
        return written;
    }

    private sealed record Written(int WireBytes, byte[] Digest);
}
