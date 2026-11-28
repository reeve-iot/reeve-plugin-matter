namespace Reeve.Plugins.Matter;

internal sealed class MatterLatchedIssue(string code)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool? _applied;
    private volatile bool _desired;

    public string Code { get; } = code;

    public void Want(bool desired) => _desired = desired;

    public void Forget()
    {
        _gate.Wait();
        try { _applied = null; }
        finally { _gate.Release(); }
    }

    public async Task ReconcileAsync(Func<Task> raise, Func<Task> clear)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var desired = _desired;
            if (_applied == desired) return;
            await (desired ? raise() : clear()).ConfigureAwait(false);
            _applied = desired;
        }
        finally { _gate.Release(); }
    }
}
