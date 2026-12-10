using System.Collections.Concurrent;
using Reeve.PluginAbstractions.Configuration;

namespace Reeve.Plugins.Matter;

internal sealed class MatterCommissioningRuns(Func<DateTimeOffset>? now = null)
{
    private readonly Func<DateTimeOffset> _now = now ?? (() => DateTimeOffset.UtcNow);

    internal static readonly TimeSpan Retention = TimeSpan.FromMinutes(10);

    private sealed class Run
    {
        public Lazy<Task<ConfigFlowResult>> Work { get; set; } = null!;

        public CancellationTokenSource? Stop { get; init; }

        public Guid? Owner { get; init; }

        private long _lastPolledTicks;

        private string? _stopReason;

        public long LastPolledTicks => Volatile.Read(ref _lastPolledTicks);

        public string? StopReason => Volatile.Read(ref _stopReason);

        public void MarkPolled(DateTimeOffset at) => Volatile.Write(ref _lastPolledTicks, at.UtcTicks);

        public void RequestStop(string reason)
        {
            if (Interlocked.CompareExchange(ref _stopReason, reason, null) is not null) return;
            try { Stop?.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        private long _completedAtTicks;

        private int _reported;

        public long CompletedAtTicks => Volatile.Read(ref _completedAtTicks);

        public bool Reported => Volatile.Read(ref _reported) != 0;

        public void MarkReported() => Volatile.Write(ref _reported, 1);

        public void MarkCompleted(DateTimeOffset at) => Volatile.Write(ref _completedAtTicks, at.UtcTicks);
    }

    private readonly ConcurrentDictionary<string, Run> _runs = new();

    private readonly ConcurrentDictionary<string, long> _endedFlows = new();

    internal void MarkFlowEnded(string flowId) => _endedFlows.TryAdd(flowId, _now().UtcTicks);

    internal bool WasFlowEnded(string flowId) => _endedFlows.ContainsKey(flowId);

    public Task<ConfigFlowResult>? Find(string flowId)
    {
        Prune(keep: flowId);
        return _runs.TryGetValue(flowId, out var run) ? run.Work.Value : null;
    }

    public bool HasRunWithin(TimeSpan grace)
    {
        var utcNow = _now();
        foreach (var run in _runs.Values)
        {
            var completed = run.CompletedAtTicks;
            if (completed == 0) return true;
            if (!run.Reported && utcNow.UtcTicks - completed <= grace.Ticks) return true;
        }
        return false;
    }

    internal bool Has(string flowId) => _runs.ContainsKey(flowId);

    internal bool HasEnded(string flowId) => _runs.TryGetValue(flowId, out var run) && run.CompletedAtTicks != 0;

    public void MarkReported(string flowId)
    {
        if (_runs.TryGetValue(flowId, out var run)) run.MarkReported();
    }

    public Task<ConfigFlowResult> GetOrStart(string flowId, Func<Task<ConfigFlowResult>> start)
    {
        Prune(keep: flowId);

        var run = _runs.GetOrAdd(flowId, _ => NewRun(_ => start(), stop: null));
        return run.Work.Value;
    }

    public Task<ConfigFlowResult> GetOrStart(
        string flowId, Guid owner, Func<CancellationToken, Task<ConfigFlowResult>> start)
    {
        Prune(keep: flowId);

        var run = _runs.GetOrAdd(flowId, _ => NewRun(start, new CancellationTokenSource(), owner));
        run.MarkPolled(_now());
        if (WasFlowEnded(flowId)) run.RequestStop(MatterCommissionActionFlow.StopAborted);
        return run.Work.Value;
    }

    public void NotePolled(string flowId)
    {
        if (_runs.TryGetValue(flowId, out var run)) run.MarkPolled(_now());
    }

    public TimeSpan? IdleFor(string flowId)
    {
        if (!_runs.TryGetValue(flowId, out var run) || run.CompletedAtTicks != 0 || run.LastPolledTicks == 0) return null;
        return _now() - new DateTimeOffset(run.LastPolledTicks, TimeSpan.Zero);
    }

    public void RequestStop(string flowId, string reason)
    {
        if (_runs.TryGetValue(flowId, out var run) && run.CompletedAtTicks == 0) run.RequestStop(reason);
    }

    public void RequestStopOthers(string keepFlowId, Guid owner, string reason)
    {
        foreach (var (flowId, run) in _runs)
        {
            if (string.Equals(flowId, keepFlowId, StringComparison.Ordinal) || run.CompletedAtTicks != 0) continue;
            if (run.Owner != owner) continue;
            run.RequestStop(reason);
        }
    }

    public string? StopReasonOf(string flowId) => _runs.TryGetValue(flowId, out var run) ? run.StopReason : null;

    private Run NewRun(Func<CancellationToken, Task<ConfigFlowResult>> start, CancellationTokenSource? stop, Guid? owner = null)
    {
        var run = new Run { Stop = stop, Owner = owner };

        run.Work = new Lazy<Task<ConfigFlowResult>>(
            () => Stamp(start(stop?.Token ?? CancellationToken.None), run),
            LazyThreadSafetyMode.ExecutionAndPublication);
        return run;
    }

    private async Task<ConfigFlowResult> Stamp(Task<ConfigFlowResult> work, Run run)
    {
        try { return await work.ConfigureAwait(false); }
        finally
        {
            run.MarkCompleted(_now());
            run.Stop?.Dispose();
        }
    }

    private void Prune(string keep)
    {
        var utcNow = _now();
        foreach (var (flowId, endedAt) in _endedFlows)
            if (utcNow.UtcTicks - endedAt > Retention.Ticks) _endedFlows.TryRemove(flowId, out _);
        foreach (var (flowId, run) in _runs)
        {
            if (string.Equals(flowId, keep, StringComparison.Ordinal)) continue;
            var completed = run.CompletedAtTicks;
            if (completed != 0 && utcNow.UtcTicks - completed > Retention.Ticks) _runs.TryRemove(flowId, out _);
        }
    }
}
