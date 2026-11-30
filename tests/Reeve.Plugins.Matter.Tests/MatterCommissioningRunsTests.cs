using AwesomeAssertions;
using Xunit;
using Reeve.PluginAbstractions.Configuration;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterCommissioningRunsTests
{
    private static Task<ConfigFlowResult> Finished() =>
        Task.FromResult<ConfigFlowResult>(new ConfigFlowResult.Finish(new Dictionary<string, object?>()));

    [Fact]
    public void A_run_is_started_once_however_many_polls_arrive()
    {
        var runs = new MatterCommissioningRuns();
        var starts = 0;

        for (var i = 0; i < 50; i++)
        {
            runs.GetOrStart("flow-a", () =>
            {
                Interlocked.Increment(ref starts);
                return Finished();
            });
        }

        starts.Should().Be(1, "the device is paired by the first poll and reported to all the rest");
    }

    [Fact]
    public async Task Concurrent_first_polls_start_exactly_one_run()
    {
        var runs = new MatterCommissioningRuns();
        var starts = 0;
        var gate = new ManualResetEventSlim(false);

        var racers = Enumerable.Range(0, 32).Select(_ => Task.Run(() =>
        {
            gate.Wait();
            return runs.GetOrStart("flow-race", () =>
            {
                Interlocked.Increment(ref starts);
                return Finished();
            });
        })).ToArray();

        gate.Set();
        var results = await Task.WhenAll(racers);

        Volatile.Read(ref starts).Should().Be(1, "only one pairing may ever be dispatched for one flow");
        results.Should().NotBeEmpty().And.OnlyContain(r => ReferenceEquals(r, results[0]));
    }

    [Fact]
    public void Different_flows_do_not_share_a_run()
    {
        var runs = new MatterCommissioningRuns();
        var starts = 0;

        foreach (var flowId in new[] { "flow-a", "flow-b" })
        {
            runs.GetOrStart(flowId, () =>
            {
                Interlocked.Increment(ref starts);
                return Finished();
            });
        }

        starts.Should().Be(2, "a second commissioning must never be answered by the first one's result");
    }

    [Fact]
    public void A_finished_run_is_remembered_for_the_whole_retention_window()
    {
        var clock = DateTimeOffset.UnixEpoch;
        var runs = new MatterCommissioningRuns(() => clock);
        var starts = 0;

        Task<ConfigFlowResult> Start() => runs.GetOrStart("flow-a", () =>
        {
            Interlocked.Increment(ref starts);
            return Finished();
        });

        Start();
        clock += TimeSpan.FromMinutes(9);
        Start();

        starts.Should().Be(1, "a device paired nine minutes ago must not be paired again by a late poll");
    }

    [Fact]
    public void The_flow_being_polled_is_never_pruned_however_old_it_is()
    {
        var clock = DateTimeOffset.UnixEpoch;
        var runs = new MatterCommissioningRuns(() => clock);
        var starts = 0;

        Task<ConfigFlowResult> Start() => runs.GetOrStart("flow-a", () =>
        {
            Interlocked.Increment(ref starts);
            return Finished();
        });

        Start();
        clock += TimeSpan.FromHours(3);
        Start();

        starts.Should().Be(1, "the flow being asked about is the one entry a poll must never drop");
    }

    [Fact]
    public void An_abandoned_flow_is_forgotten_once_another_flow_polls_past_retention()
    {
        var clock = DateTimeOffset.UnixEpoch;
        var runs = new MatterCommissioningRuns(() => clock);
        var abandonedStarts = 0;

        Task<ConfigFlowResult> Abandoned() => runs.GetOrStart("flow-abandoned", () =>
        {
            Interlocked.Increment(ref abandonedStarts);
            return Finished();
        });

        Abandoned();
        clock += TimeSpan.FromMinutes(11);
        runs.GetOrStart("flow-other", Finished);
        Abandoned();

        abandonedStarts.Should().Be(2, "past retention the entry is released rather than kept for the instance's life");
    }

    [Fact]
    public void A_newer_run_stops_only_the_earlier_runs_of_its_own_owner()
    {
        var runs = new MatterCommissioningRuns();
        var me = Guid.NewGuid();
        var someoneElse = Guid.NewGuid();
        var neverEnds = new TaskCompletionSource<ConfigFlowResult>();
        runs.GetOrStart("mine-before", me, _ => neverEnds.Task);
        runs.GetOrStart("theirs", someoneElse, _ => neverEnds.Task);
        runs.GetOrStart("mine-now", me, _ => neverEnds.Task);

        runs.RequestStopOthers("mine-now", me, "superseded");

        runs.StopReasonOf("mine-before").Should().Be("superseded");
        runs.StopReasonOf("theirs").Should().BeNull();
        runs.StopReasonOf("mine-now").Should().BeNull();
    }

    [Fact]
    public async Task A_result_a_poll_can_see_belongs_to_a_run_that_has_already_stamped_its_end()
    {
        var armed = false;
        var reached = new ManualResetEventSlim(false);
        var release = new ManualResetEventSlim(false);
        var runs = new MatterCommissioningRuns(() =>
        {
            if (!Volatile.Read(ref armed)) return DateTimeOffset.UtcNow;
            Volatile.Write(ref armed, false);
            reached.Set();
            release.Wait(TimeSpan.FromSeconds(10));
            return DateTimeOffset.UtcNow;
        });
        var work = new TaskCompletionSource<ConfigFlowResult>();
        var task = runs.GetOrStart("flow-end", () => work.Task);
        Volatile.Write(ref armed, true);

        var finishing = Task.Run(() => work.SetResult(new ConfigFlowResult.Finish(new Dictionary<string, object?>())));
        try
        {
            reached.Wait(TimeSpan.FromSeconds(10)).Should().BeTrue("the run was finishing");

            (!task.IsCompleted || runs.HasEnded("flow-end")).Should().BeTrue("the run is stamped before its result is visible");
        }
        finally { release.Set(); }
        await finishing;
        runs.HasEnded("flow-end").Should().BeTrue();
    }
}
