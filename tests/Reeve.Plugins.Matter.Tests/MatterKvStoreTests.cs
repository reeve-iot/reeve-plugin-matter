using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions.ObjectStorage;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public class MatterKvStoreTests
{
    private static readonly Guid WriterA = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid WriterB = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");

    private static readonly Guid InstanceA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid InstanceB = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static MatterKvStore StoreOver(IObjectStorage storage, Guid? instanceId = null)
        => new(instanceId ?? InstanceA, storage, NullLogger.Instance);

    private static MatterKvRequest Load() =>
        new(Guid.NewGuid(), MatterKvOps.Load, WriterId: WriterA);

    private static MatterKvRequest Save(long expectedGeneration, byte[] bytes, Guid? writer = null) =>
        new(Guid.NewGuid(), MatterKvOps.Save, expectedGeneration, writer ?? WriterA, bytes);

    private static MatterKvRequest Check(long expectedGeneration, Guid writer) =>
        new(Guid.NewGuid(), MatterKvOps.Check, expectedGeneration, writer);

    [Fact]
    public async Task Load_on_a_fresh_install_succeeds_with_generation_zero_and_no_payload()
    {
        var response = await StoreOver(new FakeObjectStorage()).HandleAsync(Load());

        response.Success.Should().BeTrue();
        response.Generation.Should().Be(0);
        response.Store.Should().BeNull();
    }

    [Fact]
    public async Task Save_then_load_round_trips_the_opaque_bytes_verbatim()
    {
        var storage = new FakeObjectStorage();
        var store = StoreOver(storage);
        var payload = new byte[] { 0x00, 0x7F, 0x80, 0xFF, 0x01 };

        var saved = await store.HandleAsync(Save(0, payload));
        saved.Success.Should().BeTrue();
        saved.Generation.Should().Be(1);

        var loaded = await store.HandleAsync(Load());
        loaded.Success.Should().BeTrue();
        loaded.Generation.Should().Be(1);
        loaded.WriterId.Should().Be(WriterA);
        loaded.Store.Should().Equal(payload);
    }

    [Fact]
    public async Task The_stored_object_is_written_Sensitive()
    {
        var storage = new FakeObjectStorage();
        await StoreOver(storage).HandleAsync(Save(0, [1, 2, 3]));

        storage.GetSensitiveFlag(MatterKvStore.KeyFor(InstanceA)).Should().BeTrue();
    }

    [Fact]
    public async Task Save_with_a_stale_generation_is_refused_and_names_the_other_writer()
    {
        var storage = new FakeObjectStorage();
        var store = StoreOver(storage);
        await store.HandleAsync(Save(0, [1], WriterA));

        var conflict = await store.HandleAsync(Save(0, [2], WriterB));

        conflict.Success.Should().BeFalse();
        conflict.ErrorCode.Should().Be(MatterKvErrorCodes.GenerationConflict);
        conflict.Generation.Should().Be(1);
        conflict.WriterId.Should().Be(WriterA);
    }

    [Fact]
    public async Task A_refused_save_does_not_touch_the_stored_bytes()
    {
        var storage = new FakeObjectStorage();
        var store = StoreOver(storage);
        await store.HandleAsync(Save(0, [1, 1, 1], WriterA));

        await store.HandleAsync(Save(0, [2, 2, 2], WriterB));

        var loaded = await store.HandleAsync(Load());
        loaded.Store.Should().Equal([1, 1, 1]);
        loaded.Generation.Should().Be(1);
    }

    [Fact]
    public async Task Concurrent_saves_from_one_adapter_cannot_both_win()
    {
        var storage = new FakeObjectStorage();
        var store = StoreOver(storage);

        var results = await Task.WhenAll(
            store.HandleAsync(Save(0, [1], WriterA)),
            store.HandleAsync(Save(0, [2], WriterA)));

        results.Count(r => r.Success).Should().Be(1);
        results.Count(r => r.ErrorCode == MatterKvErrorCodes.GenerationConflict).Should().Be(1);
        (await store.HandleAsync(Load())).Generation.Should().Be(1);
    }

    [Fact]
    public async Task A_save_nobody_else_raced_does_not_read_the_stored_bytes()
    {
        var storage = new CountingStorage(new FakeObjectStorage());
        var store = StoreOver(storage);
        (await store.HandleAsync(Load())).Success.Should().BeTrue();
        (await store.HandleAsync(Save(0, [1]))).Success.Should().BeTrue();
        storage.ByteReads = 0;

        (await store.HandleAsync(Save(1, [2]))).Generation.Should().Be(2);
        (await store.HandleAsync(Save(2, [3]))).Generation.Should().Be(3);

        storage.ByteReads.Should().Be(0);
    }

    [Fact]
    public async Task A_save_through_another_backend_replica_is_still_detected_as_a_conflict()
    {
        var storage = new FakeObjectStorage();
        var replica0 = StoreOver(storage);
        var replica1 = StoreOver(storage);
        await replica0.HandleAsync(Save(0, [1, 1], WriterA));
        (await replica1.HandleAsync(Load())).Generation.Should().Be(1);

        await replica0.HandleAsync(Save(1, [2, 2], WriterA));
        var stale = await replica1.HandleAsync(Save(1, [3, 3], WriterB));

        stale.Success.Should().BeFalse();
        stale.ErrorCode.Should().Be(MatterKvErrorCodes.GenerationConflict);
        stale.Generation.Should().Be(2);
        stale.WriterId.Should().Be(WriterA);
        (await replica0.HandleAsync(Load())).Store.Should().Equal([2, 2]);
    }

    [Fact]
    public async Task An_adapter_whose_session_moves_back_to_an_earlier_replica_keeps_saving()
    {
        var storage = new FakeObjectStorage();
        var replica0 = StoreOver(storage);
        var replica1 = StoreOver(storage);
        await replica0.HandleAsync(Save(0, [1], WriterA));
        await replica1.HandleAsync(Save(1, [2], WriterA));

        var back = await replica0.HandleAsync(Save(2, [3], WriterA));

        back.Success.Should().BeTrue();
        back.Generation.Should().Be(3);
    }

    [Fact]
    public async Task A_save_that_throws_after_landing_is_not_mistaken_for_the_previous_generation()
    {
        var storage = new CountingStorage(new FakeObjectStorage());
        var store = StoreOver(storage);
        await store.HandleAsync(Save(0, [1], WriterA));
        storage.ThrowAfterNextPut = true;

        (await store.HandleAsync(Save(1, [2], WriterA))).Success.Should().BeFalse();
        var second = await store.HandleAsync(Save(1, [3], WriterB));

        second.ErrorCode.Should().Be(MatterKvErrorCodes.GenerationConflict);
        second.Generation.Should().Be(2);
    }

    [Fact]
    public async Task A_check_answers_as_a_save_would_without_writing()
    {
        var storage = new CountingStorage(new FakeObjectStorage());
        var replica0 = StoreOver(storage);
        var replica1 = StoreOver(storage);
        await replica0.HandleAsync(Save(0, [1], WriterA));
        await replica1.HandleAsync(Load());
        await replica0.HandleAsync(Save(1, [2], WriterA));
        var before = await storage.GetMetadataAsync(MatterKvStore.KeyFor(InstanceA));

        var current = await replica0.HandleAsync(Check(2, WriterA));
        var stale = await replica1.HandleAsync(Check(1, WriterB));

        current.Success.Should().BeTrue();
        current.Generation.Should().Be(2);
        stale.ErrorCode.Should().Be(MatterKvErrorCodes.GenerationConflict);
        stale.Generation.Should().Be(2);
        stale.WriterId.Should().Be(WriterA);
        (await storage.GetMetadataAsync(MatterKvStore.KeyFor(InstanceA))).Should().Be(before);
    }

    [Fact]
    public async Task A_stored_envelope_loads_whatever_its_base64_contains()
    {
        var storage = new FakeObjectStorage();
        var payload = new byte[] { 0xFB, 0xEF, 0xBE, 0x2F };
        await storage.PutBytesAsync(MatterKvStore.KeyFor(InstanceA), Envelope(generation: 4, payload));

        var loaded = await StoreOver(storage).HandleAsync(Load());

        loaded.Generation.Should().Be(4);
        loaded.Store.Should().Equal(payload);
    }

    [Fact]
    public async Task The_persisted_envelope_holds_the_payload_as_base64()
    {
        var storage = new FakeObjectStorage();
        var payload = new byte[] { 0x00, 0xFB, 0xFF, 0x3E };
        await StoreOver(storage).HandleAsync(Save(0, payload));

        using var json = JsonDocument.Parse(await storage.GetBytesAsync(MatterKvStore.KeyFor(InstanceA)));

        Convert.FromBase64String(json.RootElement.GetProperty("store").GetString()!).Should().Equal(payload);
        json.RootElement.GetProperty("generation").GetInt64().Should().Be(1);
    }

    [Fact]
    public async Task Without_the_storage_capability_it_refuses_permanently_rather_than_throwing()
    {
        var response = await new MatterKvStore(InstanceA, storage: null, NullLogger.Instance).HandleAsync(Load());

        response.Success.Should().BeFalse();
        response.ErrorCode.Should().Be(MatterKvErrorCodes.StorageUnavailable);
    }

    [Fact]
    public async Task A_host_storage_migration_is_reported_as_transient_and_never_escapes()
    {
        var storage = new ThrowingStorage(new ObjectStorageMigrationInProgressException("migrating"));
        var response = await StoreOver(storage).HandleAsync(Save(0, [1]));

        response.Success.Should().BeFalse();
        response.ErrorCode.Should().Be(MatterKvErrorCodes.MigrationInProgress);
    }

    [Fact]
    public async Task An_unknown_op_is_rejected_rather_than_guessed()
    {
        var response = await StoreOver(new FakeObjectStorage())
            .HandleAsync(new MatterKvRequest(Guid.NewGuid(), "truncate", WriterId: WriterA));

        response.Success.Should().BeFalse();
        response.ErrorCode.Should().Be(MatterKvErrorCodes.MalformedRequest);
    }

    [Fact]
    public async Task A_save_with_no_payload_is_rejected_rather_than_storing_emptiness()
    {
        var response = await StoreOver(new FakeObjectStorage())
            .HandleAsync(new MatterKvRequest(Guid.NewGuid(), MatterKvOps.Save, 0, WriterA, Store: null));

        response.Success.Should().BeFalse();
        response.ErrorCode.Should().Be(MatterKvErrorCodes.MalformedRequest);
    }

    [Fact]
    public async Task A_corrupt_envelope_fails_LOUDLY_instead_of_looking_like_a_fresh_install()
    {
        var storage = new FakeObjectStorage();
        await storage.PutBytesAsync(MatterKvStore.KeyFor(InstanceA), Encoding.UTF8.GetBytes("{not json"));

        var response = await StoreOver(storage).HandleAsync(Load());

        response.Success.Should().BeFalse();
        response.ErrorCode.Should().Be(MatterKvErrorCodes.Internal);
        (await storage.GetBytesAsync(MatterKvStore.KeyFor(InstanceA))).Should().NotBeNull();
    }

    [Fact]
    public async Task Two_instances_do_not_see_each_others_fabric()
    {
        var storage = new FakeObjectStorage();
        var fabricOfA = new byte[] { 0xA1, 0xA2, 0xA3 };

        await StoreOver(storage, InstanceA).HandleAsync(Save(0, fabricOfA));

        var loadedByB = await StoreOver(storage, InstanceB).HandleAsync(Load());
        loadedByB.Success.Should().BeTrue();
        loadedByB.Generation.Should().Be(0);
        loadedByB.Store.Should().BeNull("a second plugin instance is a second fabric, not a copy of the first");

        await StoreOver(storage, InstanceB).HandleAsync(Save(0, [0xB1]));
        var loadedByA = await StoreOver(storage, InstanceA).HandleAsync(Load());
        loadedByA.Store.Should().Equal(fabricOfA);
    }

    private static byte[] Envelope(long generation, byte[] store) =>
        Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            schema = MatterKvStore.SchemaVersion,
            generation,
            writerId = WriterB,
            store = Convert.ToBase64String(store),
            updatedUtc = DateTimeOffset.UtcNow,
        }));

    [Fact]
    public async Task A_future_schema_is_refused_rather_than_misread()
    {
        var storage = new FakeObjectStorage();
        var future = JsonSerializer.Serialize(new
        {
            schema = MatterKvStore.SchemaVersion + 1,
            generation = 5L,
            writerId = WriterA,
            store = Convert.ToBase64String(new byte[] { 1 }),
            updatedUtc = DateTimeOffset.UtcNow,
        });
        await storage.PutBytesAsync(MatterKvStore.KeyFor(InstanceA), Encoding.UTF8.GetBytes(future));

        var response = await StoreOver(storage).HandleAsync(Load());

        response.Success.Should().BeFalse();
        response.ErrorCode.Should().Be(MatterKvErrorCodes.Internal);
    }

    [Fact]
    public void The_secret_bearing_records_redact_the_store_from_ToString()
    {
        var secret = Encoding.UTF8.GetBytes("ROOT-CA-PRIVATE-KEY");

        new MatterKvRequest(Guid.NewGuid(), MatterKvOps.Save, 1, WriterA, secret).ToString()
            .Should().NotContain("ROOT-CA").And.Contain("REDACTED");
        new MatterKvResponse(Guid.NewGuid(), true, 1, WriterA, secret).ToString()
            .Should().NotContain("ROOT-CA").And.Contain("REDACTED");
    }

    private sealed class CountingStorage(IObjectStorage inner) : IObjectStorage
    {
        public int ByteReads { get; set; }
        public bool ThrowAfterNextPut { get; set; }

        public Task<bool> ExistsAsync(string key, CancellationToken ct = default) => inner.ExistsAsync(key, ct);
        public Task<ObjectMetadata?> GetMetadataAsync(string key, CancellationToken ct = default)
            => inner.GetMetadataAsync(key, ct);
        public Task<byte[]?> GetBytesAsync(string key, CancellationToken ct = default)
        {
            ByteReads++;
            return inner.GetBytesAsync(key, ct);
        }
        public async Task PutBytesAsync(string key, ReadOnlyMemory<byte> data, PutOptions? options = null,
            CancellationToken ct = default)
        {
            await inner.PutBytesAsync(key, data, options, ct);
            if (ThrowAfterNextPut)
            {
                ThrowAfterNextPut = false;
                throw new TimeoutException("the write landed; its acknowledgement did not");
            }
        }
        public Task<Stream?> OpenReadAsync(string key, CancellationToken ct = default) => inner.OpenReadAsync(key, ct);
        public Task PutStreamAsync(string key, Stream source, long? sizeHint = null, PutOptions? options = null,
            CancellationToken ct = default) => inner.PutStreamAsync(key, source, sizeHint, options, ct);
        public Task<bool> DeleteAsync(string key, CancellationToken ct = default) => inner.DeleteAsync(key, ct);
        public IAsyncEnumerable<string> ListKeysAsync(string? keyPrefix = null, CancellationToken ct = default)
            => inner.ListKeysAsync(keyPrefix, ct);
        public ObjectStorageLimits Limits => inner.Limits;
    }

    private sealed class ThrowingStorage(Exception toThrow) : IObjectStorage
    {
        private readonly FakeObjectStorage _inner = new();

        public Task<bool> ExistsAsync(string key, CancellationToken ct = default) => _inner.ExistsAsync(key, ct);
        public Task<ObjectMetadata?> GetMetadataAsync(string key, CancellationToken ct = default)
            => _inner.GetMetadataAsync(key, ct);
        public Task<byte[]?> GetBytesAsync(string key, CancellationToken ct = default) => _inner.GetBytesAsync(key, ct);
        public Task PutBytesAsync(string key, ReadOnlyMemory<byte> data, PutOptions? options = null,
            CancellationToken ct = default) => throw toThrow;
        public Task<Stream?> OpenReadAsync(string key, CancellationToken ct = default) => _inner.OpenReadAsync(key, ct);
        public Task PutStreamAsync(string key, Stream source, long? sizeHint = null, PutOptions? options = null,
            CancellationToken ct = default) => throw toThrow;
        public Task<bool> DeleteAsync(string key, CancellationToken ct = default) => _inner.DeleteAsync(key, ct);
        public IAsyncEnumerable<string> ListKeysAsync(string? keyPrefix = null, CancellationToken ct = default)
            => _inner.ListKeysAsync(keyPrefix, ct);
        public ObjectStorageLimits Limits => _inner.Limits;
    }
}
