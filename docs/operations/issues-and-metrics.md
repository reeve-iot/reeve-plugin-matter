# Issues and metrics

## Repair issues

The plugin raises these issues in Reeve's Repair view. Most clear on their own when the cause is gone; the table says when each one clears.

| Code | Severity | Raised when | Clears when | Repair flow |
|---|---|---|---|---|
| `matter_fabric_unverified` | Error | The adapter is up and the plugin holds a fabric and at least one node, but none of the nodes answers a Basic Information read. A read the adapter answers with `not_ready` ends the check without a verdict | A node answers on a later check. A check runs when a new adapter process starts and on the first announcement of each plugin session | none |
| `matter_reconnect_reemit_unsettled` | Warning | The adapter session was re-established, six re-emit attempts did not settle every stored node, and some of those nodes are awaiting a fast retry (nodes that are only unreachable raise nothing) | A later re-emit pass settles every stored node: the session re-emit when the adapter announces itself again, or the state poll, which retries for about 15 minutes after the session is bound | Restart Matter Adapter (`matter_restart_adapter`), which records the request and tells you to restart the adapter |
| `matter_thread_network_stale` | Warning | The imported Thread network has not been seen on the LAN for 30 minutes | The network is seen again, is imported again or is forgotten, or a Thread source is configured | Import the Thread network again (`matter_import_thread_network`) |
| `matter_thread_network_unreadable` | Warning | The stored imported Thread network cannot be decrypted or read, and no Thread source is configured | The record becomes readable or the network is forgotten, or a Thread source is configured | none; use the Forget action |
| `matter_border_router_certificate_untrusted` | Error | The border router's TLS certificate is not trusted, or with the SSH source its host key differs from the pinned one | The adapter's next Thread status no longer reports it | none; see [TLS trust](./configuration.md#tls-trust) |
| `matter_ble_proxy_certificate_untrusted` | Error | The `wss://` certificate of `reeve-ble-proxy` is not trusted | The next link status from the adapter no longer reports that reason | none; see [TLS trust](./configuration.md#tls-trust) |
| `matter_ble_proxy_plaintext_refused` | Error | `bleProxyTransport` is `tls` (the default) and `bleProxyEndpoint` is `ws://` | The next link status from the adapter no longer reports that reason | none; use `wss://`, or set `bleProxyTransport` to `plain` (see [Plain ws://](./bluetooth.md#plain-ws)) |
| `matter_node_exposes_no_device` | Warning, one per node (subject `matter-node:<decimal node id>`) | A commissioned node exposes no endpoint Reeve can use, such as a bridge with nothing paired behind it | The node gains a device, or is removed | none |
| `matter_node_unlisted_in_reeve` | Warning, one per node (subject `matter-node:<decimal node id>`) | The Matter adapter reports a node that Reeve's node list does not hold, such as one left behind by a removal that never reached the adapter | The node is removed with Remove device ("Node ID not listed"), is enrolled, or the adapter's reachability frames have omitted it for 5 minutes | Remove device, entering the node id under "Node ID not listed" |
| `matter_parts_list_past_walk_ceiling` | Warning | A node lists more than 1024 endpoints, so the rest were not read | No node exceeds the limit | none |

The matching problems and fixes are in the [FAQ](../faq.md).

## Metrics

The plugin exports these through the .NET meter `Reeve.Plugins.Matter`. The meter carries the tag `reeve.plugin.instance`, the plugin
instance id, as a meter-level attribute. The Reeve host exports plugin meters together with its own metrics; see its
[observability guide](https://github.com/reeve-iot/reeve/blob/main/docs/operations/observability.md).

| Name | Type | Unit | Labels | Counts |
|---|---|---|---|---|
| `reeve_matter_commissioning_total` | Counter | none | `outcome`: `success`, `failure` | Runs of the Pair device action that the adapter answered. A cancelled run and the adapter's own timeout are answered too, and count as `failure`. A run the adapter never answered (no session, no reply within the plugin's wait) and commissioning by address are not counted |
| `reeve_matter_command_latency_ms` | Histogram | ms | `op`: `write`, `invoke`; `result`: `ok`, `fail` | Latency of cluster writes and invokes |
| `reeve_matter_state_emitted_total` | Counter | none | `online`: `true`, `false` | Device states published to Reeve: attribute reports, the poll, discovery and the read-back after a command |
