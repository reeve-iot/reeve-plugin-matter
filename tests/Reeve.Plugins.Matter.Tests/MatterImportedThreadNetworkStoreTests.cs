using AwesomeAssertions;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterImportedThreadNetworkStoreTests
{
    [Fact]
    public async Task Stores_protected_dataset_under_the_instance_prefix_and_restores_it()
    {
        var storage = new FakeObjectStorage();
        var protector = Substitute.For<IPluginDataProtector>();
        protector.Protect(Arg.Any<byte[]>()).Returns(call => call.Arg<byte[]>().Select(value => (byte)(value ^ 0xA5)).ToArray());
        protector.Unprotect(Arg.Any<byte[]>()).Returns(call => call.Arg<byte[]>().Select(value => (byte)(value ^ 0xA5)).ToArray());
        var instanceId = Guid.NewGuid();
        var store = new MatterImportedThreadNetworkStore(instanceId, storage, protector, NullLogger.Instance);
        const string tlv = "00112233445566778899AABBCCDDEEFF";
        var record = new MatterImportedThreadNetwork(tlv, DateTimeOffset.UtcNow, "phone", Guid.NewGuid(),
            "Home mesh", "0102030405060708");

        await store.WriteAsync(record, CancellationToken.None);
        var keys = await storage.ListKeysAsync(MatterFabricStore.PrefixFor(instanceId), CancellationToken.None).ToListAsync();
        var bytes = await storage.GetBytesAsync(keys.Single(), CancellationToken.None);
        var restored = await store.ReadAsync(CancellationToken.None);

        keys.Should().ContainSingle();
        bytes.Should().NotBeNull();
        var json = Encoding.UTF8.GetString(bytes!);
        var rawBase64 = Convert.ToBase64String(Convert.FromHexString(tlv));
        json.Should().NotContain(tlv).And.NotContain(rawBase64);
        protector.Received(1).Protect(Arg.Is<byte[]>(value => value.SequenceEqual(Convert.FromHexString(tlv))));
        protector.Received(1).Unprotect(Arg.Any<byte[]>());
        restored.Status.Should().Be(MatterImportedThreadNetworkReadStatus.Readable);
        restored.Network.Should().Be(record);
    }

    [Fact]
    public async Task Unprotect_failure_is_reported_as_unreadable_and_the_object_can_be_deleted()
    {
        var storage = new FakeObjectStorage();
        var instanceId = Guid.NewGuid();
        var protector = Substitute.For<IPluginDataProtector>();
        protector.Protect(Arg.Any<byte[]>()).Returns([0xCA, 0xFE]);
        protector.Unprotect(Arg.Any<byte[]>()).Returns<byte[]>( _ => throw new System.Security.Cryptography.CryptographicException());
        var store = new MatterImportedThreadNetworkStore(instanceId, storage, protector, NullLogger.Instance);
        await store.WriteAsync(new MatterImportedThreadNetwork("0011", DateTimeOffset.UtcNow, "phone",
            null, "Home", "0102030405060708"), CancellationToken.None);

        (await store.ReadAsync(CancellationToken.None)).Status.Should().Be(MatterImportedThreadNetworkReadStatus.Unreadable);
        await store.DeleteAsync(CancellationToken.None);
        (await store.ReadAsync(CancellationToken.None)).Status.Should().Be(MatterImportedThreadNetworkReadStatus.Missing);
    }
}
