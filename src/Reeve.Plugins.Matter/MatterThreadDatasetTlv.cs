using System.Text;

namespace Reeve.Plugins.Matter;

internal static class MatterThreadDatasetTlv
{
    private const byte NetworkNameType = 3;
    private const byte ChannelType = 0;
    private const byte ExtendedPanIdType = 2;
    private const byte NetworkKeyType = 5;
    private const byte ActiveTimestampType = 14;

    internal sealed record Identity(string? NetworkName, string ExtendedPanId);

    public static Identity? ValidateAndReadIdentity(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex) || (hex.Length & 1) != 0) return null;
        byte[] bytes;
        try { bytes = Convert.FromHexString(hex); }
        catch (FormatException) { return null; }

        string? name = null;
        string? extendedPanId = null;
        var hasKey = false;
        var hasChannel = false;
        var at = 0;
        while (at < bytes.Length)
        {
            if (at + 2 > bytes.Length) return null;
            var type = bytes[at++];
            var length = bytes[at++];
            if (length == 0xFF)
            {
                if (at + 2 > bytes.Length) return null;
                length = bytes[at++];
                var low = bytes[at++];
                var extendedLength = (length << 8) | low;
                if (extendedLength > bytes.Length - at) return null;
                if (!ReadField(type, bytes.AsSpan(at, extendedLength), ref name, ref extendedPanId,
                    ref hasKey, ref hasChannel)) return null;
                at += extendedLength;
                continue;
            }

            if (length > bytes.Length - at || !ReadField(type, bytes.AsSpan(at, length), ref name,
                ref extendedPanId, ref hasKey, ref hasChannel)) return null;
            at += length;
        }

        return hasKey && hasChannel && extendedPanId is not null
            ? new Identity(name, extendedPanId) : null;
    }

    private static bool ReadField(byte type, ReadOnlySpan<byte> value, ref string? name,
        ref string? extendedPanId, ref bool hasKey, ref bool hasChannel)
    {
        switch (type)
        {
            case NetworkKeyType:
                if (value.Length != 16) return false;
                hasKey = true;
                break;
            case ExtendedPanIdType:
                if (value.Length != 8) return false;
                extendedPanId = Convert.ToHexString(value);
                break;
            case ChannelType:
                if (value.Length != 3 || value[0] != 0) return false;
                var channel = value[1] << 8 | value[2];
                if (channel is < 11 or > 26) return false;
                hasChannel = true;
                break;
            case NetworkNameType:
                if (value.Length is 0 or > 16) return false;
                name = Encoding.UTF8.GetString(value);
                break;
        }
        return true;
    }

    public static ThreadActiveTimestamp? ActiveTimestampOf(string? hex)
    {
        if (string.IsNullOrEmpty(hex) || hex.Length % 2 != 0) return null;
        byte[] bytes;
        try { bytes = Convert.FromHexString(hex); }
        catch (FormatException) { return null; }

        ThreadActiveTimestamp? found = null;
        var at = 0;
        while (at < bytes.Length)
        {
            if (at + 2 > bytes.Length) return null;
            var type = bytes[at++];
            int length = bytes[at++];
            if (length == 0xFF)
            {
                if (at + 2 > bytes.Length) return null;
                length = (bytes[at] << 8) | bytes[at + 1];
                at += 2;
            }

            if (length > bytes.Length - at) return null;
            if (type == ActiveTimestampType)
            {
                if (length != 8) return null;
                found ??= ThreadActiveTimestamp.FromBytes(bytes.AsSpan(at, 8));
            }

            at += length;
        }

        return found;
    }

    public static string? NetworkNameOf(string? hex)
    {
        if (string.IsNullOrEmpty(hex) || hex.Length % 2 != 0) return null;
        byte[] bytes;
        try
        {
            bytes = Convert.FromHexString(hex);
        }
        catch (FormatException)
        {
            return null;
        }

        var at = 0;
        while (at + 2 <= bytes.Length)
        {
            var type = bytes[at];
            var length = bytes[at + 1];
            if (length == 0xFF || at + 2 + length > bytes.Length) return null;
            if (type == NetworkNameType) return length == 0 ? null : Encoding.UTF8.GetString(bytes, at + 2, length);
            at += 2 + length;
        }

        return null;
    }
}

internal readonly record struct ThreadActiveTimestamp(ulong Seconds, int Ticks, bool Authoritative)
    : IComparable<ThreadActiveTimestamp>
{
    public static ThreadActiveTimestamp FromBytes(ReadOnlySpan<byte> eight)
    {
        ulong seconds = 0;
        for (var i = 0; i < 6; i++) seconds = (seconds << 8) | eight[i];
        var low = (eight[6] << 8) | eight[7];
        return new ThreadActiveTimestamp(seconds, low >> 1, (low & 1) != 0);
    }

    public static ThreadActiveTimestamp? FromHex(string? hex)
    {
        if (hex is not { Length: 16 }) return null;
        try { return FromBytes(Convert.FromHexString(hex)); }
        catch (FormatException) { return null; }
    }

    public int CompareTo(ThreadActiveTimestamp other)
    {
        var bySeconds = Seconds.CompareTo(other.Seconds);
        if (bySeconds != 0) return bySeconds;
        var byTicks = Ticks.CompareTo(other.Ticks);
        return byTicks != 0 ? byTicks : Authoritative.CompareTo(other.Authoritative);
    }

    public static bool operator <(ThreadActiveTimestamp left, ThreadActiveTimestamp right) => left.CompareTo(right) < 0;

    public static bool operator >(ThreadActiveTimestamp left, ThreadActiveTimestamp right) => left.CompareTo(right) > 0;

    public static bool operator <=(ThreadActiveTimestamp left, ThreadActiveTimestamp right) => left.CompareTo(right) <= 0;

    public static bool operator >=(ThreadActiveTimestamp left, ThreadActiveTimestamp right) => left.CompareTo(right) >= 0;

    public override string ToString() => Ticks == 0 ? $"{Seconds} s" : $"{Seconds} s + {Ticks} ticks";
}
