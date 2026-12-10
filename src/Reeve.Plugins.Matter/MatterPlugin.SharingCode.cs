using Microsoft.Extensions.Logging;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions.Configuration;

namespace Reeve.Plugins.Matter;

internal sealed record MatterSharingCodeRunInputs(string Code, string? Hub)
{
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Code = ***REDACTED***, Hub = ").Append(Hub ?? "null");
        return true;
    }
}

internal sealed record MatterSharedDatasetRead(string Outcome, string? DatasetTlv)
{
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Outcome = ").Append(Outcome).Append(", DatasetTlv = ").Append(DatasetTlv is null ? "null" : "***REDACTED***");
        return true;
    }
}

public sealed partial class MatterPlugin
{
    internal const string SharingCodeOrigin = "sharing-code";
    internal const string SharingCodeAccepted = "accepted";
    internal const string SourceConfiguredOutcome = "source-configured";
    private static readonly TimeSpan SharingCodeListTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan SharingCodeReadTimeout = TimeSpan.FromSeconds(75);

    private static readonly TimeSpan SharingCodeInFlightWindow = TimeSpan.FromMinutes(2);

    internal MatterCommissioningRuns SharingCodeRuns { get; }

    internal MatterCommissioningRuns ThreadRepairRuns { get; }

    internal MatterCommissioningRuns SharingCodeRunsFor(bool replacing) => replacing ? ThreadRepairRuns : SharingCodeRuns;

    internal bool SharingCodeFlowListed => MatterSharingCodeAvailability.IsListed(
        _hasImportedThreadNetworkRecord, _lastThreadStatus,
        SharingCodeRuns.HasRunWithin(MatterSharingCodeAvailability.ReportGrace) || ImportedBySharingCodeRecently());

    private long _sharingCodeImportReportedTicks;

    private bool ImportedBySharingCodeRecently() =>
        _importedThreadNetwork is { } stored && stored.Origin == SharingCodeOrigin
        && stored.ImportedAtUtc.UtcTicks != Interlocked.Read(ref _sharingCodeImportReportedTicks)
        && _timeProvider.GetUtcNow() - stored.ImportedAtUtc is var age
        && age <= MatterSharingCodeAvailability.ReportGrace;

    internal void NoteSharingCodeReported(string flowId, bool replacing, ConfigFlowResult result)
    {
        if (result is ConfigFlowResult.Poll) return;
        SharingCodeRunsFor(replacing).MarkReported(flowId);
        if (result is ConfigFlowResult.Finish && _importedThreadNetwork is { } stored)
            Interlocked.Exchange(ref _sharingCodeImportReportedTicks, stored.ImportedAtUtc.UtcTicks);
    }

    internal async Task<IReadOnlyList<MatterSharingCodeOffer>?> ListSharingCodeOffersAsync(CancellationToken ct)
    {
        var correlation = Guid.NewGuid();
        try
        {
            var response = await SendAdapterOpAsync(
                MatterAdapterSessionFrames.CommandKinds.ListSharingCodeOffers, correlation,
                new MatterListSharingCodeOffersRequest(correlation), Wire.MatterListSharingCodeOffersRequest, Wire.MatterListSharingCodeOffersResponse, SharingCodeListTimeout, ct).ConfigureAwait(false);
            return response.Success ? response.Offers ?? [] : null;
        }
        catch (Exception ex) when (ex is MatterCommandFailedException or MatterAdapterNotConnectedException or TimeoutException)
        {
            return null;
        }
    }

