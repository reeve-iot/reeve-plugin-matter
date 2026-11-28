namespace Reeve.Plugins.Matter;

public sealed partial class MatterPlugin
{
    private readonly MatterCommissioningRuns _commissioningRuns;

    internal MatterCommissioningRuns CommissioningRuns => _commissioningRuns;

    internal TimeProvider Clock => _timeProvider;

    internal bool TryCaptureLifetimeToken(out CancellationToken token)
    {
        try
        {
            var cts = _lifetimeCts;
            if (cts.IsCancellationRequested)
            {
                token = default;
                return false;
            }

            token = cts.Token;
            return true;
        }
        catch (ObjectDisposedException)
        {
            token = default;
            return false;
        }
    }
}
