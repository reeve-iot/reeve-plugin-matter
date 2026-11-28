using System;
using System.Collections.Generic;
using System.Diagnostics.Metrics;

namespace Reeve.Plugins.Matter;

internal sealed class MatterMetrics : IDisposable
{
    public const string MeterName = "Reeve.Plugins.Matter";

    public const string InstanceTag = "reeve.plugin.instance";

    private readonly Meter _meter;
    private readonly Counter<long> _commissioning;
    private readonly Histogram<double> _commandLatency;
    private readonly Counter<long> _stateEmitted;

    public MatterMetrics(string meterName = MeterName, string? instanceId = null)
    {
        _meter = new Meter(new MeterOptions(meterName)
        {
            Tags = instanceId is null ? null : [new KeyValuePair<string, object?>(InstanceTag, instanceId)],
        });
        _commissioning = _meter.CreateCounter<long>(
            "reeve_matter_commissioning_total", description: "Commission device runs the adapter answered, by outcome.");
        _commandLatency = _meter.CreateHistogram<double>(
            "reeve_matter_command_latency_ms", unit: "ms", description: "Latency of Matter cluster write/invoke commands.");
        _stateEmitted = _meter.CreateCounter<long>(
            "reeve_matter_state_emitted_total", description: "Device states published to Reeve (attribute reports, poll, discovery, read-back after a command).");
    }

    internal Meter Meter => _meter;

    public void Dispose() => _meter.Dispose();

    public void Commission(bool success) =>
        _commissioning.Add(1, new KeyValuePair<string, object?>("outcome", success ? "success" : "failure"));

    public void CommandLatency(string op, bool success, double ms) =>
        _commandLatency.Record(ms, new KeyValuePair<string, object?>("op", op), new KeyValuePair<string, object?>("result", success ? "ok" : "fail"));

    public void StateEmitted(bool online) =>
        _stateEmitted.Add(1, new KeyValuePair<string, object?>("online", online ? "true" : "false"));
}
