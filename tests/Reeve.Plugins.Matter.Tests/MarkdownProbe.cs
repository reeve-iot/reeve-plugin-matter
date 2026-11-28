using System.Text.RegularExpressions;

namespace Reeve.Plugins.Matter.Tests;

internal static partial class MarkdownProbe
{
    [GeneratedRegex("(?<!`)(`+)(?!`)(.+?)(?<!`)\\1(?!`)", RegexOptions.Singleline)]
    private static partial Regex CodeSpan();

    public static string OutsideCodeSpans(string markdown) => CodeSpan().Replace(markdown, string.Empty);
}
