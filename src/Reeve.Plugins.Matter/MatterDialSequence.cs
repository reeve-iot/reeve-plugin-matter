namespace Reeve.Plugins.Matter;

internal abstract record DialSignal
{
    private DialSignal() { }

    public sealed record Pressed : DialSignal;

    public sealed record Counting(int Count) : DialSignal;

    public sealed record Completed(int Count) : DialSignal;
}

internal readonly record struct DialAdvance(int? Reported, int? Steps);

internal static class MatterDialSequence
{
    public static DialAdvance Advance(int? reported, DialSignal signal) => signal switch
    {
        DialSignal.Pressed => reported is null ? new DialAdvance(1, 1) : new DialAdvance(reported, null),
        DialSignal.Counting(var count) => count > 0
            ? new DialAdvance(count, NewSteps(reported, count))
            : new DialAdvance(reported, null),
        DialSignal.Completed(var count) => new DialAdvance(null, count > 0 ? NewSteps(reported, count) : null),
        _ => new DialAdvance(reported, null),
    };

    private static int? NewSteps(int? reported, int count)
    {
        var already = reported is { } known && known <= count ? known : 0;
        return count > already ? count - already : null;
    }
}
