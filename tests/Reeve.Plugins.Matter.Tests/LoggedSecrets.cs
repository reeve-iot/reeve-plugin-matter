using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.Extensions.Logging;
using Xunit.v3;
using Xunit.Sdk;

[assembly: Reeve.Plugins.Matter.Tests.FailOnLoggedSecret]

namespace Reeve.Plugins.Matter.Tests;

internal sealed class NullLogger : ILogger
{
    public static readonly NullLogger Instance = new();

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull
    {
        LoggedSecrets.Check(state);
        return null;
    }

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        LoggedSecrets.Check(state);
}

internal static class LoggedSecrets
{
    private static readonly AsyncLocal<ConcurrentQueue<string>?> Found = new();

    public static void BeginTest() => Found.Value = new ConcurrentQueue<string>();

    public static void Check<TState>(TState state)
    {
        var finding = Find(state);
        if (finding is null) return;
        finding += Environment.NewLine + string.Join(Environment.NewLine, new System.Diagnostics.StackTrace(1, true).ToString().Split('\n').Take(6));
        Found.Value?.Enqueue(finding);
        throw new XunitException(finding);
    }

    public static string? Find(object? state)
    {
        var structured = state as IEnumerable<KeyValuePair<string, object?>>;
        var why = (structured is null ? [state] : structured.Select(p => p.Value)).Select(Describe).FirstOrDefault(d => d is not null);
        var template = structured?.FirstOrDefault(p => p.Key == "{OriginalFormat}").Value;
        return why is null ? null : $"{why} (in the log call \"{template}\")";
    }

    public static string[] Drain()
    {
        var all = new List<string>();
        while (Found.Value is { } queue && queue.TryDequeue(out var finding)) all.Add(finding);
        return [.. all];
    }

    private static string? Describe(object? value) => value switch
    {
        byte[] or ReadOnlyMemory<byte> or Memory<byte> or ArraySegment<byte> or IEnumerable<byte> => "a log argument is a byte sequence; log its length, never the bytes",
        string text when LooksLikeEncodedBytes(text) => "a log argument is a base64 or hex rendering of bytes; log its length, never the text",
        _ => null,
    };

    private static bool LooksLikeEncodedBytes(string text)
    {
        if (text.Length >= 32 && text.Length % 2 == 0 && text.All(Uri.IsHexDigit)) return true;
        if (text.Length < 24 || text.Length % 4 != 0 || text.Any(char.IsWhiteSpace) || !Convert.TryFromBase64String(text, new byte[text.Length], out _)) return false;
        return text.Any(c => c is '+' or '/' or '=') || (text.Any(char.IsDigit) && text.Any(char.IsUpper) && text.Any(char.IsLower));
    }
}

[AttributeUsage(AttributeTargets.Assembly)]
internal sealed class FailOnLoggedSecretAttribute : BeforeAfterTestAttribute
{
    public override void Before(MethodInfo methodUnderTest, IXunitTest test) => LoggedSecrets.BeginTest();

    public override void After(MethodInfo methodUnderTest, IXunitTest test)
    {
        var found = LoggedSecrets.Drain();
        if (found.Length > 0) throw new XunitException(string.Join(Environment.NewLine, found));
    }
}
