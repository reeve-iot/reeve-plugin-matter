using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Repairs;

namespace Reeve.Plugins.Matter;

internal sealed record MatterThreadAcceptResult(string Outcome, IReadOnlyList<string>? SeenMeshes = null);

public sealed partial class MatterPlugin
{
    internal const string ThreadRepairFlowId = "matter_import_thread_network";
    internal const string ThreadNetworkStaleIssueId = "matter_thread_network_stale";
    internal const string ThreadNetworkUnreadableIssueId = "matter_thread_network_unreadable";
    internal static readonly TimeSpan ThreadNetworkReconcileRetryBackoff = TimeSpan.FromMinutes(1);
    internal static readonly TimeSpan ThreadNetworkTailBound = TimeSpan.FromSeconds(5);
    private static TimeSpan ThreadStatusFreshnessWindow => WatchdogSilenceThreshold;
    private readonly SemaphoreSlim _threadNetworkGate = new(1, 1);
    private MatterImportedThreadNetwork? _importedThreadNetwork;
    private bool? _hasImportedThreadNetworkRecord;
    private long _lastThreadStatusReceivedUtcTicks = -1;
    private DateTimeOffset? _threadNetworkAbsentSince;
    private bool? _threadNetworkStaleIssueRaised;
    private bool _threadNetworkStaleIssueClearPending;
    private int _threadNetworkUnreadableIssueRaised;
    private string? _lastThreadNetworkReconcileProcess;
    private string? _lastThreadNetworkReconcileTarget;
    private string? _lastThreadNetworkReconcileOutcome;
    private DateTimeOffset? _threadNetworkReconcileRetryAfterUtc;
    private Task _threadNetworkReconcileTask = Task.CompletedTask;

    private void ResetThreadNetworkOwnershipState()
    {
        _threadNetworkAbsentSince = null;
        _threadNetworkStaleIssueRaised = null;
        _threadNetworkStaleIssueClearPending = false;
        Interlocked.Exchange(ref _threadNetworkUnreadableIssueRaised, -1);
        _threadNetworkReconcileRetryAfterUtc = null;
        _lastThreadNetworkReconcileProcess = null;
        _lastThreadNetworkReconcileTarget = null;
        _lastThreadNetworkReconcileOutcome = null;
    }

