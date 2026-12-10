using Microsoft.Extensions.Logging;
using Reeve.PluginAbstractions;

namespace Reeve.Plugins.Matter;

internal sealed partial class MatterReconnectReEmitIssue(
    IPluginHostServices host, Func<CancellationToken> lifetimeToken, ILogger logger, Guid instanceId)
{
    private const string IssueCode = "matter_reconnect_reemit_unsettled";

    private volatile bool _raised = true;

    public bool IsRaised => _raised;

    public async Task RaiseAsync(CancellationToken ct)
    {
        _raised = true;
        try
        {
            await host.IssueRegistry.RaiseIssueAsync(
                IssueCode,
                Reeve.PluginAbstractions.Repairs.IssueSeverity.Warning,
                "The Matter adapter session was re-established, but discovery could not be re-emitted for every "
                + "commissioned device (some devices did not respond). Live state for those devices may be stale "
                + "until they respond.",
                fixHint: "Check that the affected devices are powered on, and for Thread devices that your Thread border router "
                    + "is online and a Thread source is configured (threadSource). "
                    + "The state poll retries for about 15 minutes; if the issue is still raised after that, run "
                    + "\"Restart Matter Adapter\" for the restart steps or re-interview the affected node.",
                repairFlowId: "matter_restart_adapter",
                cancellationToken: ct).ConfigureAwait(false);
            _raised = true;
        }
        catch (Exception ex)
        {
            LogStuckReconnectIssueNotRaised(logger, ex, instanceId);
        }
    }

    public async Task ClearAsync()
    {
        if (!_raised) return;
        try
        {
            await host.IssueRegistry.ClearIssueAsync(IssueCode, lifetimeToken()).ConfigureAwait(false);
            _raised = false;
        }
        catch (Exception ex)
        {
            LogStuckReconnectIssueNotCleared(logger, ex, instanceId);
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] Failed to raise the stuck-reconnect issue (best-effort).")]
    private static partial void LogStuckReconnectIssueNotRaised(ILogger logger, Exception exception, Guid instanceId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] Failed to clear the stuck-reconnect issue (best-effort).")]
    private static partial void LogStuckReconnectIssueNotCleared(ILogger logger, Exception exception, Guid instanceId);
}
