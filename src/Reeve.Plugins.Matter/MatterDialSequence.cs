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
    Released = 0,
    Opened = 1,
    Repressed = 2,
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
        DialSignal.Completed(var count) => new DialAdvance(null, count > 0 ? NewSteps(state, count) : null),
        _ => new DialAdvance(state, null),
    };

    private static DialAdvance Press(DialState? state) => state is { } open
        ? new DialAdvance(open with { Phase = DialPhase.Repressed }, null)
        : new DialAdvance(new DialState(DialPhase.Opened, 1), 1);

    private static DialAdvance Release(DialState? state) => state switch
    {
        { Phase: DialPhase.Opened } opened => new DialAdvance(opened with { Phase = DialPhase.Released }, null),
        { Phase: DialPhase.Repressed } => new DialAdvance(new DialState(DialPhase.Released, 1), 1),
        _ => new DialAdvance(state, null),
    };

    private static DialAdvance Count(DialState? state, int count)
    {
        if (count <= 0) return new DialAdvance(state, null);

        var steps = state is { Phase: DialPhase.Opened } ? null : NewSteps(state, count);
        return new DialAdvance(new DialState(DialPhase.Released, count), steps);
    }

    private static int? NewSteps(DialState? state, int count)
    {
        var already = state is { } open && open.Reported <= count ? open.Reported : 0;
        return count > already ? count - already : null;
    }
}
