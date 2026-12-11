using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Reeve.Plugins.Matter.VendorPacks;

internal sealed class ManifestException(string message, string raw) : Exception(message)
{
    public string Raw { get; } = raw;
}

internal sealed class ManifestPath
{
    public static readonly ManifestPath Root = new(null, null, 0);

    private readonly ManifestPath? _parent;
    private readonly string? _key;
    private readonly int _index;

    private ManifestPath(ManifestPath? parent, string? key, int index) => (_parent, _key, _index) = (parent, key, index);

    public ManifestPath Key(string key) => new(this, key, 0);

    public ManifestPath Item(int index) => new(this, null, index);

    public string Raw => Render(escaping: false);

    public override string ToString() => Render(escaping: true);

    private string Render(bool escaping)
    {
        var steps = new Stack<ManifestPath>();
        for (var step = this; step._parent is not null; step = step._parent) steps.Push(step);
        if (steps.Count == 0 || steps.Peek()._key is null) steps.Push(Root);
        var text = new StringBuilder();
        foreach (var step in steps)
        {
            if (step == Root) text.Append("manifest");
            else if (step._key is null) text.Append('[').Append(step._index).Append(']');
            else text.Append(text.Length == 0 ? "" : ".").Append(escaping
                ? ManifestJson.Show(step._key)
                : ManifestJson.Clip(step._key, ManifestJson.ShownCodePoints));
        }
        return text.ToString();
    }
}

internal static partial class ManifestJson
{
    internal const int ShownCodePoints = 64;

    [GeneratedRegex("^-?([0-9]+)(?:\\.([0-9]+))?(?:[eE]([+-]?[0-9]+))?\\z")] private static partial Regex NumberParts();

    public static ManifestException Fail(ManifestPath at, string rule) => new($"{at}: {rule}", $"{at.Raw}: {rule}");

    public static ManifestException Fail(ManifestPath at, string before, string echo, string after) =>
        new($"{at}: {before}{Show(echo)}{after}",
            $"{at.Raw}: {before}{Clip(echo, ShownCodePoints)}{after}");

    public static JsonDocument Parse(string json)
    {
        var text = json.StartsWith('\uFEFF') ? json.AsMemory(1) : json.AsMemory();
        try { return JsonDocument.Parse(text); }
        catch (ArgumentException ex) when (ex is not ArgumentNullException)
        {
            throw new ManifestException("manifest: invalid UTF-16 text", "manifest: invalid UTF-16 text");
        }
    }

    public static string Show(
        string text, int limit = ShownCodePoints, bool quoted = true, int? chars = null, bool shorthand = true,
        bool markup = true) =>
        Bound(text, limit, chars, escaping: true, quoted, shorthand, markup);

    public static string Clip(string text, int limit, int? chars = null) =>
        Bound(text, limit, chars, escaping: false, quoted: false, shorthand: true, markup: true);

