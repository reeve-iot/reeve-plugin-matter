# Sharing a device: the commissioning window

Share device (multi-admin) opens an Enhanced Commissioning Method window on an already-commissioned node so a second ecosystem can pair with it. A Matter device holds one commissioning window at a time, so opening ours may destroy somebody else's.

## Window length

The specification allows up to 900 s. The default is 300 s. Every second a window is open is a second in which the next share-device run meets a live window and has to decide whether to destroy it, and with 900 s one abandoned attempt would block the device for a quarter of an hour. Reopening is immediate, so a window that runs out costs one more click, and 300 s is far longer than a pairing takes on a phone on the right network.

## A BUSY refusal does not authorise a revoke

`OpenCommissioningWindow` refuses with cluster status `BUSY` (0x02) when the device already has a window open, but `BUSY` does not say who opened it:

- It is returned across fabrics. A controller on another fabric opens the window, and ours is told `BUSY`. `RevokeCommissioning` takes no fields, so revoking on `BUSY` would close whatever window is open, including a pairing another operator started thirty seconds ago.
- It is also returned when a commissioning already under way has armed the fail-safe, with no window open at all.

Revoking automatically would turn one blocked operator into two operators destroying each other's windows. So the flow probes first. On `BUSY` it reads AdministratorCommissioning (0x003C):

| WindowStatus | AdminFabricIndex | What the flow does |
|---|---|---|
| `EnhancedWindowOpen` (1) | equals our `CurrentFabricIndex` | closes it and reopens, without asking |
| `EnhancedWindowOpen` (1) | any other fabric, or ours unreadable | asks the operator first, naming the admin vendor |
| `BasicWindowOpen` (2) | | asks first: somebody put the device into pairing mode at the device itself |
| `WindowNotOpen` (0) | | reports the armed fail-safe, because there is nothing to close |
| unreadable, or a status the plugin does not know | | asks first |

The confirmation step says what closing costs (the other party's attempt fails and their codes stop working) and defaults to leaving the window alone. A confirmed run reads the window again before closing it. If it has closed in the meantime and `BUSY` now means an armed fail-safe, nothing is revoked.

The adapter does not use matter.js's `openEnhancedCommissioningWindow`. That method sends `RevokeCommissioning` before it opens and ignores `WINDOW_NOT_OPEN`, so it closes whatever window is open. The device never answers `BUSY`, the flow never probes, and another fabric's window is gone without the operator being asked. The adapter keeps its own `OpenCommissioningWindow` invoke.

## What "ours" covers

`AdminFabricIndex` names a fabric, not a flow. Every Reeve replica and operator is on the same fabric, so a window another Reeve operator opened on the same device a minute ago is closed without asking. The closure is disclosed and audited. A confirmation authorises closing whatever window is open when the run executes, which may differ from the one it described if the operator waited long enough for it to change.

## Reopen delay and WINDOW_NOT_OPEN

Closing a window that held a PASE session does not finish the cleanup at once. The device marks the fail-safe busy and disarms it on later scheduled work, so an immediate reopen can still be answered `BUSY`. The flow waits `FailSafeSettleDelay` (1 s) before asking again.

`RevokeCommissioning` answers `WINDOW_NOT_OPEN` (0x04) when there was no window. The flow counts that as closed, because the window is gone either way.

## The run is one submit

The whole run (open, probe, close, reopen) happens inside the run step's first submit, which returns `Finish`, `Error` or the confirmation step and never `Poll`. The frontend keeps at most one submit in flight, so no second tick exists while the run works. Answering `Poll` and remembering the run on the plugin would not work: that memory is replica-local and action flows have no replica affinity ([action-flows.md](./action-flows.md)). A tick landing on another replica would start a second run, meet the window the first had just opened, find our own fabric holding it and close it without asking, handing the operator codes that no longer work.

The cost is the request budget: the run must finish inside the ingress read timeout. A normal run takes a few seconds, and one that is cut off leaves at worst a window whose codes nobody saw, which the next attempt closes as our own.

## Disclosure

Whenever the flow closed a window it says so, on success and on every failure path, so an operator whose codes stopped working can find out why. A revoke that got no answer is reported as "may have been closed", and becomes "closed" if a window then opens where one refused a moment before. The audit records `matter.share.stale-window-closed`, `-close-failed` or `-close-unknown`, written with `CancellationToken.None` so the record survives the request being cut off.
