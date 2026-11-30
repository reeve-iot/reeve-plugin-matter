using System.Reflection;
using AwesomeAssertions;
using Xunit;

namespace Reeve.Matter.Protocol.Tests;

public sealed class AdapterErrorCodeFixtureTests
{
    private const string File = "adapter-error-codes";

    private static string[] ConstantsOf(Type type) => type
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(field => field.IsLiteral)
        .Select(field => (string)field.GetRawConstantValue()!)
        .OrderBy(value => value, StringComparer.Ordinal)
        .ToArray();

    private static string[] Values(params string[] groups) => groups
        .SelectMany(group => WireFixture.Cases(File)[group]!.AsObject().Select(entry => entry.Value!.GetValue<string>()))
        .OrderBy(value => value, StringComparer.Ordinal)
        .ToArray();

    [Fact]
    public void The_commission_codes_are_those_the_adapter_emits()
    {
        var shared = WireFixture.Cases("commission-error-codes").Select(entry => entry.Value!.GetValue<string>());
        var expected = Values("commission", "refusal").Concat(shared)
            .OrderBy(value => value, StringComparer.Ordinal).ToArray();

        ConstantsOf(typeof(MatterCommissionErrorCodes)).Should().Equal(expected);
    }

    [Fact]
    public void The_decommission_codes_are_those_the_adapter_emits()
    {
        ConstantsOf(typeof(MatterDecommissionErrorCodes)).Should().Equal(
            Values("decommission"));
    }

    [Fact]
    public void The_update_codes_and_cancel_results_are_those_the_adapter_emits()
    {
        ConstantsOf(typeof(MatterOtaErrorCodes)).Should().Equal(Values("ota"));
        ConstantsOf(typeof(MatterOtaCancelResults)).Should().Equal(Values("otaCancel"));
    }
}
