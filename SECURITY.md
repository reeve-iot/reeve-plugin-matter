# Security policy

## Reporting a vulnerability

Report privately through GitHub private vulnerability reporting: use **Report a vulnerability** on this repository's
**Security** tab, or open [a new advisory](https://github.com/reeve-iot/reeve-plugin-matter/security/advisories/new).
Do not open a public issue or pull request for a vulnerability.

Include the affected version, how to reproduce the problem, and what an attacker gains. We discuss the fix in the advisory and
publish it once a fixed release is out.

A vulnerability in Reeve itself belongs to [`reeve-iot/reeve`](https://github.com/reeve-iot/reeve/security).

## Supported versions

Security fixes go into the newest release. Upgrade to it before reporting a problem found on an older one.

## What the integration trusts

- The plugin runs inside the Reeve backend with the trust of any native plugin.
- The adapter runs as an unprivileged user with no capability, device or root, but on the host network, because it discovers
  devices over mDNS and reaches Thread meshes over IPv6.
- The Matter fabric, including its root CA private key, lives in Reeve's object storage. Protect a backup of that storage like a
  credential store.
- A Thread dataset contains the Thread network key. A pasted `threadDataset`, the SSH private key of the SSH source and the
  proxy header value are secret parameters and are never logged or reported in a status.
- The ot-br-posix REST API has no authentication and accepts writes. Exposing it on a network lets anyone on that network read
  the Thread network key, so expose it only on a network you trust, or use the reverse-proxy or SSH source.
- `reeve-ble-proxy` requires a shared secret of at least 32 characters. The link is TLS by default on both ends and the adapter
  always verifies the proxy's certificate. Plain `ws://`, which sends that secret and the Bluetooth traffic in clear, needs
  `REEVE_BLE_PROXY_TRANSPORT=plain` on the proxy and `bleProxyTransport` = `plain` in the plugin.
- The adapter passes no operator-supplied options to Node.js. Its heap size is the integer `maxOldSpaceMb`; `NODE_OPTIONS` is
  cleared by the image's entrypoint.
- Vendor packs are data, not code. A pack can only teach the plugin how to read and write clusters of one manufacturer.
- Device attestation defaults to `test`, which accepts any attestation certificate so that uncertified devices commission. Set
  `attestationMode` to `production` to verify devices against the CSA ledger.