    internal async Task<MatterSharedDatasetRead> ReadSharedThreadDatasetAsync(MatterSharingCodeRunInputs inputs, CancellationToken ct)
    {
        var correlation = Guid.NewGuid();
        try
        {
            var response = await SendAdapterOpAsync(
                MatterAdapterSessionFrames.CommandKinds.ReadSharedThreadDataset, correlation,
                new MatterReadSharedThreadDatasetRequest(correlation, inputs.Code, inputs.Hub), Wire.MatterReadSharedThreadDatasetRequest, Wire.MatterReadSharedThreadDatasetResponse,
                SharingCodeReadTimeout, ct).ConfigureAwait(false);
            if (response.Success && !string.IsNullOrWhiteSpace(response.OperationalDatasetTlv))
                return new(SharingCodeAccepted, response.OperationalDatasetTlv);
            return new(RunOutcomeOf(KnownSharingCodeOutcome(response.ErrorCode), response.Offers?.Count ?? 0), null);
        }
        catch (MatterAdapterNotConnectedException) { return new("adapter-not-connected", null); }
        catch (Exception ex) when (ex is TimeoutException or MatterCommandFailedException)
        {
            return new(MatterSharedDatasetErrorCodes.Timeout, null);
        }
    }

    private static string KnownSharingCodeOutcome(string? errorCode) => errorCode is
        MatterSharedDatasetErrorCodes.Malformed or MatterSharedDatasetErrorCodes.NotOffered
        or MatterSharedDatasetErrorCodes.Rejected or MatterSharedDatasetErrorCodes.Consumed
        or MatterSharedDatasetErrorCodes.NoAnswer or MatterSharedDatasetErrorCodes.Timeout ? errorCode : MatterSharedDatasetErrorCodes.Timeout;

    private static ConfigFlowResult SharingCodeFailure(string outcome, bool codeSpent) => outcome is
        MatterSharedDatasetErrorCodes.Rejected or MatterSharedDatasetErrorCodes.Consumed
        or MatterSharedDatasetErrorCodes.NoAnswer or MatterSharedDatasetErrorCodes.Timeout
        ? new ConfigFlowResult.Retry(MatterThreadOutcomeText.For(outcome, null, codeSpent))
        : new ConfigFlowResult.Error(MatterThreadOutcomeText.For(outcome, null, codeSpent));

    private static string RunOutcomeOf(string outcome, int offers) => outcome switch
    {
        MatterSharedDatasetErrorCodes.Malformed => MatterThreadOutcomeText.ReadNotStarted,
        MatterSharedDatasetErrorCodes.NotOffered when offers > 1 => MatterThreadOutcomeText.HubNotChosen,
        _ => outcome,
    };

