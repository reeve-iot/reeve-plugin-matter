using AwesomeAssertions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterDialSequenceTests
{
    private static List<int> Replay(params DialSignal[] signals)
    {
        DialState? state = null;
        var steps = new List<int>();
        foreach (var signal in signals)
        {
            var advance = MatterDialSequence.Advance(state, signal);
            state = advance.Next;
            if (advance.Steps is { } moved) steps.Add(moved);
        }

        return steps;
    }

    private static DialSignal Press() => new DialSignal.Pressed();

    private static DialSignal Release() => new DialSignal.Released();

    private static DialSignal Ongoing(int count) => new DialSignal.Counting(count);

    private static DialSignal Complete(int count) => new DialSignal.Completed(count);

    private static IEnumerable<DialSignal> Turn(int steps)
    {
        yield return Press();
        yield return Release();
        for (var count = 2; count <= steps; count++)
        {
            yield return Press();
            yield return Ongoing(count);
            yield return Release();
        }

        yield return Complete(steps);
    }

    private static IEnumerable<DialSignal> TurnWithReleaseBeforeCount(int steps)
    {
        yield return Press();
        yield return Release();
        for (var count = 2; count <= steps; count++)
        {
            yield return Press();
            yield return Release();
            yield return Ongoing(count);
        }

        yield return Complete(steps);
    }

    [Fact]
    public void A_turn_reports_every_step_once()
    {
        Replay([.. Turn(5)]).Should().Equal(1, 1, 1, 1, 1);
    }

    [Fact]
    public void A_single_step_is_reported_once()
    {
        Replay([.. Turn(1)]).Should().Equal(1);
    }

    [Fact]
    public void A_batched_first_burst_is_reported_in_full()
    {
        Replay(Press(), Ongoing(4), Release(), Complete(4)).Should().Equal(1, 3);
    }

    [Fact]
    public void A_turn_that_releases_before_counting_reports_every_step_once()
    {
        Replay([.. TurnWithReleaseBeforeCount(5)]).Should().Equal(1, 1, 1, 1, 1);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(8)]
    public void The_turn_after_a_lost_Complete_reports_its_own_total(int steps)
    {
        var lost = Turn(5).SkipLast(1).ToArray();

        var after = Replay([.. lost, .. Turn(steps)]).Skip(Replay(lost).Count);

        after.Sum().Should().Be(steps);
    }

    [Fact]
    public void An_eighteen_step_turn_is_followed_at_once_by_the_next()
    {
        Replay([.. Turn(18), .. Turn(3)]).Should().Equal(Enumerable.Repeat(1, 21));
    }

    [Fact]
    public void Complete_reports_the_steps_Ongoing_did_not()
    {
        Replay(Press(), Release(), Press(), Ongoing(2), Release(), Complete(5)).Should().Equal(1, 1, 3);
    }

    [Fact]
    public void A_repeated_count_reports_nothing()
    {
        Replay(Press(), Release(), Press(), Ongoing(2), Ongoing(2), Release(), Complete(2)).Should().Equal(1, 1);
    }

    [Fact]
    public void Complete_with_zero_closes_the_sequence_without_steps()
    {
        Replay(Press(), Complete(0), Press()).Should().Equal(1, 1);
    }

    [Fact]
    public void Complete_without_a_seen_start_reports_the_total()
    {
        Replay(Complete(3)).Should().Equal(3);
    }
}
