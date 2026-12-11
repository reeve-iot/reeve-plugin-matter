using System.Text.Json;

namespace Reeve.Plugins.Matter;

public static class MatterServiceAreas
{
    private const string AttrSupportedAreas = "0";
    private const string AttrSelectedAreas = "2";
    private const string AttrCurrentArea = "3";
    private const string AreaFieldAreaId = "0";
    private const string AreaFieldAreaInfo = "2";
    private const string AreaInfoFieldLocation = "0";
    private const string LocationFieldName = "0";

    private const int DisambiguationPasses = 3;

    public static MatterServiceAreaMap Read(string? supportedAreasJson)
    {
        try
        {
            using var document = string.IsNullOrWhiteSpace(supportedAreasJson)
                ? null : MatterStateTranslator.ParseCounted(supportedAreasJson);
            return Read(document?.RootElement ?? default);
        }
        catch (JsonException)
        {
            return MatterServiceAreaMap.Empty;
        }
    }

    public static MatterServiceAreaMap Read(JsonElement serviceArea)
    {
        var entries = ParseEntries(serviceArea);
        if (entries.Count == 0) return MatterServiceAreaMap.Empty;

        var tokens = entries.Select(e => e.Name ?? $"Area {e.Id}").ToArray();
        DisambiguateById(tokens, entries);
        FallBackToGeneratedNames(tokens, entries);

        var idByToken = new Dictionary<string, uint>(StringComparer.Ordinal);
        for (var i = 0; i < tokens.Length; i++) idByToken.TryAdd(tokens[i], entries[i].Id);
        return new MatterServiceAreaMap(tokens, idByToken);
    }

    private static void DisambiguateById(string[] tokens, IReadOnlyList<(uint Id, string? Name)> entries)
    {
        for (var pass = 0; pass < DisambiguationPasses; pass++)
        {
            var duplicated = DuplicatedTokens(tokens);
            if (duplicated.Count == 0) break;
            for (var i = 0; i < tokens.Length; i++)
            {
                if (duplicated.Contains(tokens[i])) tokens[i] = $"{tokens[i]} ({entries[i].Id})";
            }
        }
    }

    private static void FallBackToGeneratedNames(string[] tokens, IReadOnlyList<(uint Id, string? Name)> entries)
    {
        var unsettled = DuplicatedTokens(tokens);
        if (unsettled.Count == 0) return;

        var taken = new HashSet<string>(tokens.Where(t => !unsettled.Contains(t)), StringComparer.Ordinal);
        for (var i = 0; i < tokens.Length; i++)
        {
            if (!unsettled.Contains(tokens[i])) continue;

            var fallback = $"Area {entries[i].Id}";
            while (!taken.Add(fallback)) fallback = $"{fallback} #{entries[i].Id}";
            tokens[i] = fallback;
        }
    }

    private static HashSet<string> DuplicatedTokens(string[] tokens)
        => tokens.GroupBy(t => t).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();

    public static IReadOnlyList<uint>? ReadSelectedAreaIds(string? serviceAreaJson)
    {
        var attribute = ReadAttribute(serviceAreaJson, AttrSelectedAreas);
        return SelectedAreaIdsOf(attribute);
    }

    public static IReadOnlyList<uint>? ReadSelectedAreaIds(JsonElement serviceArea) =>
        SelectedAreaIdsOf(ReadAttribute(serviceArea, AttrSelectedAreas));

    private static List<uint>? SelectedAreaIdsOf(JsonElement? attribute)
    {
        if (attribute is not { ValueKind: JsonValueKind.Array } list) return null;

        var ids = new List<uint>();
        foreach (var element in list.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Number || !element.TryGetUInt32(out var id)) return null;
            ids.Add(id);
        }

