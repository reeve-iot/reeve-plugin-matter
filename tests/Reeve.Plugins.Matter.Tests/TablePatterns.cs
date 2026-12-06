using System.Text.RegularExpressions;

namespace Reeve.Plugins.Matter.Tests;

internal static partial class TablePatterns
{
    [GeneratedRegex(@"(?<!\\)\|")]
    internal static partial Regex UnescapedPipe();

    [GeneratedRegex(@"and (\d+) more values")]
    internal static partial Regex MoreValues();
}
