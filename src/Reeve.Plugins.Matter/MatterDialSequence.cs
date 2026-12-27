namespace Reeve.Plugins.Matter;

internal abstract record DialSignal
{
    private DialSignal() { }

    public sealed record Pressed : DialSignal;

    public sealed record Released : DialSignal;

    public sealed record Counting(int Count) : DialSignal;

    public sealed record Completed(int Count) : DialSignal;
}

internal enum DialPhase
{
    Open = 0,
    Repressed = 1,
    Uncounted = 2,
}

internal readonly record struct DialState(DialPhase Phase, int Reported);

internal readonly record struct DialAdvance(DialState? Next, int? Steps);

internal static class MatterDialSequence
{
    public static DialAdvance Advance(DialState? state, DialSignal signal) => signal switch
    {
        DialSignal.Pressed => Press(state),
        DialSignal.Released => Release(state),
        DialSignal.Counting(var count) => Count(state, count),
        DialSignal.Completed(var count) => Complete(state, count),
        _ => new DialAdvance(state, null),
    };

    private static DialAdvance Press(DialState? state) => state switch
    {
        null => Begin(DialPhase.Open),
        { Phase: DialPhase.Uncounted } => Begin(DialPhase.Repressed),
        { } open => new DialAdvance(open with { Phase = DialPhase.Repressed }, null),
    };

    private static DialAdvance Begin(DialPhase phase) => new(new DialState(phase, 1), 1);

    private static DialAdvance Release(DialState? state) => state is { Phase: DialPhase.Repressed } pressed
        ? new DialAdvance(pressed with { Phase = DialPhase.Uncounted }, null)
        : new DialAdvance(state, null);

    private static DialAdvance Count(DialState? state, int count) => count > 0
        ? new DialAdvance(new DialState(DialPhase.Open, count), NewSteps(state, count))
        : new DialAdvance(state, null);

    private static DialAdvance Complete(DialState? state, int count) => (state, count) switch
    {
        ({ Phase: DialPhase.Uncounted }, 1) => new DialAdvance(null, 1),
        (_, > 0) => new DialAdvance(null, NewSteps(state, count)),
        _ => new DialAdvance(null, null),
    };

    private static int? NewSteps(DialState? state, int count)
    {
        var already = state is { } open && open.Reported <= count ? open.Reported : 0;
        return count > already ? count - already : null;
    }
}