    private static string Bound(
        string text, int limit, int? chars, bool escaping, bool quoted, bool shorthand, bool markup)
    {
        var shown = new StringBuilder(Math.Min(text.Length, limit) + 2);
        Span<char> units = stackalloc char[2];
        var count = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (count++ == limit) return shown.Append('…').ToString();
            var escape = escaping ? EscapeOf(rune, quoted, shorthand, markup) : null;
            var mustEscape = escaping && MustEscape(rune, count);
            if (chars is { } max && shown.Length + WidthOf(rune, escape, mustEscape) > max)
                return shown.Append('…').ToString();
            AppendRune(shown, rune, escape, mustEscape, units);
        }
        return shown.ToString();
    }

    private static string? EscapeOf(Rune rune, bool quoted, bool shorthand, bool markup) => rune.Value switch
    {
        '\n' or '\r' or '\t' when !shorthand => null,
        '\n' => "\\n", '\r' => "\\r", '\t' => "\\t", '\\' => "\\\\", '\'' when quoted => "\\'",
        '<' or '>' or '&' or '[' or ']' or '*' or '_' or '`' or '~' or '#' when !markup => null,
        '<' => "&lt;", '>' => "&gt;", '&' => "&amp;",
        '[' => "\\[", ']' => "\\]", '*' => "\\*", '_' => "\\_", '`' => "\\`", '~' => "\\~", '#' => "\\#",
        _ => null,
    };

    private static bool MustEscape(Rune rune, int position)
    {
        var category = Rune.GetUnicodeCategory(rune);
        return category is UnicodeCategory.Control or UnicodeCategory.Format
            or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
            || (position == 1 && category is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark);
    }

    private static int WidthOf(Rune rune, string? escape, bool mustEscape)
    {
        if (escape is not null) return escape.Length;
        if (!mustEscape) return rune.Utf16SequenceLength;
        return rune.IsBmp ? 6 : 10;
    }

    private static void AppendRune(StringBuilder shown, Rune rune, string? escape, bool mustEscape, Span<char> units)
    {
        if (escape is not null) shown.Append(escape);
        else if (!mustEscape) shown.Append(units[..rune.EncodeToUtf16(units)]);
        else if (rune.IsBmp) shown.Append(CultureInfo.InvariantCulture, $"\\u{rune.Value:X4}");
        else shown.Append(CultureInfo.InvariantCulture, $"\\U{rune.Value:X8}");
    }

    public static string Decode(Func<string> read, ManifestPath at)
    {
        try { return read(); }
        catch (InvalidOperationException) { throw Fail(at, "invalid UTF-16 text"); }
    }

    public static void Unambiguous(JsonElement element, ManifestPath at)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                var name = Decode(() => property.Name, at);
                if (!seen.Add(name)) throw Fail(at, "duplicate key '", name, "'");
                Unambiguous(property.Value, at.Key(name));
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            var index = 0;
            foreach (var item in element.EnumerateArray()) Unambiguous(item, at.Item(index++));
        }
    }

    public static bool Exceeds(string text, int max)
    {
        if (text.Length <= max) return false;
        var count = 0;
        foreach (var _ in text.EnumerateRunes())
            if (++count > max) return true;
        return false;
    }

    public static string Text(JsonElement element, ManifestPath at, Regex? pattern, int maxLength = int.MaxValue, bool allowEmpty = false)
    {
        if (element.ValueKind != JsonValueKind.String) throw Fail(at, "expected a string");
        var value = Decode(() => element.GetString()!, at);
        if ((!allowEmpty && value.Length == 0) || Exceeds(value, maxLength)) throw Fail(at, "invalid length");
        if (pattern is not null && !pattern.IsMatch(value)) throw Fail(at, "'", value, "' is not allowed here");
        return value;
    }

    public static bool TryInteger(JsonElement element, out long value)
    {
        const NumberStyles whole = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;
        value = 0;
        return element.ValueKind == JsonValueKind.Number
            && long.TryParse(element.GetRawText(), whole, CultureInfo.InvariantCulture, out value);
    }

    public static long Integer(JsonElement element, ManifestPath at, long min, long max)
    {
        if (!TryInteger(element, out var value)) throw Fail(at, $"expected an integer from {min} to {max}");
        if (value < min || value > max) throw Fail(at, $"{value} is out of range");
        return value;
    }

    public static double Number(JsonElement element, ManifestPath at)
    {
        const long limit = VendorPackManifestReader.MaxSafeInteger;
        if (element.ValueKind != JsonValueKind.Number || !WithinSafeRange(element.GetRawText()))
            throw Fail(at, $"expected a number from {-limit} to {limit}");
        return element.GetDouble();
    }

    private static bool WithinSafeRange(string literal)
    {
        const long limit = VendorPackManifestReader.MaxSafeInteger;
        var parts = NumberParts().Match(literal);
        var fraction = parts.Groups[2].Value;
        var digits = (parts.Groups[1].Value + fraction).TrimStart('0');
        if (digits.Length == 0) return true;
        var exponentText = parts.Groups[3].Value;
        if (!int.TryParse(exponentText.Length == 0 ? "0" : exponentText, CultureInfo.InvariantCulture, out var exponent))
            return exponentText.StartsWith('-');
        var shift = (long)exponent - fraction.Length;
        var wholeLength = digits.Length + shift;
        if (wholeLength <= 0) return true;
        if (wholeLength > limit.ToString(CultureInfo.InvariantCulture).Length) return false;
        var whole = long.Parse(shift >= 0 ? digits + new string('0', (int)shift) : digits[..(int)wholeLength], CultureInfo.InvariantCulture);
        var fractional = shift < 0 && digits[(int)wholeLength..].Any(c => c != '0');
        return whole < limit || (whole == limit && !fractional);
    }
}
