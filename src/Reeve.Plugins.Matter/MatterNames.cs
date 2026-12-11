using System.Text;

namespace Reeve.Plugins.Matter;

internal static class MatterNames
{
    public static string Humanize(string name)
    {
        if (name.Length == 0) return name;

        var words = SplitWords(name);
        var text = new StringBuilder();
        for (var i = 0; i < words.Count; i++)
        {
            if (i > 0) text.Append(' ');
            AppendWord(text, words[i], i == 0);
        }
        return text.ToString();
    }

    private static List<string> SplitWords(string name)
    {
        var words = new List<string>();
        var start = 0;
        for (var i = 1; i < name.Length; i++)
        {
            if (!IsWordBoundary(name, i)) continue;
            words.Add(name[start..i]);
            start = i;
        }
        words.Add(name[start..]);
        return words;
    }

    private static bool IsWordBoundary(string name, int i)
    {
        var previous = name[i - 1];
        var current = name[i];
        return ((char.IsLower(previous) || char.IsDigit(previous)) && char.IsUpper(current))
            || (char.IsUpper(previous) && char.IsUpper(current) && i + 1 < name.Length && char.IsLower(name[i + 1]));
    }

    private static void AppendWord(StringBuilder text, string word, bool first)
    {
        var acronym = word.Length > 1 && word.All(c => !char.IsLower(c));
        if (acronym) text.Append(word);
        else if (first) text.Append(char.ToUpperInvariant(word[0])).Append(word, 1, word.Length - 1);
        else text.Append(char.ToLowerInvariant(word[0])).Append(word, 1, word.Length - 1);
    }
}
