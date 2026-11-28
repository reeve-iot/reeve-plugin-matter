using NSubstitute;
using Reeve.Adapters.Protocol;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Cluster;
using Reeve.PluginAbstractions.ObjectStorage;

namespace Reeve.Plugins.Matter.Tests;

internal static class MatterTestHostExtensions
{
    public static IPluginHostServices WithObjectStorage(this IPluginHostServices host, IObjectStorage storage)
    {
        var access = Substitute.For<IObjectStorageAccess>();
        access.Storage.Returns(storage);
        host.TryGet<IObjectStorageAccess>().Returns(access);
        return host;
    }

    public static IPluginHostServices WithDistributedCache(this IPluginHostServices host, IPluginDistributedCache cache)
    {
        host.TryGet<IPluginDistributedCache>().Returns(cache);
        return host;
    }

    public static IPluginHostServices WithoutDistributedCache(this IPluginHostServices host)
    {
        host.TryGet<IPluginDistributedCache>().Returns((IPluginDistributedCache?)null);
        return host;
    }

    public static IPluginHostServices WithHttpEgress(this IPluginHostServices host, HttpMessageHandler handler)
    {
        var egress = Substitute.For<IHttpEgress>();
        egress.CreateHttpClient(Arg.Any<PluginHttpClientOptions?>()).Returns(_ => new HttpClient(handler, disposeHandler: false));
        host.TryGet<IHttpEgress>().Returns(egress);
        return host;
    }

    public static IPluginHostServices WithoutHttpEgress(this IPluginHostServices host)
    {
        host.TryGet<IHttpEgress>().Returns((IHttpEgress?)null);
        return host;
    }

    public static IPluginHostServices WithoutConnectionOwnership(this IPluginHostServices host)
    {
        host.TryGet<IPluginConnectionOwnership>().Returns((IPluginConnectionOwnership?)null);
        return host;
    }

    public static IPluginHostServices WithConnectionOwnership(
        this IPluginHostServices host, IPluginConnectionOwnership ownership)
    {
        host.TryGet<IPluginConnectionOwnership>().Returns(ownership);
        return host;
    }

    public static IPluginHostServices WithWorkloadCommandSender(this IPluginHostServices host, IWorkloadCommandSender sender)
    {
        host.TryGet<IWorkloadCommandSender>().Returns(sender);
        return host;
    }

    public static IPluginHostServices WithObservationView(this IPluginHostServices host, ObservationFreshness freshness)
    {
        var view = Substitute.For<IWorkloadObservationView>();
        view.GetFreshnessAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(ValueTask.FromResult(freshness));
        view.CatchUpAsync(Arg.Any<Guid>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>()).Returns(ValueTask.FromResult(freshness));
        host.TryGet<IWorkloadObservationView>().Returns(view);
        return host;
    }

    public static IPluginHostServices WithObservationView(
        this IPluginHostServices host, IWorkloadObservationView view)
    {
        host.TryGet<IWorkloadObservationView>().Returns(view);
        return host;
    }

    public static IPluginHostServices WithoutObservationView(this IPluginHostServices host)
    {
        host.TryGet<IWorkloadObservationView>().Returns((IWorkloadObservationView?)null);
        return host;
    }

    public static IPluginHostServices WithAdapterLink(this IPluginHostServices host, IAdapterLink connection)
        => WithWorkloadCommandSender(host, new NoopCommandSender());

    private sealed class NoopCommandSender : IWorkloadCommandSender
    {
        public ValueTask<WorkloadCommandDispatch> SendAdapterCommandAsync(string workloadId, AdapterCommand command, CancellationToken ct)
            => ValueTask.FromResult(new WorkloadCommandDispatch(WorkloadCommandDispatchOutcome.Delivered, 1, 1, 0));

        public Task<WorkloadCommandAwaitResult> SendAdapterCommandAndAwaitAsync(string workloadId, AdapterCommand command, TimeSpan timeout, CancellationToken ct)
            => Task.FromResult(new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.NoSession, null!));
    }
}
