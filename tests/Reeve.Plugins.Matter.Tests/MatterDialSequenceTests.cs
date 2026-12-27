using AwesomeAssertions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterDialSequenceTests
{
    private static List<int> Replay(params DialSignal[] signals)
    {
        int? reported = null;
        var steps = new List<int>();
        foreach (var signal in signals)
        {
            var advance = MatterDialSequence.Advance(reported, signal);
            reported = advance.Reported;
            if (advance.Steps is { } moved) steps.Add(moved);
        }

        return steps;
    }

    private static DialSignal Press() => new DialSignal.Pressed();

    private static DialSignal Ongoing(int count) => new DialSignal.Counting(count);

    private static DialSignal Complete(int count) => new DialSignal.Completed(count);

    [Fact]
    public void A_turn_reports_every_step_once()
    {
        Replay(Press(), Press(), Ongoing(2), Press(), Ongoing(3), Complete(3)).Should().Equal(1, 1, 1);
    }

    [Fact]
    public void Complete_reports_the_steps_Ongoing_did_not()
    {
        Replay(Press(), Ongoing(2), Complete(5)).Should().Equal(1, 1, 3);
    }

    [Fact]
    public void A_repeated_count_reports_nothing()
    {
        Replay(Press(), Ongoing(2), Ongoing(2), Complete(2)).Should().Equal(1, 1);
    }

    [Fact]
    public void Complete_with_zero_closes_the_sequence_without_steps()
    {
        Replay(Press(), Complete(0), Press()).Should().Equal(1, 1);
    }

    [Fact]
    public void A_sequence_following_a_lost_Complete_recovers_its_own_count()
    {
        Replay(Press(), Ongoing(5), Press(), Ongoing(2), Complete(2)).Should().Equal(1, 4, 2);
    }

    [Fact]
    public void A_full_sequence_is_followed_at_once_by_the_next()
    {
        Replay(Press(), Ongoing(17), Complete(18), Press(), Ongoing(2)).Should().Equal(1, 16, 1, 1, 1);
    }

    [Fact]
    public void Complete_without_a_seen_start_reports_the_total()
    {
        Replay(Complete(3)).Should().Equal(3);
    }
}
