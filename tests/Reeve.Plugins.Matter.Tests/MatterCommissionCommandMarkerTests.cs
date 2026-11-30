using System.Collections.Concurrent;
using AwesomeAssertions;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterCommissionCommandMarkerTests
{
    private static readonly TimeSpan PastLifetime = MatterCommissionCommandMarker.Lifetime + TimeSpan.FromSeconds(1);

    public static TheoryData<bool> Variants => new() { true, false };

    [Theory]
    [MemberData(nameof(Variants))]
    public async Task A_recorded_command_is_read_back_for_its_flow_only(bool viaCache)
    {
        var (marker, _, _, _) = Build(viaCache);
        var command = Guid.NewGuid();

        await marker.RecordAsync("flow-1", command, CancellationToken.None);

        (await marker.ReadAsync("flow-1", CancellationToken.None)).Should().Be(command);
        (await marker.ReadAsync("flow-2", CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task The_cache_holds_the_record_for_as_long_as_the_pairing_can_run()
    {
        var (marker, cache, _, _) = Build(viaCache: true);

        await marker.RecordAsync("flow-1", Guid.NewGuid(), CancellationToken.None);

        cache.Ttls.Should().ContainSingle().Which.Should().BeGreaterThan(MatterPlugin.CommissionAwaitTimeout);
    }

    [Theory]
    [MemberData(nameof(Variants))]
    public async Task A_record_past_its_lifetime_names_nothing(bool viaCache)
    {
        var (marker, _, _, time) = Build(viaCache);
        await marker.RecordAsync("flow-1", Guid.NewGuid(), CancellationToken.None);

        time.Advance(PastLifetime);

        (await marker.ReadAsync("flow-1", CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task Writing_a_record_sweeps_the_expired_ones_out_of_storage()
    {
        var (marker, _, storage, time) = Build(viaCache: false);
        await marker.RecordAsync("old-flow", Guid.NewGuid(), CancellationToken.None);
        await marker.MarkEndedAsync("old-flow", CancellationToken.None);
        time.Advance(PastLifetime);

        await marker.RecordAsync("new-flow", Guid.NewGuid(), CancellationToken.None);

        storage.Keys.Should().ContainSingle();
    }

    [Fact]
    public async Task An_end_note_is_written_without_sweeping_the_expired_records()
    {
        var (marker, _, storage, time) = Build(viaCache: false);
        await marker.RecordAsync("old-flow", Guid.NewGuid(), CancellationToken.None);
        time.Advance(PastLifetime);

        await marker.MarkEndedAsync("flow-1", CancellationToken.None);

        storage.Keys.Should().HaveCount(2, "the hook leaves the sweep to the next command record");
    }

    [Theory]
    [MemberData(nameof(Variants))]
    public async Task Clearing_removes_the_record_of_that_command(bool viaCache)
    {
        var (marker, _, _, _) = Build(viaCache);
        var command = Guid.NewGuid();
        await marker.RecordAsync("flow-1", command, CancellationToken.None);

        await marker.ClearAsync("flow-1", command);

        (await marker.ReadAsync("flow-1", CancellationToken.None)).Should().BeNull();
    }

    [Theory]
    [MemberData(nameof(Variants))]
    public async Task Clearing_leaves_a_record_that_names_another_command(bool viaCache)
    {
        var (marker, _, _, _) = Build(viaCache);
        var newer = Guid.NewGuid();
        await marker.RecordAsync("flow-1", newer, CancellationToken.None);

        await marker.ClearAsync("flow-1", Guid.NewGuid());

        (await marker.ReadAsync("flow-1", CancellationToken.None)).Should().Be(newer);
    }

    [Fact]
    public async Task A_cache_that_hangs_does_not_hold_up_the_end_of_a_pairing_past_the_bound()
    {
        var (marker, cache, _, time) = Build(viaCache: true);
        var command = Guid.NewGuid();
        await marker.RecordAsync("flow-1", command, CancellationToken.None);
        cache.HangRemove = true;

        var clear = marker.ClearAsync("flow-1", command);
        clear.IsCompleted.Should().BeFalse();
        time.Advance(MatterCommissionCommandMarker.ClearBound);

        await clear.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Theory]
    [MemberData(nameof(Variants))]
    public async Task A_flow_the_host_ended_is_told_apart_from_one_it_did_not(bool viaCache)
    {
        var (marker, _, _, time) = Build(viaCache);

        await marker.MarkEndedAsync("flow-1", CancellationToken.None);

        (await marker.WasEndedAsync("flow-1", CancellationToken.None)).Should().BeTrue();
        (await marker.WasEndedAsync("flow-2", CancellationToken.None)).Should().BeFalse();
        (await marker.ReadAsync("flow-1", CancellationToken.None)).Should().BeNull("an end note names no command");
        time.Advance(PastLifetime);
        (await marker.WasEndedAsync("flow-1", CancellationToken.None)).Should().BeFalse();
    }

    [Fact]
    public async Task A_cache_that_fails_on_read_answers_nothing_and_logs_only_the_exception_type()
    {
        var logs = new List<string>();
        var (marker, cache, _, _) = Build(viaCache: true, logs);
        cache.FailReads = true;

        (await marker.ReadAsync("flow-1", CancellationToken.None)).Should().BeNull();

        logs.Should().NotBeEmpty().And.OnlyContain(line => line.Contains(nameof(InvalidOperationException)) && !line.Contains("cache down"));
    }

    private static (MatterCommissionCommandMarker Marker, FakeCommissionCache Cache, FakeObjectStorage Storage, ManualTimeProvider Time)
        Build(bool viaCache, List<string>? logs = null)
    {
        var cache = new FakeCommissionCache();
        var storage = new FakeObjectStorage();
        var time = new ManualTimeProvider();
        var marker = new MatterCommissionCommandMarker(Guid.NewGuid(), viaCache ? cache : null, viaCache ? null : storage, time,
            new CapturingLogger(logs ?? []));
        return (marker, cache, storage, time);
    }
}

internal sealed class FakeCommissionCache : IPluginDistributedCache
{
    private readonly ConcurrentDictionary<string, string> _entries = new(StringComparer.Ordinal);

    public ConcurrentBag<TimeSpan> Ttls { get; } = [];
    public bool FailReads { get; set; }
    public bool HangRemove { get; set; }

    public Task<string?> GetAsync(string key, CancellationToken ct) =>
        FailReads ? throw new InvalidOperationException("cache down") : Task.FromResult(_entries.TryGetValue(key, out var v) ? v : null);

    public Task SetAsync(string key, string value, TimeSpan? ttl, CancellationToken ct)
    {
        _entries[key] = value;
        if (ttl is { } lifetime) Ttls.Add(lifetime);
        return Task.CompletedTask;
    }

    public Task<bool> TrySetAsync(string key, string value, TimeSpan? ttl, CancellationToken ct) =>
        Task.FromResult(_entries.TryAdd(key, value));

    public Task<string?> GetDeleteAsync(string key, CancellationToken ct) => GetAsync(key, ct);

    public async Task RemoveAsync(string key, CancellationToken ct)
    {
        if (HangRemove) await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
        _entries.TryRemove(key, out _);
    }
}
