using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Reeve.Contracts.Devices.Canonical;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Cluster;
using Reeve.PluginAbstractions.ObjectStorage;
using Reeve.Plugins.Matter.VendorPacks;

namespace Reeve.Plugins.Matter;

public sealed record VendorPackView(
    IReadOnlyList<VendorPackSourceState> Sources,
    IReadOnlyDictionary<ulong, VendorNodePlan> Plans,
    IReadOnlyDictionary<ulong, IReadOnlyList<VendorPackIssue>> DescriptorIssues,
    IReadOnlySet<(string SourceId, string Canonical)> Reported,
    bool ReceivesReports,
    MatterVendorSchemaLoadResponse? AdapterStatus,
    long RuntimeIssues);

public sealed partial class MatterPlugin
{
    internal const string VendorPackSourcesKey = "VendorPackSources";
    private const string VendorPackLeaseResource = "vendor-pack-fetch";
    internal const int MaxVendorPackSources = 32;
    internal const int MaxVendorPackSourceChars = 2048;

    internal const int MaxNamedPastCapSources = 3;

    internal const string VendorSchemaStatusCacheKey = "vendor-schema-status";

    private static readonly TimeSpan VendorSchemaLoadTimeout = TimeSpan.FromSeconds(15);

    private static readonly TimeSpan VendorSchemaStatusTtl = TimeSpan.FromDays(1);

    private static readonly TimeSpan VendorSchemaRetry = TimeSpan.FromMinutes(15);

    internal const int MaxVendorSchemaMessageChars = 300;

    private const int MaxNamedSourceChars = 60;
    internal static readonly TimeSpan VendorPackTick = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan VendorPackRefetch = TimeSpan.FromHours(24);
    private static readonly TimeSpan VendorPackRetry = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan VendorPackRequestTimeout = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan VendorPackPassBudget = TimeSpan.FromMinutes(4);

    private readonly VendorPackRegistry _vendorPacks = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _vendorPackCheckedAt = new(StringComparer.Ordinal);
    private List<VendorPackSource> _vendorPackSources;
    private IPluginConnectionLease? _vendorPackLease;
    private Task? _vendorPackTask;

    private readonly SemaphoreSlim _vendorSchemaGate = new(1, 1);

    private LoadedVendorSchema? _loadedSchema;

    private long _vendorSchemaEpoch;

    private long _vendorSchemaRetryDueTicks;

    internal int VendorSchemaFrameCap { get; set; } = MatterAdapterSessionFrames.MaxCommandFrameBytes;

    private sealed record LoadedVendorSchema(string Hash, long Epoch);

    private void ForgetLoadedVendorSchema() => Interlocked.Increment(ref _vendorSchemaEpoch);

    internal VendorPackSnapshot VendorPacks => _vendorPacks.Current;

    internal MatterVendorSchemaLoadResponse? VendorSchemaStatus => AnswerFor(_vendorSchemaStatus);

    private MatterVendorSchemaLoadResponse? _vendorSchemaStatus;

    private MatterVendorSchemaLoadResponse? AnswerFor(MatterVendorSchemaLoadResponse? response) =>
        response is not null
        && string.Equals(response.SchemaHash, _vendorPacks.Current.SchemaHash, StringComparison.Ordinal)
            ? response
            : null;

    internal Task? LastVendorSchemaPush { get; private set; }

    private sealed record VendorPackSource(string Url, string? Refusal);

    private static List<VendorPackSource> ParseVendorPackSources(IReadOnlyDictionary<string, string> config)
    {
        if (!config.TryGetValue(VendorPackSourcesKey, out var raw) || string.IsNullOrWhiteSpace(raw)) return [];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var lines = new List<string>();
        foreach (var line in raw.Split('\n'))
        {
            var url = line.Trim();
            if (url.Length > 0 && !url.StartsWith('#') && seen.Add(url)) lines.Add(url);
        }

        var fetched = lines.Count > MaxVendorPackSources ? MaxVendorPackSources - 1 : lines.Count;
        var sources = new List<VendorPackSource>(fetched + 1);
        foreach (var url in lines.Take(fetched))
            sources.Add(new VendorPackSource(url, url.Length > MaxVendorPackSourceChars
                ? $"the source is longer than {MaxVendorPackSourceChars} characters, so it is not fetched"
                : null));
        if (fetched == lines.Count) return sources;

        var past = lines.Skip(fetched).ToArray();
        var named = past.Take(MaxNamedPastCapSources)
            .Select(u => ManifestJson.Clip(VendorPackFetcher.SafeUrl(u), MaxNamedSourceChars, MaxNamedSourceChars));
        var rest = past.Length - Math.Min(MaxNamedPastCapSources, past.Length);
        sources.Add(new VendorPackSource(past[0],
            $"{past.Length} sources are past the {MaxVendorPackSources}-source cap and none of them is fetched: "
            + string.Join(", ", named) + (rest > 0 ? $", and {rest} more" : "")));
        return sources;
    }

