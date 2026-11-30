using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Actions;
using Reeve.PluginAbstractions.Configuration;
using Reeve.PluginAbstractions.Diagnostics;
using Reeve.PluginAbstractions.Repairs;
using Reeve.Plugins.Matter;
using System.Reflection;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class AuditAndLayeringTests
{
    private static async Task RunToCompletionAsync(IInstanceActionFlow flow, InstanceActionContext context)
    {
        for (var i = 0; i < 200; i++)
        {
            var result = await flow.SubmitAsync(
                "commission-run", new Dictionary<string, object?>(), context, CancellationToken.None);
            if (result is not ConfigFlowResult.Poll) return;
            await Task.Delay(20);
        }

        throw new InvalidOperationException("the run step never left the Poll state");
    }

    [Fact]
    public async Task CommissionStep_WithoutAdapter_EmitsStartedThenFailed()
    {
        var emittedActions = new List<string>();
        var auditSink = Substitute.For<IPluginAuditSink>();
        auditSink.WriteAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<Guid?>(),
            Arg.Any<object?>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                emittedActions.Add(ci.ArgAt<string>(0));
                return Task.CompletedTask;
            });

        var (flow, _) = BuildFlow(auditSink: auditSink);

        var priorAnswers = new Dictionary<string, IReadOnlyDictionary<string, object?>>
        {
            ["commission-form"] = new Dictionary<string, object?>
            {
                ["SetupPayload"] = "34970112332",
                ["NodeLabel"] = "Test Device"
            }
        };

        var context = BuildContext(auditSink: auditSink, priorAnswers: priorAnswers);

        await RunToCompletionAsync(flow, context);

        emittedActions.Should().Equal("matter.commissioning.started", "matter.commissioning.failed");
    }

    [Fact]
    public async Task CommissionStep_ThatNeverReachedADevice_RecordsNoFabric()
    {
        var emittedActions = new List<string>();
        var auditSink = Substitute.For<IPluginAuditSink>();
        auditSink.WriteAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<Guid?>(),
            Arg.Any<object?>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                emittedActions.Add(ci.ArgAt<string>(0));
                return Task.CompletedTask;
            });

        var (flow, _) = BuildFlow(auditSink: auditSink);

        var priorAnswers = new Dictionary<string, IReadOnlyDictionary<string, object?>>
        {
            ["commission-form"] = new Dictionary<string, object?>
            {
                ["SetupPayload"] = "34970112332"
            }
        };

        await RunToCompletionAsync(
            flow, BuildContext(auditSink: auditSink, priorAnswers: priorAnswers));

        emittedActions.Should().Contain("matter.commissioning.started");
        emittedActions.Should().NotContain("matter.fabric.created",
            "no fabric may be recorded for a pairing that never reached a device");
    }

    [Fact]
    public async Task RestartAdapterFlow_Step1_EmitsAdapterRestartedEvent()
    {
        var emittedActions = new List<string>();
        var auditSink = Substitute.For<IPluginAuditSink>();
        auditSink.WriteAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<Guid?>(),
            Arg.Any<object?>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                emittedActions.Add(ci.ArgAt<string>(0));
                return Task.CompletedTask;
            });

        var plugin = BuildPlugin();
        var flows = new MatterRepairFlows(plugin);
        var flow = flows.RepairFlows.First(f => f.RepairFlowId == "matter_restart_adapter");

        await flow.SubmitAsync("confirm-restart",
            new Dictionary<string, object?>(),
            BuildRepairContext(plugin, auditSink: auditSink),
            CancellationToken.None);

        emittedActions.Should().Contain("matter.adapter.restart_requested");
    }

    [Fact]
    public void PluginSource_DoesNotContainNpgsqlOrDbContext()
    {
        var pluginAssembly = typeof(MatterPlugin).Assembly;
        var references = pluginAssembly.GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .ToList();

        references.Should().NotContain(
            a => a.Contains("Npgsql", StringComparison.OrdinalIgnoreCase),
            "Reeve.Plugins.Matter must NOT reference Npgsql — persistence goes through IObjectStorage");

        references.Should().NotContain(
            a => a.Contains("EntityFrameworkCore", StringComparison.OrdinalIgnoreCase),
            "Reeve.Plugins.Matter must NOT reference EntityFrameworkCore directly");
    }

    [Fact]
    public void PluginSource_DoesNotContainInfrastructureAssemblyReference()
    {
        var pluginAssembly = typeof(MatterPlugin).Assembly;
        var references = pluginAssembly.GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .ToList();

        references.Should().NotContain(
            a => a.Contains("Reeve.Infrastructure", StringComparison.OrdinalIgnoreCase),
            "Reeve.Plugins.Matter must NOT reference Reeve.Infrastructure");

        references.Should().NotContain(
            a => a.Contains("Reeve.Application", StringComparison.OrdinalIgnoreCase),
            "Reeve.Plugins.Matter must NOT reference Reeve.Application");
    }

    [Fact]
    public void PluginAssembly_DoesNotContainDbContext_AsType()
    {
        var pluginAssembly = typeof(MatterPlugin).Assembly;
        var dbContextType = AppDomain.CurrentDomain.GetAssemblies()
            .SelectMany(a =>
            {
                try { return a.GetTypes(); }
                catch { return Type.EmptyTypes; }
            })
            .FirstOrDefault(t => t.FullName == "Microsoft.EntityFrameworkCore.DbContext");

        if (dbContextType is null)
            return;

        var types = pluginAssembly.GetTypes();
        types.Should().NotContain(
            t => dbContextType.IsAssignableFrom(t),
            "no type in Reeve.Plugins.Matter must derive from DbContext");
    }

    [Fact]
    public void MatterFabricStore_DoesNotUsesDbContext()
    {
        var storeType = typeof(MatterFabricStore);
        var fields = storeType.GetFields(BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Public);
        var properties = storeType.GetProperties(BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Public);

        fields.Should().NotContain(
            f => f.FieldType.Name.Contains("DbContext"),
            "MatterFabricStore must not store a DbContext reference");
        properties.Should().NotContain(
            p => p.PropertyType.Name.Contains("DbContext"),
            "MatterFabricStore must not expose a DbContext property");
    }

    [Fact]
    public void PluginAssembly_DoesNotReferenceAdapterMicroservice()
    {
        var pluginAssembly = typeof(MatterPlugin).Assembly;
        var references = pluginAssembly.GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .ToList();

        references.Should().NotContain(
            a => a.Contains("Reeve.Adapters.Matter", StringComparison.OrdinalIgnoreCase),
            "Reeve.Plugins.Matter must not directly reference the Matter adapter microservice assembly");
    }

    [Fact]
    public void MatterPlugin_ImplementsExpectedInterfaces()
    {
        var pluginType = typeof(MatterPlugin);
        pluginType.Should().Implement<IInputPlugin>("MatterPlugin must implement IInputPlugin");
        pluginType.Should().Implement<IOutputPlugin>("MatterPlugin must implement IOutputPlugin");
        pluginType.Should().Implement<IPluginDiagnostics>("MatterPlugin must implement IPluginDiagnostics");
        pluginType.Should().Implement<Reeve.PluginAbstractions.Actions.IInstanceActionFlowProvider>(
            "MatterPlugin must expose the commission action flow");
        pluginType.Should().Implement<Reeve.PluginAbstractions.Views.IPluginViewProvider>(
            "MatterPlugin must expose the status view");
        pluginType.Should().Implement<Reeve.PluginAbstractions.Navigation.IPluginNavigationProvider>(
            "MatterPlugin must contribute a sidebar nav entry");
        pluginType.Should().Implement<Reeve.PluginAbstractions.Cameras.ICameraWebRtcSource>(
            "MatterPlugin must be what the host finds when it looks for a camera that negotiates");
        pluginType.Should().Implement<Reeve.PluginAbstractions.Cameras.ICameraPlaneIngestSource>(
            "MatterPlugin must be what the host finds when it asks how the media plane may get a camera");
    }

    [Fact]
    public void MatterPluginFactory_ImplementsExpectedInterfaces()
    {
        var factoryType = typeof(MatterPluginFactory);
        factoryType.Should().Implement<IPluginFactory>("MatterPluginFactory must implement IPluginFactory");
        factoryType.Should().Implement<IRepairFlowFactory>("MatterPluginFactory must implement IRepairFlowFactory");
        factoryType.Should().NotImplement<IConfigFlowFactory>(
            "MatterPluginFactory must NOT implement IConfigFlowFactory — instance creation is config-only");
    }

    [Fact]
    public void MatterPluginFactory_PluginTypeId_IsMatter()
    {
        var factory = new MatterPluginFactory();
        factory.PluginTypeId.Should().Be("matter");
    }

    private static (Reeve.PluginAbstractions.Actions.IInstanceActionFlow flow, MatterPlugin plugin) BuildFlow(
        IPluginAuditSink? auditSink = null)
    {
        var sink = auditSink ?? NullAuditSink.Instance;

        var host = Substitute.For<IPluginHostServices>();
        host.Logger.Returns(NullLogger.Instance);
        host.AuditSink.Returns(sink);
        host.WithObjectStorage(new FakeObjectStorage());

        var plugin = new MatterPlugin(Guid.NewGuid(),
            new Dictionary<string, string>(),
            host);
        return (new HostResolvedActionFlow(plugin, "commission"), plugin);
    }

    private static MatterPlugin BuildPlugin()
    {
        var host = Substitute.For<IPluginHostServices>();
        host.Logger.Returns(NullLogger.Instance);
        host.AuditSink.Returns(NullAuditSink.Instance);
        host.WithObjectStorage(new FakeObjectStorage());

        return new MatterPlugin(Guid.NewGuid(),
            new Dictionary<string, string>(),
            host);
    }

    private static Reeve.PluginAbstractions.Actions.InstanceActionContext BuildContext(
        IPluginAuditSink? auditSink = null,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>>? priorAnswers = null)
    {
        var sink = auditSink ?? NullAuditSink.Instance;

        var issueRegistry = Substitute.For<IPluginIssueRegistry>();
        issueRegistry.ClearIssueAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);

        var host = Substitute.For<IPluginHostServices>();
        host.AuditSink.Returns(sink);
        host.IssueRegistry.Returns(issueRegistry);
        host.Logger.Returns(NullLogger.Instance);
        host.WithObjectStorage(new FakeObjectStorage());

        return new Reeve.PluginAbstractions.Actions.InstanceActionContext
        {
            FlowId = $"test-flow-{Guid.NewGuid():N}",
            UserId = Guid.NewGuid(),
            PluginInstanceId = Guid.NewGuid(),
            ActionId = "commission",
            PriorStepAnswers = priorAnswers ?? new Dictionary<string, IReadOnlyDictionary<string, object?>>(),
            HostServices = host
        };
    }

    private static RepairFlowContext BuildRepairContext(
        MatterPlugin plugin,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>>? priorAnswers = null,
        IPluginAuditSink? auditSink = null)
    {
        var sink = auditSink ?? NullAuditSink.Instance;
        var issueRegistry = Substitute.For<IPluginIssueRegistry>();
        issueRegistry.ClearIssueAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);

        var host = Substitute.For<IPluginHostServices>();
        host.AuditSink.Returns(sink);
        host.IssueRegistry.Returns(issueRegistry);
        host.Logger.Returns(NullLogger.Instance);
        host.WithObjectStorage(new FakeObjectStorage());

        return new RepairFlowContext
        {
            FlowId = "test-repair-flow",
            UserId = Guid.NewGuid(),
            PluginInstanceId = Guid.NewGuid(),
            RepairFlowId = "test",
            IssueId = Guid.NewGuid(),
            PriorStepAnswers = priorAnswers ?? new Dictionary<string, IReadOnlyDictionary<string, object?>>(),
            HostServices = host
        };
    }
}
