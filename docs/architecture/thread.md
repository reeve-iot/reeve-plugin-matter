# Thread

The adapter has no Thread radio and runs no border router. Matter traffic to a Thread device is plain IPv6 from the adapter's host through the
operator's border router. The adapter reads the Thread network from a Thread source only to put a new device on it. Setup is in [Thread](../operations/thread.md).

## Sources

`MATTER_THREAD_SOURCE` (manifest parameter `threadSource`) selects one of `none`, `dataset`, `borderRouter`, `borderRouterProxy` and `borderRouterSsh`; only the selected source's settings are read and an unknown value refuses to boot.

- A Thread operational dataset embeds the network key. It travels from the adapter to the plugin only as a hex TLV and is never logged. The adapter reads the dataset from a border router at the start of each commissioning and caches none; a `dataset` or `imported` source is held in memory for the life of the process. For phone onboarding the plugin holds the dataset it asked the adapter for in memory, refreshes it after one hour, and drops it when the source is `none` or the network name changes. An imported network is stored data-protected in instance object storage and re-sent to a new adapter process. Validation caps a dataset at 254 bytes and never repeats the input in a verdict.
- Border-router clients are read-only. REST uses `GET` only, and the OTBR REST API has no authentication or TLS and accepts writes. SSH sends only the fixed command strings in `otCtlOutput.ts`, nothing built from
  configuration or from an answer. Redirects are never followed, because a token would reach an unconfigured host; a redirect is `unexpected-response`, or `unauthorized` on the proxy transport. Body size is capped, and an unverifiable TLS certificate (`untrusted`) is kept apart
  from `unreachable`.
- The proxy source rejects operator header values outside HTAB and printable ASCII, and framing headers the client owns. The log shows scheme and host only, because a sign-in page's path and query carry state.
- The SSH source loads `ssh2` lazily. Host-key fingerprints must be canonical base64. Key lines that a one-line input dropped are rebuilt before parsing, refusals never quote the value, a router-side wrapper refusal is logged once while it repeats, and router text is stripped of control characters and cut before reaching the log. The adapter sends one `ot-ctl` command at a time.
- A pasted dataset or a changed border-router URL reaches the adapter only through a redeploy of the workload by the host. Under a configured source an imported or learned network record is dormant and "Forget" is not offered.
- An unusable source is not fatal: the adapter still serves every operation over Wi-Fi and Ethernet, and over Thread for devices already on the mesh.

### What the plugin does with the heartbeat

The adapter publishes a Thread status heartbeat every 30 s by default, for every source, including `none`: the source, the transport, whether it is usable and why not, and for a border router the role, network name and router count (REST) or version and child counts as well (SSH). Never the dataset.

| Source | Health from Thread | Status view |
|---|---|---|
| `none` | no effect | "Thread: not configured", and the ways to add Thread devices |
| `dataset`, valid | no effect | "Thread: dataset configured", network name |
| `dataset`, invalid | Degraded, the `Error` as the message | "Thread: " + `Error` (`dataset invalid: <problem>`) |
| `border-router`, online | no effect | "Thread: external border router via `<transport>`, online", network name, role, counts |
| `border-router`, not online | Degraded, the `Error` as the message | "Thread: external border router via `<transport>`, offline" + `Error` |
| no heartbeat yet | no effect | "Thread: status not received yet" |

The `source` field is required. A heartbeat without it is dropped with a warning (or refused as not applicable when it arrives as a replicated observation) and changes nothing. A heartbeat naming a source the plugin does not know is shown as unrecognised and does not degrade health, but it blocks importing a network and forgetting one, like a configured source.

The online and offline audit rows fire for `border-router` only. Nothing the plugin does depends on Thread being up: the startup verification and the restart repair flow are driven by the adapter itself.

## Border routers seen on the LAN

Whatever the source, the adapter browses `_meshcop._udp` on its own mDNS socket (so it follows the mDNS scope setting). The query is a PTR query only, records live 120 s and the 40 s cadence gives three chances. Up to 32 routers, one per extended address
and with the configured mesh's routers first so a flooding host cannot shadow them, ride the Thread heartbeat. The result is a hint: it changes neither the plugin's health nor the Thread source. The status view shows them under "Thread border routers on the LAN",
grouped by mesh (`xp`):

- the group of the configured source's mesh is marked, and "No border router on the LAN serves the configured mesh" appears when none has it;
- the router whose border agent id equals the configured `threadBorderRouterUrl`'s is marked;
- a mesh whose routers report different partition ids is marked "Partitioned";
- each router's Active Timestamp (its `at` key) is shown as seconds, plus ticks when non-zero, and as "-" when the router advertises none or one that is not 8 bytes.