    private static string ShownUrl(string url) =>
        ManifestJson.Show(VendorPackFetcher.SafeUrl(url), VendorPackFetcher.MaxMessageChars, quoted: false,
            chars: VendorPackFetcher.MaxMessageChars);

    private static string ShownText(string text, string url) =>
        ManifestJson.Show(VendorPackFetcher.WithoutCredentials(text, url), VendorPackFetcher.MaxMessageChars,
            quoted: false, chars: VendorPackFetcher.MaxMessageChars);

    private static string ShownWarning(string warning) =>
        ManifestJson.Show(warning, VendorPackFetcher.MaxMessageChars, quoted: false,
            chars: VendorPackFetcher.MaxMessageChars);

    private async Task RunVendorPackLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await RunVendorPackTickAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[MatterPlugin:{InstanceId}] Vendor pack tick failed; the next tick retries.",
                    _instanceId);
            }

            try
            {
                await Task.Delay(VendorPackTick, _timeProvider, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    internal async Task<bool> RunVendorPackTickAsync(CancellationToken ct, bool force = false) =>
        (await RunVendorPackPassAsync(force, outcomes: null, ct).ConfigureAwait(false)).Changed;

    internal async Task<VendorPackRefreshReport> RefreshVendorPacksNowAsync(CancellationToken ct)
    {
        var outcomes = new List<string>();
        var pass = await RunVendorPackPassAsync(force: true, outcomes, ct).ConfigureAwait(false);
        var leaseElsewhere = pass.Stored && !pass.Fetching && _vendorPackSources.Any(s => s.Refusal is null);
        return new VendorPackRefreshReport(pass.Stored, leaseElsewhere, pass.Changed, outcomes);
    }

    private async Task<(bool Stored, bool Fetching, bool Changed)> RunVendorPackPassAsync(
        bool force, List<string>? outcomes, CancellationToken ct)
    {
        if (_host.TryGet<IObjectStorageAccess>()?.Storage is not { } storage) return (false, false, false);
        var store = new VendorPackStore(storage);

        foreach (var source in _vendorPackSources.Where(s => s.Refusal is not null))
            outcomes?.Add($"{ShownUrl(source.Url)}: not asked, {ShownWarning(source.Refusal!)}");

        var fetching = _vendorPackSources.Any(s => s.Refusal is null)
            && await HoldsVendorPackLeaseAsync(ct).ConfigureAwait(false);
        if (fetching)
            await FetchDueVendorPacksAsync(store, force, outcomes, ct).ConfigureAwait(false);

        var inputs = new List<VendorPackSourceInput>();
        foreach (var source in _vendorPackSources)
        {
            if (source.Refusal is not null)
            {
                inputs.Add(new VendorPackSourceInput(source.Url, null, null, source.Refusal));
                continue;
            }
            var pointer = await store.GetPointerAsync(source.Url, ct).ConfigureAwait(false);
            var bundle = pointer?.BundleHash is { } hash
                ? await store.GetBundleAsync(hash, ct).ConfigureAwait(false)
                : null;
            inputs.Add(new VendorPackSourceInput(source.Url, pointer, bundle));
        }

        var changed = _vendorPacks.Update(inputs);
        if (changed) LogVendorPacksInForce();

        if (changed || IsVendorSchemaLoadDue()) await PushVendorSchemaAsync(ct).ConfigureAwait(false);
        if (changed) await ReapplyVendorPacksEverywhereAsync(ct).ConfigureAwait(false);
        return (true, fetching, changed);
    }

    private bool IsVendorSchemaLoadDue() =>
        _timeProvider.GetUtcNow().UtcTicks >= Interlocked.Read(ref _vendorSchemaRetryDueTicks);

    private void HoldVendorSchemaLoadUntilRetry() => Interlocked.Exchange(ref _vendorSchemaRetryDueTicks,
        (_timeProvider.GetUtcNow() + VendorSchemaRetry).UtcTicks);

    private async Task<bool> HoldsVendorPackLeaseAsync(CancellationToken ct)
    {
        var ownership = _host.TryGet<IPluginConnectionOwnership>();
        if (ownership is null) return true;

        if (_vendorPackLease is { } held)
        {
            bool owned;
            try
            {
                owned = await held.IsStillOwnedAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                owned = false;
            }
            if (owned) return true;
            _vendorPackLease = null;
            await held.DisposeAsync().ConfigureAwait(false);
        }

        _vendorPackLease = await ownership.TryAcquireAsync(VendorPackLeaseResource, ct).ConfigureAwait(false);
        return _vendorPackLease is not null;
    }

    private async Task<bool> StillHoldsVendorPackLeaseAsync(CancellationToken ct)
    {
        if (_host.TryGet<IPluginConnectionOwnership>() is null) return true;
        if (_vendorPackLease is not { } held) return false;
        try
        {
            return await held.IsStillOwnedAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    private async Task ReleaseVendorPackLeaseAsync()
    {
        if (Interlocked.Exchange(ref _vendorPackLease, null) is { } lease)
            await lease.DisposeAsync().ConfigureAwait(false);
    }

    private async Task FetchDueVendorPacksAsync(
        VendorPackStore store, bool force, List<string>? outcomes, CancellationToken ct)
    {
        var started = _timeProvider.GetUtcNow();
        using var http = _host.TryGet<IHttpEgress>()
            ?.CreateHttpClient(new PluginHttpClientOptions { Timeout = VendorPackRequestTimeout });

        foreach (var source in _vendorPackSources)
        {
            if (source.Refusal is not null) continue;
            if (!await FetchVendorPackSourceAsync(source, store, force, started, http, outcomes, ct).ConfigureAwait(false))
                return;
        }
    }

    private async Task<bool> FetchVendorPackSourceAsync(
        VendorPackSource source, VendorPackStore store, bool force, DateTimeOffset started, HttpClient? http,
        List<string>? outcomes, CancellationToken ct)
    {
        var now = _timeProvider.GetUtcNow();
        if (now - started >= VendorPackPassBudget)
        {
            _logger.LogWarning("[MatterPlugin:{InstanceId}] The vendor pack pass has used its {Minutes} minute "
                + "budget; the next tick carries on with what is still due.", _instanceId,
                VendorPackPassBudget.TotalMinutes);
            outcomes?.Add($"{ShownUrl(source.Url)} and the sources after it: not asked, the pass used its "
                + $"{VendorPackPassBudget.TotalMinutes} minute budget");
            return false;
        }

        var url = source.Url;
        var pointer = await store.GetPointerAsync(url, ct).ConfigureAwait(false);
        if (!IsDue(url, pointer, now, force))
        {
            outcomes?.Add($"{ShownUrl(url)}: not asked, it served something that is not a pack "
                + $"({ShownText(pointer?.LastError ?? "no detail", url)})");
            return true;
        }

        if (http is null)
        {
            const string noEgress = "the http.outbound permission is not granted, so no pack can be fetched";
            await RecordFetchErrorAsync(store, url, now, noEgress, VendorPackIssueLevel.Fetch, ct)
                .ConfigureAwait(false);
            outcomes?.Add($"{ShownUrl(url)}: not asked, {noEgress}");
            return true;
        }

        var result = await new VendorPackFetcher(http).FetchAsync(url, pointer?.ETag, ct).ConfigureAwait(false);
        if (!await StillHoldsVendorPackLeaseAsync(ct).ConfigureAwait(false))
        {
            outcomes?.Add("the fetch lease moved to another replica during the pass, which carries on there");
            return false;
        }

        return await RecordFetchResultAsync(result, store, url, pointer, now, outcomes, ct).ConfigureAwait(false);
    }

    private async Task<bool> RecordFetchResultAsync(
        VendorPackFetchResult result, VendorPackStore store, string url, VendorPackPointer? pointer,
        DateTimeOffset now, List<string>? outcomes, CancellationToken ct)
    {
        switch (result)
        {
            case VendorPackFetchResult.Fetched fetched:
                var hash = await store.PutBundleAsync(fetched.Bundle, ct).ConfigureAwait(false);
                if (!await StillHoldsVendorPackLeaseAsync(ct).ConfigureAwait(false)) return false;
                var superseded = pointer?.BundleHash;
                await store.PutPointerAsync(new VendorPackPointer(url, hash, fetched.ETag, now, now, null), ct)
                    .ConfigureAwait(false);
                _vendorPackCheckedAt[url] = now;
                await ReclaimSupersededBundleAsync(store, superseded, hash, ct).ConfigureAwait(false);
                foreach (var warning in fetched.Warnings)
                    _logger.LogWarning("[MatterPlugin:{InstanceId}] Vendor pack {Url}: {Warning}",
                        _instanceId, ShownUrl(url), ShownWarning(warning));
                if (_logger.IsEnabled(LogLevel.Information))
                {
                    var shownUrl = ShownUrl(url);
                    LogVendorPackFetched(_logger, _instanceId, shownUrl, hash[..12]);
                }
                outcomes?.Add($"{ShownUrl(url)}: fetched");
                break;
            case VendorPackFetchResult.NotModified:
                _vendorPackCheckedAt[url] = now;
                await StampFetchedAsync(store, url, now, ct).ConfigureAwait(false);
                outcomes?.Add($"{ShownUrl(url)}: unchanged");
                break;
            case VendorPackFetchResult.Failed failed:
                await RecordFetchErrorAsync(store, url, now, failed.Error, failed.Level, ct).ConfigureAwait(false);
                outcomes?.Add($"{ShownUrl(url)}: failed, {ShownText(failed.Error, url)}");
                break;
        }
        return true;
    }

    private async Task ReclaimSupersededBundleAsync(
        VendorPackStore store, string? superseded, string current, CancellationToken ct)
    {
        if (superseded is null || string.Equals(superseded, current, StringComparison.Ordinal)) return;
        if (!await StillHoldsVendorPackLeaseAsync(ct).ConfigureAwait(false)) return;
        try
        {
            if (await store.TryReclaimBundleAsync(superseded, ct).ConfigureAwait(false) && _logger.IsEnabled(LogLevel.Debug))
                LogSupersededBundleReclaimed(_logger, _instanceId, superseded[..12]);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogSupersededBundleNotReclaimed(_logger, ex, _instanceId);
        }
    }

    private bool IsDue(string url, VendorPackPointer? pointer, DateTimeOffset now, bool force)
    {
        if (pointer is null) return true;
        if (pointer.LastErrorLevel is VendorPackIssueLevel.Source) return false;
        if (force) return true;
        if (pointer.LastError is not null) return now - pointer.LastAttemptUtc >= VendorPackRetry;
        var checkedAt = _vendorPackCheckedAt.TryGetValue(url, out var mark) ? mark : DateTimeOffset.MinValue;
        var last = pointer.FetchedAtUtc is { } fetched && fetched > checkedAt ? fetched : checkedAt;
        return now - last >= VendorPackRefetch;
    }

    private static async Task StampFetchedAsync(
        VendorPackStore store, string url, DateTimeOffset now, CancellationToken ct)
    {
        if (await store.GetPointerAsync(url, ct).ConfigureAwait(false) is not { } current) return;
        await store.PutPointerAsync(
                current with { FetchedAtUtc = now, LastAttemptUtc = now, LastError = null, LastErrorLevel = null }, ct)
            .ConfigureAwait(false);
    }

    private async Task RecordFetchErrorAsync(
        VendorPackStore store, string url, DateTimeOffset now, string error, VendorPackIssueLevel level,
        CancellationToken ct)
    {
        _logger.LogWarning("[MatterPlugin:{InstanceId}] Vendor pack {Url} could not be fetched: {Error}. The last good "
            + "pack stays in force.", _instanceId, ShownUrl(url), ShownText(error, url));
        var current = await store.GetPointerAsync(url, ct).ConfigureAwait(false);
        var next = current is null
            ? new VendorPackPointer(url, null, null, null, now, error, level)
            : current with { LastAttemptUtc = now, LastError = error, LastErrorLevel = level };
        await store.PutPointerAsync(next, ct).ConfigureAwait(false);
    }

    private void LogVendorPacksInForce()
    {
        var snapshot = _vendorPacks.Current;
        foreach (var source in snapshot.Sources)
            foreach (var issue in source.Issues)
            {
                if (issue.Level is VendorPackIssueLevel.Fetch || issue.Message == source.Pointer?.LastError) continue;
                _logger.LogWarning("[MatterPlugin:{InstanceId}] Vendor pack issue: {Issue}", _instanceId, issue);
            }
        var packs = string.Join(", ", snapshot.Accepted.Select(p => $"{ManifestJson.Show(p.Name)} {ManifestJson.Show(p.Version)}"));
        if (_logger.IsEnabled(LogLevel.Information))
        {
            LogVendorPacksInForce(_logger, _instanceId, packs.Length > 0 ? packs : "none");
        }
    }

    private async Task RefuseOversizeVendorSchemaAsync(
        MatterVendorSchemaLoadRequest request, string schemaHash, int frameBytes, CancellationToken ct)
    {
        var message = $"The schema frame is {frameBytes} bytes and the adapter accepts {VendorSchemaFrameCap}; "
            + "it was not sent.";
        var refused = new MatterVendorSchemaLoadResponse(request.CorrelationId, false, schemaHash, [], message);
        _vendorSchemaStatus = refused;
        HoldVendorSchemaLoadUntilRetry();
        _logger.LogWarning("[MatterPlugin:{InstanceId}] {Message} Vendor commands fail until the packs change.",
            _instanceId, message);
        await PublishVendorSchemaStatusAsync(refused, ct).ConfigureAwait(false);
    }

    private async Task RefuseVendorSchemaAsync(MatterVendorSchemaLoadResponse response, CancellationToken ct)
    {
        HoldVendorSchemaLoadUntilRetry();
        _logger.LogWarning("[MatterPlugin:{InstanceId}] The adapter refused the whole vendor schema load: "
            + "{Message}. Vendor commands fail until the next pack change or the retry in {Minutes} minutes.",
            _instanceId, ShownWarning(response.ErrorMessage ?? "no reason given"),
            VendorSchemaRetry.TotalMinutes);
        await PublishVendorSchemaStatusAsync(response, ct).ConfigureAwait(false);
    }

    internal async Task PushVendorSchemaAsync(CancellationToken ct)
    {
        if (!_sessionReady) return;

        if (!_vendorPacks.HasRebuilt) return;
        var snapshot = _vendorPacks.Current;

        if (await ResolveSessionOwnershipAsync(ct).ConfigureAwait(false) == WorkloadSessionOwnership.Remote)
        {
            ForgetLoadedVendorSchema();
            return;
        }

        if (!await TryEnterVendorSchemaGateAsync(ct).ConfigureAwait(false)) return;

        try
        {
            await LoadVendorSchemaAsync(snapshot, ct).ConfigureAwait(false);
        }
        catch (MatterAdapterNotConnectedException ex)
        {
            LogVendorSchemaLoadWithoutSession(_logger, _instanceId, ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            HoldVendorSchemaLoadUntilRetry();
            _logger.LogWarning(ex, "[MatterPlugin:{InstanceId}] Could not load the vendor schema into the adapter; "
                + "vendor commands fail until the next pack change or the retry in {Minutes} minutes.", _instanceId,
                VendorSchemaRetry.TotalMinutes);
        }
        finally
        {
            try { _vendorSchemaGate.Release(); }
            catch (ObjectDisposedException) { }
        }
    }

    private async Task<bool> TryEnterVendorSchemaGateAsync(CancellationToken ct)
    {
        try
        {
            await _vendorSchemaGate.WaitAsync(ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            return false;
        }
    }

    private async Task LoadVendorSchemaAsync(VendorPackSnapshot snapshot, CancellationToken ct)
    {
        var epoch = Interlocked.Read(ref _vendorSchemaEpoch);
        if (_loadedSchema is { } memo && memo.Epoch == epoch
            && string.Equals(memo.Hash, snapshot.SchemaHash, StringComparison.Ordinal)) return;

        var request = new MatterVendorSchemaLoadRequest(Guid.NewGuid(), snapshot.SchemaHash, snapshot.Schema);

        var frameBytes = MatterAdapterSessionFrames.CommandFrameBytes(MatterAdapterSessionFrames.ToCommand(
            MatterAdapterSessionFrames.CommandKinds.VendorSchemaLoad, request, Wire.MatterVendorSchemaLoadRequest,
            request.CorrelationId));
        if (frameBytes > VendorSchemaFrameCap)
        {
            await RefuseOversizeVendorSchemaAsync(request, snapshot.SchemaHash, frameBytes, ct).ConfigureAwait(false);
            return;
        }

        var response = Bounded(await SendAdapterOpAsync(
            MatterAdapterSessionFrames.CommandKinds.VendorSchemaLoad, request.CorrelationId, request, Wire.MatterVendorSchemaLoadRequest, Wire.MatterVendorSchemaLoadResponse,
            VendorSchemaLoadTimeout, ct).ConfigureAwait(false));

        if (!_sessionReady || ct.IsCancellationRequested) return;

        _vendorSchemaStatus = response;
        if (!response.Success)
        {
            await RefuseVendorSchemaAsync(response, ct).ConfigureAwait(false);
            return;
        }

        _loadedSchema = new LoadedVendorSchema(snapshot.SchemaHash, epoch);
        Interlocked.Exchange(ref _vendorSchemaRetryDueTicks, 0);

        foreach (var rejected in response.Clusters.Where(c => c.Status != VendorSchemaStatuses.Loaded))
            _logger.LogWarning("[MatterPlugin:{InstanceId}] The adapter rejected vendor cluster 0x{ClusterId:X8}: "
                + "{Message}. Its commands fail; the rest of the pack works.", _instanceId, rejected.Id,
                ShownWarning(rejected.Message ?? "no reason given"));

        await PublishVendorSchemaStatusAsync(response, ct).ConfigureAwait(false);
    }

    private void PushVendorSchemaInBackground(CancellationToken ct) =>
        LastVendorSchemaPush = Task.Run(() => PushVendorSchemaAsync(ct), CancellationToken.None);

    private async Task PublishVendorSchemaStatusAsync(MatterVendorSchemaLoadResponse response, CancellationToken ct)
    {
        if (_healthCache is null) return;
        try
        {
            await _healthCache.SetAsync(VendorSchemaStatusCacheKey,
                    JsonSerializer.Serialize(response, Wire.MatterVendorSchemaLoadResponse),
                    VendorSchemaStatusTtl, ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogVendorSchemaStatusNotPublished(_logger, ex, _instanceId);
        }
    }

    private static readonly TimeSpan VendorPlanTtl = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<ulong, VendorNodePlan> _vendorPlans = new();

    private readonly CheckpointMap<(ulong NodeId, ushort EndpointId, uint ClusterId), string> _vendorStateTargets;

    private readonly ConcurrentDictionary<string, TypedDiscoveredDevice> _lastPublishedBase = new(StringComparer.Ordinal);

    private readonly ConcurrentDictionary<string, string> _publishedVendorSignature = new(StringComparer.Ordinal);

    private readonly ConcurrentDictionary<string, IReadOnlyList<VendorPackIssue>> _vendorDecorationIssues =
        new(StringComparer.Ordinal);

    internal IReadOnlyList<VendorPackIssue> VendorDecorationIssues(string sourceId) =>
        _vendorDecorationIssues.GetValueOrDefault(sourceId, []);

    internal string? VendorStateTarget(ulong nodeId, ushort endpointId, uint clusterId) =>
        _vendorStateTargets.GetValueOrDefault((nodeId, endpointId, clusterId));

    private async Task<string?> VendorStateTargetForReportAsync(
        ulong nodeId, ushort endpointId, uint clusterId, CancellationToken ct)
    {
        if (VendorStateTarget(nodeId, endpointId, clusterId) is { } known) return known;
        if (!MatterClusterClassification.IsManufacturerCluster(clusterId) || _vendorPlans.ContainsKey(nodeId))
            return null;

        await PlanForNodeAsync(nodeId, ct).ConfigureAwait(false);
        return VendorStateTarget(nodeId, endpointId, clusterId);
    }

    private long _vendorRuntimeIssues;

    internal long VendorRuntimeIssueCount => Interlocked.Read(ref _vendorRuntimeIssues);

    private CanonicalDevice ApplyVendorState(
        string deviceSourceId, CanonicalDevice canonical, IReadOnlyDictionary<uint, string> snapshot)
    {
        try
        {
            if (!TryParseDeviceAddress(deviceSourceId, out var nodeId, out _)
                || !_vendorPlans.TryGetValue(nodeId, out var plan))
                return canonical;
            return VendorBindingEngine.ApplyState(canonical, snapshot, plan.For(deviceSourceId), issue =>
            {
                Interlocked.Increment(ref _vendorRuntimeIssues);
                LogVendorStateIssue(_logger, _instanceId, issue);
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[MatterPlugin:{InstanceId}] Vendor pack state for {SourceId} failed; "
                + "emitting the standard state.", _instanceId, deviceSourceId);
            return canonical;
        }
    }

    internal async Task<VendorNodePlan?> PlanForNodeAsync(ulong nodeId, CancellationToken ct, bool refresh = false)
    {
        try
        {
            var snapshot = _vendorPacks.Current;
            if (!snapshot.Accepted.Any()) return null;
            var now = _timeProvider.GetUtcNow();
            if (!refresh && _vendorPlans.TryGetValue(nodeId, out var cached)
                && cached.Generation == snapshot.Generation && now - cached.PlannedAtUtc < VendorPlanTtl)
                return cached;

            var node = await (refresh ? _fabricStore.GetCurrentNodeAsync(nodeId, ct) : _fabricStore.GetNodeAsync(nodeId, ct))
                .ConfigureAwait(false);
            if (node is null) return null;
            var plan = VendorBindingEngine.Plan(node, snapshot, now);
            _vendorPlans[nodeId] = plan;
            foreach (var (key, target) in plan.StateRedirects)
                _vendorStateTargets[(nodeId, key.EndpointId, key.ClusterId)] = target;
            foreach (var key in _vendorStateTargets.Keys.Where(k => k.NodeId == nodeId
                && !plan.StateRedirects.ContainsKey((k.EndpointId, k.ClusterId))))
                _vendorStateTargets.TryRemove(key, out _);
            return plan;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "[MatterPlugin:{InstanceId}] Planning vendor packs for node {NodeId} failed.",
                _instanceId, nodeId);
            return null;
        }
    }

    private async Task<IReadOnlyList<DeviceCommandValue>> SendVendorValuesAsync(
        string deviceSourceId, ulong nodeId, IReadOnlyList<DeviceCommandValue> values, CancellationToken ct)
    {
        var plan = await PlanForNodeAsync(nodeId, ct).ConfigureAwait(false);
        if (plan is null) return values;

        (IReadOnlyList<VendorInvoke> Invokes, IReadOnlyList<DeviceCommandValue> Remaining) claimed;
        try
        {
            claimed = VendorBindingEngine.Claim(values, plan.For(deviceSourceId));
        }
        catch (VendorCommandRefusedException ex)
        {
            throw new MatterCommandNotTranslatableException($"Typed command for {deviceSourceId}: {ex.Message}");
        }

        foreach (var invoke in claimed.Invokes)
        {
            await InvokeCommandForResponseAsync(nodeId, invoke.EndpointId, invoke.ClusterId, invoke.CommandId,
                invoke.CommandJson, ct, MatterTimedInteraction.TimeoutFor(invoke.ClusterId)).ConfigureAwait(false);
        }

        return claimed.Remaining;
    }

    private async Task<(TypedDiscoveredDevice Device, string? Signature)> DecorateWithVendorPacksAsync(
        TypedDiscoveredDevice discovered, CancellationToken ct)
    {
        try
        {
            if (!TryParseDeviceAddress(discovered.SourceId, out var nodeId, out _)) return (discovered, null);
            var plan = await PlanForNodeAsync(nodeId, ct).ConfigureAwait(false);
            var fields = plan?.For(discovered.SourceId).ToList() ?? [];

            var issues = new List<VendorPackIssue>();
            var decorated = fields.Count == 0 ? discovered : VendorBindingEngine.Decorate(discovered, fields, issues);
            if (issues.Count > 0) _vendorDecorationIssues[discovered.SourceId] = issues;
            else _vendorDecorationIssues.TryRemove(discovered.SourceId, out _);
            foreach (var issue in issues)
                _logger.LogWarning("[MatterPlugin:{InstanceId}] Vendor pack issue: {Issue}", _instanceId, issue);
            return (decorated, VendorBindingEngine.Signature(fields));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "[MatterPlugin:{InstanceId}] Vendor pack decoration failed for {SourceId}; "
                + "publishing the standard descriptor.", _instanceId, discovered.SourceId);
            return (discovered, null);
        }
    }

    private void RecordPublishedVendorSignature(string sourceId, string? signature)
    {
        if (signature is not null) _publishedVendorSignature[sourceId] = signature;
    }

    private async Task ReapplyVendorPacksAsync(ulong nodeId, CancellationToken ct)
    {
        try
        {
            var plan = await PlanForNodeAsync(nodeId, ct, refresh: true).ConfigureAwait(false);
            foreach (var (sourceId, published) in _lastPublishedBase)
            {
                if (!TryParseDeviceAddress(sourceId, out var owner, out _) || owner != nodeId) continue;
                var signature = VendorBindingEngine.Signature(plan?.For(sourceId) ?? []);
                if (_publishedVendorSignature.TryGetValue(sourceId, out var previous) && previous == signature) continue;
                await PublishDiscoveredAsync(published, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "[MatterPlugin:{InstanceId}] Re-applying vendor packs to node {NodeId} failed.",
                _instanceId, nodeId);
        }
    }

    private async Task ReapplyVendorPacksEverywhereAsync(CancellationToken ct)
    {
        if (await ResolveSessionOwnershipAsync(ct).ConfigureAwait(false) == WorkloadSessionOwnership.NoSession) return;
        var nodes = _lastPublishedBase.Keys
            .Select(s => TryParseDeviceAddress(s, out var nodeId, out _) ? nodeId : (ulong?)null)
            .OfType<ulong>().Distinct().ToList();
        foreach (var nodeId in nodes)
        {
            if (NodeAnsweredThisGeneration(nodeId)) await ReapplyVendorPacksAsync(nodeId, ct).ConfigureAwait(false);
        }
    }

    private void ForgetVendorPackStateFor(ulong nodeId)
    {
        _vendorPlans.TryRemove(nodeId, out _);
        foreach (var key in _vendorStateTargets.Keys.Where(k => k.NodeId == nodeId))
            _vendorStateTargets.TryRemove(key, out _);
        foreach (var sourceId in _lastPublishedBase.Keys)
        {
            if (!TryParseDeviceAddress(sourceId, out var owner, out _) || owner != nodeId) continue;
            _lastPublishedBase.TryRemove(sourceId, out _);
            _publishedVendorSignature.TryRemove(sourceId, out _);
            _vendorDecorationIssues.TryRemove(sourceId, out _);
        }
    }

    private async Task<VendorPackView?> BuildVendorPackViewAsync(IReadOnlyList<StoredNode> nodes, CancellationToken ct)
    {
        var snapshot = _vendorPacks.Current;
        if (_vendorPackSources.Count == 0 && snapshot.Sources.Count == 0) return null;

        var now = _timeProvider.GetUtcNow();
        var plans = new Dictionary<ulong, VendorNodePlan>();
        foreach (var node in nodes)
        {
            try
            {
                plans[node.NodeId] = VendorBindingEngine.Plan(node, snapshot, now);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "[MatterPlugin:{InstanceId}] The endpoint view could not plan vendor packs "
                    + "for node {NodeId}; the rest of the view still renders.", _instanceId, node.NodeId);
            }
        }

        var reported = new HashSet<(string SourceId, string Canonical)>();
        var refused = new Dictionary<ulong, IReadOnlyList<VendorPackIssue>>();
        foreach (var (nodeId, plan) in plans)
        {
            foreach (var field in plan.Fields)
            {
                if (field.Binding.StateAttributeId is not { } attributeId) continue;
                var values = _stateAccumulator.Snapshot(field.TargetSourceId)
                    .GetValueOrDefault(field.Binding.ClusterId);
                if (VendorBindingEngine.HasAttribute(values, attributeId))
                    reported.Add((field.TargetSourceId, field.Binding.Canonical));
            }

            var issues = _vendorDecorationIssues
                .Where(e => TryParseDeviceAddress(e.Key, out var owner, out _) && owner == nodeId)
                .OrderBy(e => e.Key, StringComparer.Ordinal)
                .SelectMany(e => e.Value)
                .ToArray();
            if (issues.Length > 0) refused[nodeId] = issues;
        }

        return new VendorPackView(snapshot.Sources, plans, refused, reported,
            await OwnsAdapterSessionAsync(ct).ConfigureAwait(false),
            await VendorSchemaStatusForViewAsync(ct).ConfigureAwait(false), VendorRuntimeIssueCount);
    }

    internal async Task<MatterVendorSchemaLoadResponse?> VendorSchemaStatusForViewAsync(CancellationToken ct)
    {
        if (VendorSchemaStatus is { } mine) return mine;
        if (_healthCache is null) return null;
        try
        {
            var cached = await _healthCache.GetAsync(VendorSchemaStatusCacheKey, ct).ConfigureAwait(false);
            return AnswerFor(MatterAdapterSessionFrames.ReadPayload(cached, Wire.MatterVendorSchemaLoadResponse));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogVendorSchemaStatusUnreadable(_logger, ex, _instanceId);
            return null;
        }
    }

    private static MatterVendorSchemaLoadResponse Bounded(MatterVendorSchemaLoadResponse response) => response with
    {
        Clusters = response.Clusters
            .Select(c => c.Message is null
                ? c
                : c with { Message = ManifestJson.Clip(c.Message, MaxVendorSchemaMessageChars, MaxVendorSchemaMessageChars) })
            .ToArray(),
        ErrorMessage = response.ErrorMessage is { } error
            ? ManifestJson.Clip(error, MaxVendorSchemaMessageChars, MaxVendorSchemaMessageChars)
            : null,
    };

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Vendor pack {Url} fetched ({Hash}).")]
    private static partial void LogVendorPackFetched(ILogger logger, Guid instanceId, string url, string hash);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] Reclaimed the superseded vendor pack bundle {Hash}.")]
    private static partial void LogSupersededBundleReclaimed(ILogger logger, Guid instanceId, string hash);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] Could not reclaim a superseded vendor pack bundle.")]
    private static partial void LogSupersededBundleNotReclaimed(ILogger logger, Exception exception, Guid instanceId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Vendor packs now in force: {Packs}.")]
    private static partial void LogVendorPacksInForce(ILogger logger, Guid instanceId, string packs);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] The vendor schema load found no adapter session ({Reason}); the next tick or reconnect retries it.")]
    private static partial void LogVendorSchemaLoadWithoutSession(ILogger logger, Guid instanceId, string reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] Could not publish the vendor schema status for the other replicas; their view reports that it cannot observe this.")]
    private static partial void LogVendorSchemaStatusNotPublished(ILogger logger, Exception exception, Guid instanceId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] Vendor pack state issue: {Issue}")]
    private static partial void LogVendorStateIssue(ILogger logger, Guid instanceId, VendorPackIssue issue);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] Vendor schema status not readable from the cache.")]
    private static partial void LogVendorSchemaStatusUnreadable(ILogger logger, Exception exception, Guid instanceId);

}

internal sealed record VendorPackRefreshReport(
    bool Stored, bool LeaseElsewhere, bool Changed, IReadOnlyList<string> Sources)
{
    public bool EverySourceAnswered => Sources.All(
        outcome => outcome.EndsWith(": fetched", StringComparison.Ordinal)
            || outcome.EndsWith(": unchanged", StringComparison.Ordinal));
}
