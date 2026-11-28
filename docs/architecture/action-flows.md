# Config flows: where a step's answers and state live

`IInstanceActionFlow.SubmitAsync(stepId, answers, context, ct)` hands a step its answers in two places that never overlap:

- `answers` holds what the operator just submitted for `stepId`.
- `context.PriorStepAnswers` holds every earlier step, and only those.

The host builds `PriorStepAnswers` from state captured before the current submit, and persists a step's answers only once the flow returns `NextStep`. So `PriorStepAnswers[stepId]` is empty for the step being submitted, and a handler that consumes its own step's answers must read `answers`. Every form step that validates what was just typed is exposed. In this plugin those are the commission form, the decommission form and both manage-admins forms (node ID and fabric index).

`MatterOtaActionFlow` is the deliberate exception. Its `Answer` helper checks the submitted answers first and falls back to the persisted copy, because a polling tick can land on a replica that never saw the submit. Do not copy that pattern by default.

Tests should drive a handler the way the host does and assert that answers reachable only through `PriorStepAnswers` do not work. A helper that puts the choice in `PriorStepAnswers` and submits empty answers restates the plugin's assumption instead of the host's.

## A flow object does not survive a submit

The host resolves the flow through `IInstanceActionFlowProvider.InstanceActionFlows` on every submit, and this plugin's implementation constructs new flow objects on every read. A field on the flow is gone by the next submit, while the plugin object is cached by the host for the life of the instance.

This matters most for a `Polling` step, which needs to recognise its own earlier submit. A run handle kept on the flow is empty on every poll, so the step never reports the outcome it waits for and arms a new attempt each tick. For commissioning that would start a pairing against the device every few seconds, forever. State that spans polls belongs on the plugin: `MatterCommissioningRuns` (via `MatterPlugin.CommissioningRuns`) for commissioning, and `MatterPlugin.LastThreadStatus` for the repair flow. Better still is state the flow does not own at all. `MatterOtaActionFlow` asks the adapter, which is also why it survives a replica hop.

Tests should drive submits through `HostResolvedActionFlow`, which re-resolves the flow per call as the host does.

Work started behind a poll needs a token that outlives the request. The submit's `CancellationToken` is tied to the HTTP call, and the ingress cuts that well before a pairing finishes, so passing it to the background run aborts live work. `CancellationToken.None` is the opposite mistake, because teardown is then left with a run it cannot stop. Capture the plugin's lifetime token (`MatterPlugin.TryCaptureLifetimeToken`) eagerly into a local. An `Error` returned from behind a poll reaches nobody unless the operator polls again, so anything that must be true regardless, such as an audit row, is written by the run itself.

## Correctable answers are `Retry`, not `Error`

The host deletes a flow that returns `ConfigFlowResult.Error`, so the operator has to start the action over and pay for every cluster read again. Anything the operator can fix where they stand is a `Retry`, and an `Error` message never offers a correction it cannot deliver. "Start the action again" is the wording that fits.

`Retry` re-renders the step it came from. A `Retry` from a `Polling` run step re-renders a spinner that collects nothing, so a run step has no usable way to refuse bad input. Each value is therefore validated on the `Form` step that collected it, where a `Retry` puts the form back in front of the operator with the message. A run step still re-checks what it was handed, and words that failure as a restart, because `Error` is the only outcome it can produce.