        return ids;
    }

    public static uint? ReadCurrentAreaId(string? serviceAreaJson) =>
        CurrentAreaIdOf(ReadAttribute(serviceAreaJson, AttrCurrentArea));

    public static uint? ReadCurrentAreaId(JsonElement serviceArea) =>
        CurrentAreaIdOf(ReadAttribute(serviceArea, AttrCurrentArea));

    private static uint? CurrentAreaIdOf(JsonElement? attribute)
    {
        return attribute is { ValueKind: JsonValueKind.Number } number && number.TryGetUInt32(out var id)
            ? id
            : null;
    }

    private static readonly string[] SelectAreasStatusNames =
        ["Success", "UnsupportedArea", "InvalidInMode", "InvalidSet"];

    public static string? ReadSelectAreasFailure(string? responseJson)
    {
        var status = ReadAttribute(responseJson, "0");
        if (status is not { ValueKind: JsonValueKind.Number } number || !number.TryGetInt32(out var code))
        {
            return null;
        }

        if (code == 0) return null;

        var name = code > 0 && code < SelectAreasStatusNames.Length
            ? SelectAreasStatusNames[code]
            : $"status {code}";
        var text = ReadAttribute(responseJson, "1");
        return text is { ValueKind: JsonValueKind.String } && text.Value.GetString() is { Length: > 0 } detail
            ? $"{name}: {detail}"
            : name;
    }

    private static JsonElement? ReadAttribute(string? json, string key)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;

        try
        {
            using var document = MatterStateTranslator.ParseCounted(json);
            return ReadAttribute(document.RootElement, key)?.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static JsonElement? ReadAttribute(JsonElement root, string key) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(key, out var attribute) ? attribute : null;

    private static List<(uint Id, string? Name)> ParseEntries(JsonElement root)
    {
        var entries = new List<(uint, string?)>();
        if (root.ValueKind != JsonValueKind.Object) return entries;
        if (!root.TryGetProperty(AttrSupportedAreas, out var list)) return entries;
        if (list.ValueKind != JsonValueKind.Array) return entries;

        foreach (var area in list.EnumerateArray())
        {
            if (area.ValueKind != JsonValueKind.Object) continue;
            if (!area.TryGetProperty(AreaFieldAreaId, out var id)) continue;
            if (id.ValueKind != JsonValueKind.Number || !id.TryGetUInt32(out var areaId)) continue;
            var name = ReadLocationName(area);
            var seen = entries.FindIndex(e => e.Item1 == areaId);
            if (seen < 0) entries.Add((areaId, name));
            else if (entries[seen].Item2 is null && name is not null) entries[seen] = (areaId, name);
        }

        return entries;
    }

    private static string? ReadLocationName(JsonElement area)
    {
        if (!area.TryGetProperty(AreaFieldAreaInfo, out var info) || info.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (!info.TryGetProperty(AreaInfoFieldLocation, out var location) ||
            location.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (!location.TryGetProperty(LocationFieldName, out var name) || name.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var raw = name.GetString();
        var text = raw is null
            ? null
            : new string([.. raw.Select(c => char.IsControl(c) ? ' ' : c)]).Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }
}

public sealed class MatterServiceAreaMap(IReadOnlyList<string> tokens, IReadOnlyDictionary<string, uint> idByToken)
{
    public static MatterServiceAreaMap Empty { get; } = new([], new Dictionary<string, uint>(StringComparer.Ordinal));

    public IReadOnlyList<string> Tokens { get; } = tokens;

    public uint? IdFor(string token) => idByToken.TryGetValue(token, out var id) ? id : null;

    public string? TokenFor(uint id) => Tokens.FirstOrDefault(token => idByToken[token] == id);

    public IReadOnlyList<string>? TokensFor(IReadOnlyList<uint> selected)
    {
        ArgumentNullException.ThrowIfNull(selected);
        if (selected.Count == 0) return [];

        var named = Tokens.Where(token => selected.Contains(idByToken[token])).ToArray();

        return named.Length == 0 ? null : named;
    }

    public IReadOnlyList<uint>? IdsFor(IReadOnlyCollection<string> chosen)
    {
        ArgumentNullException.ThrowIfNull(chosen);
        if (chosen.Count == 0) return [];

        var wanted = new HashSet<string>(chosen, StringComparer.Ordinal);
        var ids = Tokens.Where(wanted.Contains).Select(token => idByToken[token]).ToArray();
        return ids.Length == wanted.Count ? ids : null;
    }
}