    internal MatterImportedThreadNetwork? ImportedThreadNetwork => _importedThreadNetwork;
    internal Task ThreadNetworkReconcileTask => Volatile.Read(ref _threadNetworkReconcileTask);
    private async Task<MatterImportedThreadNetworkRead> ReadImportedThreadNetworkAsync(CancellationToken ct)
    {
        var read = await _importedThreadNetworkStore.ReadAsync(ct).ConfigureAwait(false);
        if (read.Status != MatterImportedThreadNetworkReadStatus.StorageUnavailable)
        {
            _importedThreadNetwork = read.Network;
            _hasImportedThreadNetworkRecord = read.Status != MatterImportedThreadNetworkReadStatus.Missing;
        }
        if (read.Status == MatterImportedThreadNetworkReadStatus.Unreadable
            && !MatterThreadAcceptDecision.SourceIsConfigured(_lastThreadStatus))
        {
            if (Interlocked.Exchange(ref _threadNetworkUnreadableIssueRaised, 1) != 1)
            {
                try
                {
                    await _host.IssueRegistry.RaiseIssueAsync(ThreadNetworkUnreadableIssueId, IssueSeverity.Warning,
                        "The imported Thread network record cannot be decrypted or read. Use Forget the Thread network to remove it.",
                        "Forget the unreadable imported network.", null, null, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { _logger.LogWarning(ex, "Could not report an unreadable imported Thread network."); }
            }
        }
        else if (read.Status != MatterImportedThreadNetworkReadStatus.StorageUnavailable
            && Interlocked.Exchange(ref _threadNetworkUnreadableIssueRaised, 0) != 0
            && !await ClearIssueSafelyAsync(ThreadNetworkUnreadableIssueId, ct).ConfigureAwait(false))
            Interlocked.Exchange(ref _threadNetworkUnreadableIssueRaised, 1);
        if (read.Status == MatterImportedThreadNetworkReadStatus.StorageUnavailable)
            _logger.LogWarning("The imported Thread network store is temporarily unavailable.");
        return read;
    }

    internal async Task<MatterThreadAcceptResult> AcceptThreadNetworkAsync(string tlv, string origin,
        Guid? actorUserId, bool replacing, CancellationToken ct)
    {
        var identity = MatterThreadDatasetTlv.ValidateAndReadIdentity(tlv);
        if (identity is null) return new("invalid-dataset");
        await _threadNetworkGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var stored = await ReadImportedThreadNetworkAsync(ct).ConfigureAwait(false);
            if (stored.Status == MatterImportedThreadNetworkReadStatus.StorageUnavailable)
                return new("storage-unavailable");
            var (status, recent) = await ThreadStatusForAcceptAsync(ct).ConfigureAwait(false);
            var seen = status?.BorderRouters?.Any(router => PanIdEquals(router.ExtendedPanId,
                identity.ExtendedPanId)) == true;
            var configured = MatterThreadAcceptDecision.ConfiguredSourceOf(status);
            var decision = MatterThreadAcceptDecision.Decide(configured,
                stored.Status != MatterImportedThreadNetworkReadStatus.Missing, recent,
                status?.BorderRouters is not null, seen);
            if (replacing && decision == "network-present") decision = SharingCodeAccepted;
            if (decision != SharingCodeAccepted)
            {
                var meshes = decision == "mesh-not-seen"
                    ? status!.BorderRouters!.GroupBy(r => NormalizePanId(r.ExtendedPanId), StringComparer.OrdinalIgnoreCase)
                        .Select(g => $"{g.First().NetworkName ?? "Unknown mesh"} ({g.First().ExtendedPanId})").ToArray()
                    : null;
                return new(decision, meshes);
            }

            ct.ThrowIfCancellationRequested();
            if (!TryCaptureLifetimeToken(out var commit)) return new(MatterThreadOutcomeText.Stopping);
            var send = await SendCommittedThreadNetworkAsync(tlv, stored.Network?.DatasetTlv, commit).ConfigureAwait(false);
            if (send.Outcome != SharingCodeAccepted) return new(send.Outcome);
            var record = new MatterImportedThreadNetwork(tlv, _timeProvider.GetUtcNow(), origin, actorUserId,
                identity.NetworkName ?? "Thread network", identity.ExtendedPanId);
            try { await _importedThreadNetworkStore.WriteAsync(record, commit).ConfigureAwait(false); }
            catch (OperationCanceledException) when (commit.IsCancellationRequested)
            {
                await TrySendThreadNetworkAsync(stored.Network?.DatasetTlv, CancellationToken.None).ConfigureAwait(false);
                throw;
            }
            catch
            {
                await TrySendThreadNetworkAsync(stored.Network?.DatasetTlv, CancellationToken.None).ConfigureAwait(false);
                return new("storage-failed");
            }
            _importedThreadNetwork = record;
            _hasImportedThreadNetworkRecord = true;
            _threadNetworkAbsentSince = null;
            await RunTailStepAsync("issue clear",
                tail => ClearThreadNetworkIssuesAsync(tail, force: true)).ConfigureAwait(false);
            var eventName = replacing && stored.Network is not null
                ? "matter.thread-network.replaced" : "matter.thread-network.accepted";
            await RunTailStepAsync("audit", tail => _host.AuditSink.WriteAsync(eventName, "PluginInstance",
                entityId: _instanceId, actorUserId: actorUserId,
                metadata: new { origin, networkName = record.NetworkName, extendedPanId = record.ExtendedPanId },
                cancellationToken: tail)).ConfigureAwait(false);
            return new(SharingCodeAccepted);
        }
        finally { _threadNetworkGate.Release(); }
    }

    private async Task<(MatterThreadStatusEvent? Status, bool Recent)> ThreadStatusForAcceptAsync(CancellationToken ct)
    {
        if (await ResolveSessionOwnershipAsync(ct).ConfigureAwait(false) == WorkloadSessionOwnership.Remote)
        {
            var published = await ReadFreshPublishedSessionHealthAsync(ct).ConfigureAwait(false);
            if (published?.ThreadStatus is not { } status || published.AdapterHeardAtUtc is not { } heardAt)
                return (published?.ThreadStatus, false);
            var adapterSilence = published.ObservedAtUtc - heardAt;
            return (status, adapterSilence >= TimeSpan.Zero && adapterSilence <= ThreadStatusFreshnessWindow);
        }

        return OwnThreadStatus();
    }

    private (MatterThreadStatusEvent? Status, bool Recent) OwnThreadStatus()
    {
        var ticks = Interlocked.Read(ref _lastThreadStatusReceivedUtcTicks);
        var age = ticks < 0 ? TimeSpan.MaxValue
            : _timeProvider.GetUtcNow() - new DateTimeOffset(ticks, TimeSpan.Zero);
        return (_lastThreadStatus, age >= TimeSpan.Zero && age <= ThreadStatusFreshnessWindow);
    }

    internal async Task<string> ForgetThreadNetworkAsync(Guid? actorUserId, CancellationToken ct)
    {
        await _threadNetworkGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var (status, _) = await ThreadStatusForAcceptAsync(ct).ConfigureAwait(false);
            if (MatterThreadAcceptDecision.SourceIsConfigured(status)) return SourceConfiguredOutcome;
            var read = await ReadImportedThreadNetworkAsync(ct).ConfigureAwait(false);
            var record = read.Network;
            ct.ThrowIfCancellationRequested();
            if (!TryCaptureLifetimeToken(out var commit)) return MatterThreadOutcomeText.Stopping;
            var send = await SendCommittedThreadNetworkAsync(null, record?.DatasetTlv, commit).ConfigureAwait(false);
            if (send.Response?.ErrorCode == MatterThreadNetworkErrorCodes.SourceConfigured) return SourceConfiguredOutcome;
            var unreadable = read.Status == MatterImportedThreadNetworkReadStatus.Unreadable;
            if (send.Outcome is not SharingCodeAccepted && !unreadable)
                return send.Outcome;
            try { await _importedThreadNetworkStore.DeleteAsync(commit).ConfigureAwait(false); }
            catch (OperationCanceledException) when (commit.IsCancellationRequested)
            {
                if (record is not null) await TrySendThreadNetworkAsync(record.DatasetTlv, CancellationToken.None).ConfigureAwait(false);
                throw;
            }
            catch
            {
                if (record is not null) await TrySendThreadNetworkAsync(record.DatasetTlv, CancellationToken.None).ConfigureAwait(false);
                return "storage-failed";
            }
            _importedThreadNetwork = null;
            _hasImportedThreadNetworkRecord = false;
            _threadNetworkAbsentSince = null;
            await RunTailStepAsync("issue clear",
                tail => ClearThreadNetworkIssuesAsync(tail, force: true)).ConfigureAwait(false);
            if (record is not null || unreadable)
                await RunTailStepAsync("audit", tail => _host.AuditSink.WriteAsync("matter.thread-network.forgotten",
                    "PluginInstance", entityId: _instanceId, actorUserId: actorUserId,
                    metadata: new
                    {
                        origin = record?.Origin ?? "unknown",
                        networkName = record?.NetworkName ?? "unknown",
                        extendedPanId = record?.ExtendedPanId ?? "unknown"
                    }, cancellationToken: tail)).ConfigureAwait(false);
            return "forgotten";
        }
        finally { _threadNetworkGate.Release(); }
    }

