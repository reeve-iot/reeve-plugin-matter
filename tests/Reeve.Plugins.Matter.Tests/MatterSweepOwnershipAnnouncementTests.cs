using AwesomeAssertions;
using Microsoft.Extensions.Logging;
using Reeve.Adapters.Protocol;
using Reeve.PluginAbstractions;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterSweepOwnershipAnnouncementTests
{
    [Fact]
    public async Task Losing_the_session_is_announced_once_no_matter_how_many_polls_follow()
    {
        var (harness, log) = Plugin(WorkloadSessionOwnership.Remote);

        for (var tick = 0; tick < 10; tick++)
            await harness.Plugin.PollOnceAsync(CancellationToken.None);

        log.Lines(LogLevel.Information).Should().HaveCount(1,
            "ten polls is 7.5 minutes; a line per tick would bury the fabric's real events under a fact "
            + "that has not changed since the first one");
        log.Lines(LogLevel.Information)[0].Should().Contain("held by a PEER");
    }

    [Fact]
    public async Task Inheriting_the_session_is_announced_too()
    {
        var (harness, log) = Plugin(WorkloadSessionOwnership.Remote);
        await harness.Plugin.PollOnceAsync(CancellationToken.None);

        harness.Sender.Ownership = WorkloadSessionOwnership.Local;
        await harness.Plugin.PollOnceAsync(CancellationToken.None);
        await harness.Plugin.PollOnceAsync(CancellationToken.None);

        var lines = log.Lines(LogLevel.Information);
        lines.Should().HaveCount(2, "one line per edge, and the return is an edge");
        lines[1].Should().Contain("now drives the fleet-wide sweep",
            "the replica that INHERITS the socket is the one an operator is looking for when devices stop "
            + "settling, and its silence is what made the handover invisible");
    }

    [Fact]
    public async Task A_replica_that_never_loses_the_session_still_says_so_once()
    {
        var (harness, log) = Plugin(WorkloadSessionOwnership.Local);

        await harness.Plugin.PollOnceAsync(CancellationToken.None);
        await harness.Plugin.PollOnceAsync(CancellationToken.None);

        log.Lines(LogLevel.Information).Should().ContainSingle(
            "without a line for the ordinary case, a log with no ownership lines at all is ambiguous "
            + "between 'this replica owns it' and 'nothing was announced'");
    }

    private static (Harness Harness, LevelRecordingLogger Log) Plugin(WorkloadSessionOwnership ownership)
    {
        var log = new LevelRecordingLogger();
        var harness = MatterStateHarness.CreateWithLogger(log);
        var sender = new MutableOwnershipSender { Ownership = ownership };
        MatterPluginTestSeam.InjectCommandSender(harness.Plugin, sender);
        return (new Harness(harness.Plugin, sender), log);
    }

    private sealed record Harness(MatterPlugin Plugin, MutableOwnershipSender Sender)
    {
        public WorkloadSessionOwnership Ownership
        {
            set => Sender.Ownership = value;
        }
    }

    private sealed class MutableOwnershipSender : IWorkloadCommandSender
    {
        public WorkloadSessionOwnership Ownership { get; set; } = WorkloadSessionOwnership.Local;

        public ValueTask<WorkloadSessionOwnership> GetSessionOwnershipAsync(string workloadId, CancellationToken ct = default)
            => ValueTask.FromResult(Ownership);

        public ValueTask<WorkloadCommandDispatch> SendAdapterCommandAsync(string workloadId, AdapterCommand command, CancellationToken ct = default)
            => ValueTask.FromResult(new WorkloadCommandDispatch(WorkloadCommandDispatchOutcome.NoSession, 0, 0, 0));

        public Task<WorkloadCommandAwaitResult> SendAdapterCommandAndAwaitAsync(string workloadId, AdapterCommand command, TimeSpan timeout, CancellationToken ct = default)
            => Task.FromResult(new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.Timeout, null!));
    }

    private sealed class LevelRecordingLogger : ILogger
    {
        private readonly List<(LogLevel Level, string Message)> _entries = new();
        private readonly object _gate = new();

        public IReadOnlyList<string> Lines(LogLevel level)
        {
            lock (_gate)
                return _entries
                    .Where(e => e.Level == level
                                && (e.Message.Contains("held by a PEER")
                                    || e.Message.Contains("now drives the fleet-wide sweep")))
                    .Select(e => e.Message)
                    .ToList();
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            LoggedSecrets.Check(state);
            lock (_gate)
                _entries.Add((logLevel, formatter(state, exception)));
        }
    }
}