    internal async Task<string> PreflightThreadNetworkAsync(bool replacing, CancellationToken ct)
    {
        await _threadNetworkGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var stored = await ReadImportedThreadNetworkAsync(ct).ConfigureAwait(false);
            if (stored.Status == MatterImportedThreadNetworkReadStatus.StorageUnavailable) return "storage-unavailable";
            var (status, recent) = await ThreadStatusForAcceptAsync(ct).ConfigureAwait(false);
            var decision = MatterThreadAcceptDecision.Decide(MatterThreadAcceptDecision.ConfiguredSourceOf(status),
                stored.Status != MatterImportedThreadNetworkReadStatus.Missing, recent,
                status?.BorderRouters is not null, meshIsSeen: true);
            if (replacing && decision == "network-present") decision = SharingCodeAccepted;
            return decision;
        }
        finally { _threadNetworkGate.Release(); }
    }

    internal async Task<ConfigFlowResult?> ResolveRecordedSharingCodeReadAsync(string flowId, CancellationToken ct)
    {
        MatterSharingCodeReadState? state;
        try { state = await _sharingCodeMarker.ReadAsync(flowId, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Could not check whether the sharing-code read started ({ExceptionType}).", ex.GetType().Name);
            return new ConfigFlowResult.Error("Reeve could not check whether this read already started, so it did not start one. "
                                              + "Start the action again.");
        }

        if (state is null) return null;
        if (state.Outcome is null && _timeProvider.GetUtcNow() - state.StartedAt <= SharingCodeInFlightWindow)
            return new ConfigFlowResult.Poll(MatterSharingCodeFlowSteps.StepRun, MatterSharingCodeFlowSteps.PollIntervalMs);
        if (state.Outcome is not null && state.Outcome != SharingCodeAccepted)
            return SharingCodeFailure(state.Outcome, state.CodeSpent);

        var stored = (await ReadImportedThreadNetworkAsync(ct).ConfigureAwait(false)).Network;
        return stored is { Origin: SharingCodeOrigin } && stored.ImportedAtUtc >= state.StartedAt
            ? new ConfigFlowResult.Finish(new Dictionary<string, object?>
            {
                ["networkName"] = stored.NetworkName,
                ["extendedPanId"] = stored.ExtendedPanId,
                ["origin"] = SharingCodeOrigin,
            })
            : new ConfigFlowResult.Error(MatterThreadOutcomeText.For(MatterThreadOutcomeText.Interrupted));
    }

    internal async Task<ConfigFlowResult> RunSharingCodeAsync(string flowId, MatterSharingCodeRunInputs inputs,
        Guid? actorUserId, bool replacing, CancellationToken ct)
    {
        string? outcome = null;
        var codeSpent = false;
        DateTimeOffset? startedAt = null;
        try
        {
            outcome = await PreflightThreadNetworkAsync(replacing, ct).ConfigureAwait(false);
            if (outcome != SharingCodeAccepted) return new ConfigFlowResult.Error(MatterThreadOutcomeText.For(outcome));

            var started = _timeProvider.GetUtcNow();
            if (!await _sharingCodeMarker.TryStartAsync(flowId, started, ct).ConfigureAwait(false))
            {
                outcome = MatterThreadOutcomeText.Interrupted;
                return new ConfigFlowResult.Poll(MatterSharingCodeFlowSteps.StepRun, MatterSharingCodeFlowSteps.PollIntervalMs);
            }
            startedAt = started;

            var read = await ReadSharedThreadDatasetAsync(inputs, ct).ConfigureAwait(false);
            outcome = read.Outcome;
            if (read.DatasetTlv is not { } tlv)
            {
                codeSpent = outcome is MatterSharedDatasetErrorCodes.Rejected or MatterSharedDatasetErrorCodes.Consumed
                    or MatterSharedDatasetErrorCodes.NoAnswer or MatterSharedDatasetErrorCodes.Timeout;
                return SharingCodeFailure(outcome, codeSpent);
            }

            codeSpent = true;
            var accepted = await AcceptThreadNetworkAsync(tlv, SharingCodeOrigin, actorUserId, replacing, ct).ConfigureAwait(false);
            outcome = accepted.Outcome;
            if (outcome != SharingCodeAccepted)
                return new ConfigFlowResult.Error(MatterThreadOutcomeText.For(outcome, accepted.SeenMeshes, codeSpent: true));

            var identity = MatterThreadDatasetTlv.ValidateAndReadIdentity(tlv);
            return new ConfigFlowResult.Finish(new Dictionary<string, object?>
            {
                ["networkName"] = identity?.NetworkName,
                ["extendedPanId"] = identity?.ExtendedPanId,
                ["origin"] = SharingCodeOrigin,
            });
        }
        catch (OperationCanceledException)
        {
            outcome = startedAt is null ? MatterThreadOutcomeText.Stopping : MatterSharedDatasetErrorCodes.Timeout;
            return new ConfigFlowResult.Error(MatterThreadOutcomeText.For(outcome));
        }
        catch (Exception ex)
        {
            outcome = "faulted";
            _logger.LogWarning("The sharing-code read faulted ({ExceptionType}).", ex.GetType().Name);
            return new ConfigFlowResult.Error("The Thread network could not be read. Start the action again.");
        }
        finally
        {
            LogSharingCodeReadEnded(_logger, outcome ?? "unknown");
            if (startedAt is { } at)
                await _sharingCodeMarker.EndAsync(flowId, new MatterSharingCodeReadState(at, outcome ?? "unknown", codeSpent), CancellationToken.None)
                    .ConfigureAwait(false);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Sharing-code read ended: {Outcome}.")]
    private static partial void LogSharingCodeReadEnded(ILogger logger, string outcome);

}