    private async Task RunTailStepAsync(string step, Func<CancellationToken, Task> run)
    {
        using var tail = new CancellationTokenSource(ThreadNetworkTailBound, _timeProvider);
        try { await run(tail.Token).ConfigureAwait(false); }
        catch (OperationCanceledException ex) when (tail.IsCancellationRequested)
        {
            _logger.LogWarning("The Thread network {Step} ran past its bound ({ExceptionType}).", step, ex.GetType().Name);
        }
    }

    private async Task<(string Outcome, MatterSetThreadNetworkResponse? Response)> SendCommittedThreadNetworkAsync(
        string? tlv, string? previousTlv, CancellationToken commit)
    {
        try { return await SendThreadNetworkAsync(tlv, commit).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            await TrySendThreadNetworkAsync(previousTlv, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private async Task<(string Outcome, MatterSetThreadNetworkResponse? Response)> SendThreadNetworkAsync(
        string? tlv, CancellationToken ct)
    {
        var correlation = Guid.NewGuid();
        try
        {
            var response = await SendAdapterOpAsync(
                MatterAdapterSessionFrames.CommandKinds.SetThreadNetwork, correlation,
                new MatterSetThreadNetworkRequest(correlation, tlv), Wire.MatterSetThreadNetworkRequest, Wire.MatterSetThreadNetworkResponse, TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
            return response.Success || tlv is null && response.ErrorCode == MatterThreadNetworkErrorCodes.SourceConfigured
                ? (SharingCodeAccepted, response) : (response.ErrorCode ?? "send-failed", response);
        }
        catch (MatterAdapterNotConnectedException) { return ("adapter-not-connected", null); }
        catch (TimeoutException) { return ("adapter-timeout", null); }
        catch (MatterCommandFailedException) { return ("send-failed", null); }
    }

    private async Task TrySendThreadNetworkAsync(string? tlv, CancellationToken ct)
    {
        try { await SendThreadNetworkAsync(tlv, ct).ConfigureAwait(false); }
        catch (Exception ex) { LogThreadNetworkSendFailed(_logger, ex, _instanceId); }
    }

    private async Task RestoreImportedThreadNetworkAsync(CancellationToken ct)
    {
        if (!_sessionReady || await ResolveSessionOwnershipAsync(ct).ConfigureAwait(false) == WorkloadSessionOwnership.Remote)
            return;
        await _threadNetworkGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var read = await ReadImportedThreadNetworkAsync(ct).ConfigureAwait(false);
            if (read.Network is null) return;
            var send = await SendThreadNetworkAsync(read.Network.DatasetTlv, ct).ConfigureAwait(false);
            if (send.Outcome is SourceConfiguredOutcome) return;
            if (send.Outcome is not SharingCodeAccepted)
                LogImportedThreadNetworkNotRestored(_logger, send.Outcome);
        }
        finally { _threadNetworkGate.Release(); }
    }

    private async Task UpdateImportedThreadNetworkStalenessAsync(MatterThreadStatusEvent status,
        DateTimeOffset receivedAt, CancellationToken ct)
    {
        if (await ResolveSessionOwnershipAsync(ct).ConfigureAwait(false) == WorkloadSessionOwnership.Remote)
            return;
        Interlocked.Exchange(ref _lastThreadStatusReceivedUtcTicks, receivedAt.UtcDateTime.Ticks);
        if (!await _threadNetworkGate.WaitAsync(TimeSpan.Zero, ct).ConfigureAwait(false)) return;
        var reconcile = false;
        try
        {
            var read = await ReadImportedThreadNetworkAsync(ct).ConfigureAwait(false);
            if (read.Status == MatterImportedThreadNetworkReadStatus.StorageUnavailable) return;
            await ApplyThreadNetworkStalenessAsync(status, read.Network, receivedAt, ct).ConfigureAwait(false);
            reconcile = await ShouldReconcileThreadNetworkAsync(read, status, ct).ConfigureAwait(false);
        }
        finally { _threadNetworkGate.Release(); }
        if (reconcile)
            Volatile.Write(ref _threadNetworkReconcileTask,
                Task.Run(() => ReconcileImportedThreadNetworkAsync(CancellationToken.None)));
    }

    private async Task ApplyThreadNetworkStalenessAsync(MatterThreadStatusEvent status,
        MatterImportedThreadNetwork? imported, DateTimeOffset receivedAt, CancellationToken ct)
    {
        if (imported is null)
        {
            _threadNetworkAbsentSince = null;
            if (_threadNetworkStaleIssueRaised != false || _threadNetworkStaleIssueClearPending)
                await ClearStaleThreadNetworkIssueAsync(ct, force: true).ConfigureAwait(false);
            return;
        }

        if (status.Source is not (MatterThreadSources.None or MatterThreadSources.Imported))
        {
            _threadNetworkAbsentSince = null;
            await ClearStaleThreadNetworkIssueAsync(ct, force: _threadNetworkStaleIssueRaised is null).ConfigureAwait(false);
            return;
        }

        var decision = MatterThreadStaleness.Decide(_threadNetworkAbsentSince, status, imported,
            receivedAt, _threadNetworkStaleIssueRaised);
        _threadNetworkAbsentSince = decision.AbsentSince;
        if (decision.Action == MatterThreadStaleness.Action.Clear)
            await ClearStaleThreadNetworkIssueAsync(ct, force: true).ConfigureAwait(false);
        else if (decision.Action == MatterThreadStaleness.Action.Raise)
            await RaiseStaleThreadNetworkIssueAsync(imported, decision, ct).ConfigureAwait(false);
    }

    private async Task RaiseStaleThreadNetworkIssueAsync(MatterImportedThreadNetwork imported,
        MatterThreadStaleness.Decision decision, CancellationToken ct)
    {
        _threadNetworkStaleIssueRaised = true;
        var message = $"The imported Thread network '{imported.NetworkName}' from {OriginLabel(imported.Origin)} on "
            + $"{imported.ImportedAtUtc:yyyy-MM-dd} has not been seen on the LAN for "
            + $"{MatterThreadStaleness.Threshold.TotalMinutes:0} minutes. Import it again."
            + (decision.HubMayHaveFormedNewNetwork ? " The hub may have formed a new network." : "");
        await _host.IssueRegistry.RaiseIssueAsync(ThreadNetworkStaleIssueId, IssueSeverity.Warning,
            message, "Import the Thread network again.", ThreadRepairFlowId, null, ct).ConfigureAwait(false);
    }

    private async Task<bool> ShouldReconcileThreadNetworkAsync(MatterImportedThreadNetworkRead read,
        MatterThreadStatusEvent status, CancellationToken ct)
        => _sessionReady
            && _lastThreadStatus is not null
            && await ResolveSessionOwnershipAsync(ct).ConfigureAwait(false) != WorkloadSessionOwnership.Remote
            && read.Status != MatterImportedThreadNetworkReadStatus.Unreadable
            && ReconciliationTarget(read.Network, status) is not null;

    private async Task ReconcileImportedThreadNetworkAsync(CancellationToken ct)
    {
        await _threadNetworkGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_sessionReady || await ResolveSessionOwnershipAsync(ct).ConfigureAwait(false) == WorkloadSessionOwnership.Remote)
                return;
            var status = _lastThreadStatus;
            if (status is null) return;
            var read = await ReadImportedThreadNetworkAsync(ct).ConfigureAwait(false);
            if (read.Status is MatterImportedThreadNetworkReadStatus.StorageUnavailable
                or MatterImportedThreadNetworkReadStatus.Unreadable) return;
            var target = ReconciliationTarget(read.Network, status);
            if (target is null)
            {
                ForgetThreadNetworkReconcileState();
                return;
            }
            var process = AdapterProcessIdSnapshot() ?? "unknown-process";
            if (ThreadNetworkReconcileAlreadyHandled(process, target)) return;

            var outcome = await SendThreadNetworkAsync(read.Network?.DatasetTlv, ct).ConfigureAwait(false);
            RecordThreadNetworkReconcileOutcome(outcome, process, target);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { _logger.LogWarning(ex, "Could not reconcile the imported Thread network with the adapter."); }
        finally { _threadNetworkGate.Release(); }
    }

    private void ForgetThreadNetworkReconcileState()
    {
        _lastThreadNetworkReconcileProcess = null;
        _lastThreadNetworkReconcileTarget = null;
        _lastThreadNetworkReconcileOutcome = null;
        _threadNetworkReconcileRetryAfterUtc = null;
    }

    private bool ThreadNetworkReconcileAlreadyHandled(string process, string target)
    {
        if (_threadNetworkReconcileRetryAfterUtc is { } retryAfter && _timeProvider.GetUtcNow() < retryAfter) return true;
        return process == _lastThreadNetworkReconcileProcess && target == _lastThreadNetworkReconcileTarget
            && _lastThreadNetworkReconcileOutcome is not null;
    }

    private void RecordThreadNetworkReconcileOutcome((string Outcome, MatterSetThreadNetworkResponse? Response) outcome, string process, string target)
    {
        if (outcome.Outcome is SharingCodeAccepted or SourceConfiguredOutcome or "invalid-dataset")
        {
            _lastThreadNetworkReconcileProcess = process;
            _lastThreadNetworkReconcileTarget = target;
            _lastThreadNetworkReconcileOutcome = outcome.Outcome;
            _threadNetworkReconcileRetryAfterUtc = null;
        }
        else if (outcome.Outcome == "send-failed" && string.IsNullOrWhiteSpace(outcome.Response?.ErrorCode))
            _threadNetworkReconcileRetryAfterUtc = _timeProvider.GetUtcNow() + ThreadNetworkReconcileRetryBackoff;
        else
            _threadNetworkReconcileRetryAfterUtc = null;
    }

    private static string? ReconciliationTarget(MatterImportedThreadNetwork? imported, MatterThreadStatusEvent status)
    {
        if (status.Source is not (MatterThreadSources.None or MatterThreadSources.Imported)) return null;
        if (imported is null)
            return status.Source == MatterThreadSources.Imported ? "forget" : null;
        if (status.Source == MatterThreadSources.None
            || !string.Equals(status.NetworkName, imported.NetworkName, StringComparison.Ordinal)
            || !PanIdEquals(status.ConfiguredExtendedPanId ?? string.Empty, imported.ExtendedPanId))
            return imported.ExtendedPanId;
        return null;
    }

    private async Task ClearStaleThreadNetworkIssueAsync(CancellationToken ct, bool force = false)
    {
        if (_threadNetworkStaleIssueRaised == false && !_threadNetworkStaleIssueClearPending && !force) return;
        var cleared = await ClearIssueSafelyAsync(ThreadNetworkStaleIssueId, ct).ConfigureAwait(false);
        _threadNetworkStaleIssueRaised = cleared ? false : null;
        _threadNetworkStaleIssueClearPending = !cleared;
    }

    private async Task ClearThreadNetworkIssuesAsync(CancellationToken ct, bool force = false)
    {
        await ClearStaleThreadNetworkIssueAsync(ct, force).ConfigureAwait(false);
        var unreadableRaised = Interlocked.Exchange(ref _threadNetworkUnreadableIssueRaised, 0) == 1;
        if ((unreadableRaised || force) && !await ClearIssueSafelyAsync(ThreadNetworkUnreadableIssueId, ct).ConfigureAwait(false))
            Interlocked.Exchange(ref _threadNetworkUnreadableIssueRaised, 1);
    }

    private async Task<bool> ClearIssueSafelyAsync(string issueId, CancellationToken ct)
    {
        try
        {
            await _host.IssueRegistry.ClearIssueAsync(issueId, ct).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not clear Thread network issue {IssueId}.", issueId);
            return false;
        }
    }

    private static string OriginLabel(string origin) => origin == "sharing-code" ? "a sharing code"
        : origin == "phone" ? "the phone" : origin;

    private static bool PanIdEquals(string left, string right) =>
        string.Equals(NormalizePanId(left), NormalizePanId(right), StringComparison.OrdinalIgnoreCase);

    private static string NormalizePanId(string value) => value.Replace("0x", "", StringComparison.OrdinalIgnoreCase).Trim();

    [LoggerMessage(Level = LogLevel.Debug, Message = "Could not restore imported Thread network to the adapter ({Outcome}).")]
    private static partial void LogImportedThreadNetworkNotRestored(ILogger logger, string outcome);

}
