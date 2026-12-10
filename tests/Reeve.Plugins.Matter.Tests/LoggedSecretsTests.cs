using System.Buffers;
using AwesomeAssertions;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class LoggedSecretsTests
{
    private static readonly byte[] Blob = [0xC0, 0xFF, 0xEE, 0xBA, 0xBE, 0x77, 0x55, 0x33, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08];

    public static TheoryData<string, object> Secrets => new()
    {
        { "byte[]", Blob },
        { "ReadOnlyMemory<byte>", new ReadOnlyMemory<byte>(Blob) },
        { "Memory<byte>", new Memory<byte>(Blob) },
        { "ArraySegment<byte>", new ArraySegment<byte>(Blob) },
        { "List<byte>", Blob.ToList() },
        { "base64", Convert.ToBase64String(Blob) },
        { "upper hex", Convert.ToHexString(Blob) },
        { "lower hex", Convert.ToHexString(Blob).ToLowerInvariant() },
    };

    [Theory]
    [MemberData(nameof(Secrets))]
    public void A_log_call_carrying_the_bytes_or_an_encoding_of_them_is_refused(string shape, object secret)
    {
        var logger = NullLogger.Instance;

        var act = () =>
        {
            if (logger.IsEnabled(LogLevel.Information)) logger.LogInformation("saved {Blob} for {Fabric}", secret, 7);
        };

        act.Should().Throw<Xunit.Sdk.XunitException>($"{shape} is key material");
        LoggedSecrets.Drain();
    }

    [Fact]
    public void A_log_call_carrying_a_length_an_identifier_or_prose_is_let_through()
    {
        var logger = NullLogger.Instance;

        if (logger.IsEnabled(LogLevel.Information))
        {
            logger.LogInformation("saved {Length} bytes for {Fabric} node {Node} at {Address} as {Id}",
                Blob.Length, Guid.NewGuid(), 4660UL, "fd11:2233:4455:6677::1", Guid.NewGuid().ToString());
            logger.LogInformation("renamed to {Label}", "Kitchen lights were reset 2A");
        }
        if (logger.IsEnabled(LogLevel.Warning))
            logger.LogWarning(new InvalidOperationException("boom"), "ThreadNetworkDiagnostics could not be read from {Endpoint}", "0102030405060708");

        LoggedSecrets.Drain().Should().BeEmpty();
    }

    [Fact]
    public void A_finding_the_plugin_swallowed_still_fails_the_test_that_logged_it()
    {
        LoggedSecrets.BeginTest();
        try { if (NullLogger.Instance.IsEnabled(LogLevel.Information)) NullLogger.Instance.LogInformation("saved {Blob}", Blob); }
        catch (Xunit.Sdk.XunitException) { }

        var act = () => new FailOnLoggedSecretAttribute().After(typeof(LoggedSecretsTests).GetMethods()[0], null!);

        act.Should().Throw<Xunit.Sdk.XunitException>();
    }

    [Fact]
    public void A_secret_in_a_scope_is_refused_too()
    {
        var act = () => NullLogger.Instance.BeginScope(new Dictionary<string, object> { ["blob"] = Blob });

        act.Should().Throw<Xunit.Sdk.XunitException>();
        LoggedSecrets.Drain();
    }
}
