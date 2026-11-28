using System.Text;

namespace Reeve.Plugins.Matter;

internal static class MatterNames
{
    public static string Humanize(string name)
    {
        if (name.Length == 0) return name;

        var words = new List<string>();
        var start = 0;
        for (var i = 1; i < name.Length; i++)
        {
            var previous = name[i - 1];
            var current = name[i];
            var boundary =
                ((char.IsLower(previous) || char.IsDigit(previous)) && char.IsUpper(current))
                || (char.IsUpper(previous) && char.IsUpper(current) && i + 1 < name.Length && char.IsLower(name[i + 1]));
            if (!boundary) continue;
            words.Add(name[start..i]);
            start = i;
        }
        words.Add(name[start..]);

        var text = new StringBuilder();
        for (var i = 0; i < words.Count; i++)
        {
            if (i > 0) text.Append(' ');
            var word = words[i];
            var acronym = word.Length > 1 && word.All(c => !char.IsLower(c));
            if (acronym) text.Append(word);
            else if (i == 0) text.Append(char.ToUpperInvariant(word[0])).Append(word, 1, word.Length - 1);
            else text.Append(char.ToLowerInvariant(word[0])).Append(word, 1, word.Length - 1);
        }
        return text.ToString();
    }
}
