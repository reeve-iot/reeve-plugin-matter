using System.Text.RegularExpressions;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Configuration;

namespace Reeve.Plugins.Matter;

internal sealed partial class MatterSharingCodeFlowSteps(MatterPlugin plugin, bool replacing, string title, string intro)
{
    internal const string StepIntro = "sharing-code-intro";
    internal const string StepForm = "sharing-code-form";
    internal const string StepRun = "sharing-code-run";
    internal const string FieldCode = "SharingCode";
    internal const string FieldHub = "Hub";
    internal const int PollIntervalMs = 3000;

    internal const int MaxAttempts = 10;

    internal static string FormId(int attempt) => attempt <= 1 ? StepForm : $"{StepForm}-{attempt}";

    internal static string RunId(int attempt) => attempt <= 1 ? StepRun : $"{StepRun}-{attempt}";

    internal static string RunKey(string flowId, int attempt) => attempt <= 1 ? flowId : $"{flowId}#{attempt}";

    private static bool TryParseAttemptStep(string stepId, out bool isRun, out int attempt)
    {
        var match = AttemptStep().Match(stepId);
        isRun = match.Success && match.Groups[1].Value == "run";
        attempt = match.Success && match.Groups[2].Success ? int.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) : 1;
        return match.Success && attempt >= 1 && (match.Groups[2].Success is false || attempt >= 2);
    }

    public ConfigFlowStep Start => ConfigFlowStep.InfoMessage(StepIntro, title, intro);

    public Task<ConfigFlowResult> SubmitAsync(string stepId, IReadOnlyDictionary<string, object?> answers, string flowId,
        Guid? userId, IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> priorAnswers, CancellationToken ct) =>
        stepId == StepIntro ? BuildFormAsync(attempt: 1, retryMessage: null, ct)
        : TryParseAttemptStep(stepId, out var isRun, out var attempt)
            ? isRun ? HandleRunAsync(flowId, attempt, userId, priorAnswers, ct) : HandleFormAsync(answers, attempt, ct)
            : Task.FromResult<ConfigFlowResult>(new ConfigFlowResult.Error("Unknown Thread network step."));

    internal static string? NormalizeCode(object? typed)
    {
        var digits = NotDigits().Replace(typed?.ToString() ?? string.Empty, string.Empty);
        return AllDigits().IsMatch(digits) ? digits : null;
    }

    private async Task<ConfigFlowResult> BuildFormAsync(int attempt, string? retryMessage, CancellationToken ct)
    {
        if (await plugin.PreflightThreadNetworkAsync(replacing, ct).ConfigureAwait(false)
            is var precedence and ("network-present" or "source-configured"))
            return new ConfigFlowResult.Error(retryMessage is null
                ? MatterThreadOutcomeText.For(precedence)
                : $"{retryMessage} {MatterThreadOutcomeText.For(precedence)}");
        var offers = await plugin.ListSharingCodeOffersAsync(ct).ConfigureAwait(false);
        var fields = new List<PluginConfigField>
        {
            new(FieldCode, "Sharing code", PluginConfigFieldType.Text, Required: true, Sensitive: true, DefaultValue: null,
                Description: "The 9-digit code the hub shows under \"Share Thread network credentials\". "
                             + "Spaces and dashes are fine. This value is masked and never logged."),
        };
        if (offers is { Count: > 1 })
            fields.Add(new(FieldHub, "Hub", PluginConfigFieldType.Text, Required: true, Sensitive: false,
                DefaultValue: offers[0].InstanceName,
                Description: "Several hubs are offering a code. Type the name of the hub whose code you entered:\n"
                             + string.Join("\n", offers.Select(Describe))));
        var description = "Enter the code the hub shows now. Each entry uses one of the code's attempts.";
        return new ConfigFlowResult.NextStep(ConfigFlowStep.Form(FormId(attempt), "Enter the sharing code", fields,
            description: retryMessage is null ? description : $"{retryMessage} {description}"));
    }

    private static string Describe(MatterSharingCodeOffer offer)
    {
        var mesh = string.Join(", ", new[] { offer.NetworkName, offer.ExtendedPanId }.Where(part => !string.IsNullOrWhiteSpace(part)));
        return mesh.Length == 0 ? $"- {offer.InstanceName}" : $"- {offer.InstanceName} ({mesh})";
    }

    private async Task<ConfigFlowResult> HandleFormAsync(IReadOnlyDictionary<string, object?> answers, int attempt, CancellationToken ct)
    {
        answers.TryGetValue(FieldCode, out var typed);
        if (NormalizeCode(typed) is not { } code)
            return new ConfigFlowResult.Retry(MatterThreadOutcomeText.For(MatterSharedDatasetErrorCodes.Malformed));

        if (HubOf(answers) is { } hub)
        {
            var offers = await plugin.ListSharingCodeOffersAsync(ct).ConfigureAwait(false);
            if (offers is null)
                return new ConfigFlowResult.Retry("The hubs offering a code could not be listed. Check the Matter adapter and try again.");
            if (!offers.Any(offer => string.Equals(offer.InstanceName, hub, StringComparison.OrdinalIgnoreCase)))
                return new ConfigFlowResult.Retry($"\"{hub}\" is not offering a code now. Choose one of: "
                                                  + (offers.Count == 0 ? "(none)" : string.Join(", ", offers.Select(offer => offer.InstanceName))) + ".");
        }

        var warning = MatterSetupCodeHelpers.ValidateVerhoeff(code)
            ? string.Empty
            : "The code's check digit does not match, so a digit may be mistyped. The read goes ahead anyway; if it fails, "
              + "compare the digits with the hub's screen. ";
        return new ConfigFlowResult.NextStep(ConfigFlowStep.Polling(RunId(attempt), "Reading the hub's Thread network",
            pollIntervalMs: PollIntervalMs,
            description: warning + "Reeve is reading the network from the hub. A wrong code, or a hub that does not answer, "
                         + "can take up to about 30 seconds to show, so please wait. Keep the hub's code screen open."));
    }

    private static string? HubOf(IReadOnlyDictionary<string, object?> answers) =>
        answers.TryGetValue(FieldHub, out var value) && value?.ToString()?.Trim() is { Length: > 0 } hub ? hub : null;

    private async Task<ConfigFlowResult> HandleRunAsync(string configFlowId, int attempt, Guid? userId,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> priorAnswers, CancellationToken ct)
    {
        var flowId = RunKey(configFlowId, attempt);
        var result = await RunStepAsync(flowId, attempt, userId, priorAnswers, ct).ConfigureAwait(false);
        if (result is ConfigFlowResult.Retry retry)
            result = attempt >= MaxAttempts
                ? new ConfigFlowResult.Error($"{retry.Message} This flow allows no more code entries: start the action again.")
                : await BuildFormAsync(attempt + 1, retry.Message, ct).ConfigureAwait(false);
        else if (result is ConfigFlowResult.Poll) result = new ConfigFlowResult.Poll(RunId(attempt), PollIntervalMs);
        plugin.NoteSharingCodeReported(flowId, replacing, result);
        return result;
    }

    private async Task<ConfigFlowResult> RunStepAsync(string flowId, int attempt, Guid? userId,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> priorAnswers, CancellationToken ct)
    {
        var runs = plugin.SharingCodeRunsFor(replacing);
        var work = runs.Find(flowId);
        if (work is null)
        {
            if (await plugin.ResolveRecordedSharingCodeReadAsync(flowId, ct).ConfigureAwait(false) is { } recorded) return recorded;
            if (!priorAnswers.TryGetValue(FormId(attempt), out var form) || form is null
                || !form.TryGetValue(FieldCode, out var typed) || NormalizeCode(typed) is not { } code)
                return new ConfigFlowResult.Error("The sharing code was not provided. Start the action again and enter it.");
            var inputs = new MatterSharingCodeRunInputs(code, HubOf(form));
            if (!plugin.TryCaptureLifetimeToken(out var lifetime))
                return new ConfigFlowResult.Error(MatterThreadOutcomeText.For(MatterThreadOutcomeText.Stopping));
            work = runs.GetOrStart(flowId,
                () => Task.Run(() => plugin.RunSharingCodeAsync(flowId, inputs, userId, replacing, lifetime)));
        }

        if (!work.IsCompleted) return new ConfigFlowResult.Poll(StepRun, PollIntervalMs);
        if (work.IsCompletedSuccessfully && work.Result is ConfigFlowResult.Poll)
            return await plugin.ResolveRecordedSharingCodeReadAsync(flowId, ct).ConfigureAwait(false)
                   ?? new ConfigFlowResult.Error(MatterThreadOutcomeText.For(MatterThreadOutcomeText.Interrupted));
        return work.IsCompletedSuccessfully
            ? work.Result
            : new ConfigFlowResult.Error("The Thread network read stopped unexpectedly. Start the action again.");
    }

    [GeneratedRegex(@"^sharing-code-(form|run)(?:-(\d{1,3}))?$")]
    private static partial Regex AttemptStep();

    [GeneratedRegex(@"[\s\-]")]
    private static partial Regex NotDigits();

    [GeneratedRegex("^[0-9]{9}$")]
    private static partial Regex AllDigits();
}
