using System.Collections.Concurrent;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Reeve.Adapters.Protocol;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterWorkloadRoutingTests
{
    private sealed class CapturingCommandSender : IWorkloadCommandSender
    {
        public ConcurrentBag<string> AwaitWorkloadIds { get; } = new();
        public ConcurrentBag<string> FireWorkloadIds { get; } = new();

        public ValueTask<WorkloadCommandDispatch> SendAdapterCommandAsync(string workloadId, AdapterCommand command, CancellationToken ct)
        {
            FireWorkloadIds.Add(workloadId);
            return ValueTask.FromResult(new WorkloadCommandDispatch(WorkloadCommandDispatchOutcome.Delivered, 1, 1, 0));
        }

        public Task<WorkloadCommandAwaitResult> SendAdapterCommandAndAwaitAsync(
            string workloadId, AdapterCommand command, TimeSpan timeout, CancellationToken ct)
        {
            AwaitWorkloadIds.Add(workloadId);
            var response = MatterAdapterSessionFrames.ToResponse(
                new MatterDiscoverResponse(command.CorrelationId, Success: true, Devices: []), MatterProtocolJson.Default.MatterDiscoverResponse,
                command.CorrelationId, success: true);
            return Task.FromResult(new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.Completed, response));
        }
    }

    private static IPluginHostServices BuildHost()
    {
        var host = Substitute.For<IPluginHostServices>();
        host.Logger.Returns(NullLogger.Instance);
        host.AuditSink.Returns(Substitute.For<IPluginAuditSink>());
        host.DeviceEvents.Returns(Substitute.For<IDeviceEventSink>());
        host.IssueRegistry.Returns(Substitute.For<Reeve.PluginAbstractions.Repairs.IPluginIssueRegistry>());
        return host;
    }

    private static MatterPlugin BuildPlugin(IReadOnlyDictionary<string, string> config, CapturingCommandSender sender)
    {
        var plugin = new MatterPlugin(Guid.NewGuid(), config, BuildHost());
        MatterPluginTestSeam.InjectCommandSender(plugin, sender);
        return plugin;
    }

    [Fact]
    public async Task Command_routing_uses_the_manifest_workload_id()
    {
        var sender = new CapturingCommandSender();
        var plugin = BuildPlugin(new Dictionary<string, string>(), sender);

        await plugin.DiscoverAsync(timeoutSeconds: 5, CancellationToken.None);

        sender.AwaitWorkloadIds.Should().NotBeEmpty().And.OnlyContain(id => id == "matter-adapter",
            because: "the plugin must route commands by the manifest workload id (deployment.workloads[0].id), " +
                     "or the backend returns NoTarget");
    }

    [Fact]
    public void Every_declared_parameter_carries_a_section()
    {
        var json = TryReadManifest();
        if (json is null) return;

        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var parameters = doc.RootElement
            .GetProperty("deployment").GetProperty("workloads")[0]
            .GetProperty("parameters");

        var missing = parameters.EnumerateArray()
            .Where(p => !p.TryGetProperty("section", out var s)
                        || s.ValueKind != System.Text.Json.JsonValueKind.String
                        || string.IsNullOrWhiteSpace(s.GetString()))
            .Select(p => p.GetProperty("name").GetString())
            .ToArray();

        missing.Should().BeEmpty(
            because: "a parameter with no section renders in the unlabelled block ABOVE every author heading");
    }

    [Fact]
    public void Parameters_are_declared_contiguously_per_section()
    {
        var json = TryReadManifest();
        if (json is null) return;

        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var sections = doc.RootElement
            .GetProperty("deployment").GetProperty("workloads")[0]
            .GetProperty("parameters")
            .EnumerateArray()
            .Select(p => p.GetProperty("section").GetString())
            .ToArray();

        var runs = new List<string?>();
        foreach (var s in sections)
        {
            if (runs.Count == 0 || runs[^1] != s) runs.Add(s);
        }

        runs.Should().OnlyHaveUniqueItems(
            because: "each section should appear as one contiguous run so the manifest reads in render order");
    }

    private static string? TryReadManifest()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "reeve-plugin.json")))
            dir = dir.Parent;
        var path = dir is null ? null : Path.Combine(dir.FullName, "reeve-plugin.json");
        return path is not null && File.Exists(path) ? File.ReadAllText(path) : null;
    }
}