For each router the adapter makes one `GET http://<address>:8081/node/ba-id` per ten minutes, with a two-second timeout, to the router's own advertised unicast addresses and nowhere else. At most three addresses are probed, IPv4 on the mDNS subnet first. A REST
address is offered only if it proves to be that router's own (the answer equals the id the router advertised) and, for IPv4, sits on the mDNS interface's subnet (global and unique-local IPv6 addresses are probed wherever they are); copy it into `threadBorderRouterUrl` by hand. Hubs that run no REST show none. The probe runs whatever `threadSource`
says and no setting turns it off. A failed probe is not logged and is retried at the next ten-minute mark, and nothing else in the adapter waits on it. If a firewall keeps an adapter away from a router's REST API, reject with a TCP reset rather than dropping: a dropped
probe costs two seconds of SYN retransmissions and a reset ends it at once; the only loss is the REST column for that adapter.

## Reading a hub's network with its sharing code

`matter.thread.read-shared-dataset` reads a hub's active dataset with the one-time code the hub shows under "Share Thread network credentials". A hub advertises `_meshcop-e._udp` only while a code is active. The adapter browses it on matter.js's mDNS socket and pairs each
entry with the `_meshcop._udp` entry of the same name on the same host. `matter.thread.list-sharing-code-offers` lists the hubs offering a code now so a form can ask which one before any code is entered. It carries no code and runs no helper, sends two mDNS messages (at 0 and 1.5 s), each with two PTR questions,
and waits up to 4 s. Each entry has the instance name and, when the hub's record says so, the mesh name and extended PAN id. An offer expires with its mDNS TTL, so a hub whose code screen closed without a goodbye can stay listed briefly; a read then ends
`sharing-code-not-offered`.

- Address scope. The adapter contacts only an address inside the subnets of its mDNS interface (every external interface's when mDNS is not pinned), never one of its own, and never an address from the request. Offers are restricted to the adapter's own subnet.
  A refusal carries only the outcome name and the hubs' instance names, never an address.
- Which hub. One hub offering a code is used. With several, the request must name one by instance name, and the adapter refuses rather than guesses. Every response lists the hubs in scope.
- The code. It travels to the `reeve-epskc` helper on stdin only: not in an argument, the environment, a file, a log line or an error. The helper's stderr is discarded. The adapter runs it once per request and never retries, since each run can use one of the code's
  attempts. A helper in flight is killed when the request is aborted by a lost session or when the adapter stops; the result is then dropped, so a read that would have succeeded is lost and its code spent. The helper has its own 30 s deadline, and the adapter kills it after 40 s.
- The form. The flow allows a bounded number of code entries. Failures a new code can fix return to code entry; others close the flow. The "read started" marker lives in the distributed cache when granted, otherwise object storage, with a TTL longer than the flow's
  30 minutes, so any replica or restarted instance knows. Only the replica that started a run holds its memo.

The helper's exit code becomes one of the outcomes:

| Exit | Meaning | Outcome |
|---:|---|---|
| 0 | dataset read | success, the TLV in `operationalDatasetTlv` |
| 2 | the helper refused its usage, which after the digit check can only be a bad endpoint; no session began | `sharing-code-malformed` |
| 3 | the code was wrong and an attempt was used | `sharing-code-rejected` |
| 4 | the hub was not reachable | `sharing-code-not-offered` |
| 5, 6 | the handshake completed, the read failed | `sharing-code-consumed` |
| 8 | the helper's own 30 s deadline ran out with no answer and no DTLS alert. A hub that drops a wrong code's handshake silently ends here, and so does a hub that went away after a correct handshake, so the code may also be used | `sharing-code-no-answer` ("wrong code, the hub did not answer, or the code was already used") |
| 7, a signal, unreadable output | the session may have started | `sharing-code-timeout` |

No hub in scope, an unknown instance, or a helper that cannot be started also answer `sharing-code-not-offered`. A code that is not nine digits answers `sharing-code-malformed` before anything touches the network. The helper itself is documented in
[its README](../../src/Reeve.Adapters.Matter.Node/native/reeve-epskc/README.md).

## Commissioning a Thread device

A Thread-only device is commissioned over Bluetooth and is handed the dataset at the network stage. A matter.js commissioning flow refuses it at `NetworkCommissioning.Validate` when no dataset was offered, raising a `CommissioningError` so the fail-safe is reset, and the operator receives
`thread_dataset_unavailable` with the remedies instead of a generic network failure. Wi-Fi devices and devices already on a network are unaffected. Each attempt reads its dataset once when it starts and hands it to the device at the network stage; a set or forget during the attempt affects the next one.
