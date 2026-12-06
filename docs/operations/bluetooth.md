# Bluetooth commissioning

A factory-fresh Matter device is on no Wi-Fi and no Thread mesh, so there is nothing for mDNS to find. Bluetooth LE is how the
commissioner reaches it: it discovers the advertisement, opens a BTP session, runs the PASE handshake over it and writes the
credentials the device then joins with. After that the device is on the network and Bluetooth is never used again. A device that
is already on a network (commissioned by a phone or a hub first, then shared to Reeve) needs no Bluetooth.

The adapter opens no Bluetooth radio of its own. It runs as an unprivileged container with no device access, so the radio is
always somewhere else, reached over the network. There are two ways:

| | ESP32 + ESPHome | `reeve-ble-proxy` |
|---|---|---|
| What crosses the network | GATT operations, over ESPHome's own API | GATT operations, over the proxy's WebSocket protocol |
| What has to be running | just the board | the proxy, on the machine that holds the dongle |
| Authentication | the board's Noise key, optional | mandatory shared secret over TLS; plain `ws://` only by explicit choice on both ends |
| Set up with | `bluetoothSource` = `esphome`, then `esphomeRadioHost` (and `esphomeRadioKey`) | `bluetoothSource` = `bleProxy`, then `bleProxyEndpoint` and `bleProxyToken` |

Neither needs anything on the adapter's node, and neither needs the adapter pinned to a node. A USB dongle on the adapter's own
node is the second column: run `reeve-ble-proxy` on that node and point `bleProxyEndpoint` at it.

The `bluetoothSource` parameter picks one: `esphome` (ESP32), `bleProxy` (Reeve-BLE-Proxy) or `none`. The install wizard and the
edit form show only the selected radio's section. The adapter reads and checks only that radio's parameters, so a half-filled
section you are not using cannot stop it. A selected radio without its address refuses to boot, naming `MATTER_BLE_SOURCE` and
the radio's address variable.

With `none`, Bluetooth commissioning is off. Factory-fresh devices are then paired from a phone or another hub and shared to
Reeve, which takes them over on the network. See [Sharing a device from a hub](./thread.md#sharing-a-device-from-a-hub).

Everything downstream of the radio is identical in both cases: the commissioning ceremony does not know where the GATT
operations land.

---

## An ESP32 running ESPHome

A cheap board on a shelf becomes the adapter's Bluetooth radio, and the adapter speaks the firmware's own native API over TCP
6053. No Home Assistant installation is involved or needed.

### On the board

The relevant part of the board's configuration:

```yaml
esphome:
  name: esp32-ble

esp32:
  board: esp32dev
  framework:
    type: esp-idf

api:
  encryption:
    key: "…"        # base64 of 32 bytes; the dashboard generates one

bluetooth_proxy:
  active: true      # required: commissioning opens GATT connections
```

`active: true` is required. A passive `bluetooth_proxy` forwards advertisements and nothing else, so the adapter discovers a
device in pairing mode and then cannot open a GATT connection to it. That looks like a device that advertises and refuses to
pair, with the same message a device that is not in pairing mode produces.

### In the plugin

| Parameter | What to put in it |
|---|---|
| `bluetoothSource` | `esphome` |
| `esphomeRadioHost` | the board's hostname, or `<host>:6053`. The port is optional and defaults to ESPHome's own 6053. |
| `esphomeRadioKey` | the board's `api: encryption: key:` value, copied verbatim. |

`esphomeRadioKey` is the firmware's key, not a Reeve credential: it is set in the board's YAML and copied out. Leaving it
empty is allowed and means the link is unauthenticated: anything that can reach port 6053 can drive that radio and read every
advertisement it hears. The adapter warns about that at start, and every connection line carries `encryption=NONE`. A key that is not 32 bytes of base64 refuses to boot.

### What to look for in the adapter log

```
BLE central configured   esphome=<host>:6053  driver=ESPHome bluetooth_proxy (GATT over the native API)
connected to an ESPHome device   apiVersion=1.14  encryption=noise
the ESPHome device reported its bluetooth proxy   features=PASSIVE_SCAN, ACTIVE_CONNECTIONS, …
```

`encryption=NONE — this link is unauthenticated` on the second line means no key was configured. The third line is the board
reporting what it can do, and `ACTIVE_CONNECTIONS` is the `active: true` setting read back from the firmware. Without it the
adapter says so and names the fix. A wrong key fails in the firmware's own words (`refused the api encryption handshake:
Handshake MAC failure`).


### Known limits

- The adapter dials the board itself, at boot and after a drop. A board that is off when the adapter starts, or that reboots
  later, is retried with a backoff capped at 30 seconds, forever; everything already commissioned carries on over IP meanwhile.
  No adapter restart is needed. While the board is down the adapter repeats `the BLE proxy is still unreachable` about once a
  minute with `downForMs`, so an unavailable radio never reads the same as a radio nobody has asked for anything.
- Matter commissioning needs ESPHome 2026.6 or newer. On older firmware the adapter warns when it connects: sensors and
  advertisements still work, the GATT commissioning path needs the newer firmware.
- The connection budget is the board's, shared with everything else it proxies. The adapter reads the firmware's budget and
  logs it, at `warn` when it reaches zero, because a full board refuses a connect for a reason that has nothing to do with the
  device being paired.

### Two firmware behaviours that look like a healthy board

A subscription with `flags = 0` means "not raw", not "unfiltered". The advertisement subscription carries a bitfield whose
bit 0 is `SUBSCRIPTION_RAW_ADVERTISEMENTS`. A board subscribed with `flags = 0` keeps scanning and streams parsed advertisements
(message 67) instead of the raw ones (message 93) that Matter discovery reads. Nothing errors: the proxy is healthy, its scanner
is running, and commissioning finds no device. The adapter sends the bit and warns when a parsed advertisement arrives at all,
since that proves the raw subscription did not take effect:

```
the board is sending parsed BLE advertisements, which Matter discovery cannot read
  hint=the raw-advertisement subscription did not take effect — discovery will find nothing
```

Authentication depends on the firmware's API version. The adapter decides from the API version in the hello response:

| Reported API version | What the adapter does |
|---|---|
| 1.14 and up | Sends no authentication message |
| Below 1.14 | Sends the authentication message with an empty password |

An unanswered authentication is a warning, never a fatal timeout; a connect response reporting `invalid_password` is fatal. The
encrypted path is unaffected: the Noise handshake authenticates the connection before any of this.

### The ESPHome board is unreachable and stays that way

An ESP32 serves a fixed number of native-API clients at once: `max_connections:` under `api:`, five by default on esp32. When
they are all taken the board still completes the TCP handshake and then resets the connection, so the adapter sees the connection closed.

The adapter closes the socket on every failure past the TCP connect, asking to disconnect first so the board frees the slot at
once, and keeps exactly one connection attempt in flight. To confirm a wedged board rather than a network problem, count the
connections the adapter holds to it from inside the adapter's container:

```bash
grep -c ':17A5' /proc/net/tcp   # 0x17A5 == 6053; IPv4 only, and on host networking it counts every process on the host
```

A count at or above the board's `max_connections:` is the board's whole budget spent on this adapter. Restarting the adapter
releases them; power-cycling the board does too.

---

## `reeve-ble-proxy`: the radio stays where it is

Run a small program on whatever machine has the dongle. The adapter dials out to it, so that machine needs no route into the
cluster, no inbound firewall rule and no ingress.

```text
[machine with dongle]                                [adapter]
  reeve-ble-proxy  <== wss:// (GATT ops, token) ==  LinkProxyRadio --> matter.js
     |                                                 (BTP, PASE, everything Matter)
   noble --> hciN
```

Run it as a container on the machine with the dongle. The host needs Docker and a running `bluetooth.service` (see below). The image is
`ghcr.io/reeve-iot/reeve-plugin-matter/reeve-ble-proxy`, tagged with the release version only (there is no `latest`).
`deploy/docker-compose.ble-proxy.yml` runs the tag it was released with and builds nothing. The proxy serves TLS and refuses to
start without a certificate and key, so give it both as described in [TLS with the compose file](#tls-with-the-compose-file):

```bash
openssl rand -hex 32 > ble-proxy-token
REEVE_BLE_PROXY_TOKEN="$(cat ble-proxy-token)" \
REEVE_BLE_PROXY_TLS_CERT=/tls/cert.pem REEVE_BLE_PROXY_TLS_KEY=/tls/key.pem \
  docker compose -f deploy/docker-compose.ble-proxy.yml -f tls.override.yml up -d
```

To run another release, change the tag in the file's `image:` line.

It runs with `network_mode: host` and the capabilities `NET_RAW` and `NET_ADMIN`, not `privileged: true`. The file drops every
other capability Docker grants by default. They belong to the radio host; the adapter asks for none of them.

The image runs as the unprivileged user `node` (uid 1000). It gets the two capabilities from file capabilities on the `node`
binary, which Linux applies only if the container may gain privileges, so the file does not set `no-new-privileges`: adding it
leaves the proxy without permission to open the HCI socket. A TLS key mounted into the container has to be readable by uid 1000. Host networking is not about the listening port: a Bluetooth HCI socket belongs to
a network namespace, so on Docker's default bridge the container sees no adapters at all and reports `poweredOff`, which reads as
a dead radio rather than an invisible one.

Or from a checkout, if you would rather not run the image:

```bash
cd src/Reeve.Adapters.Matter.Node
npm ci && npm run build
REEVE_BLE_PROXY_TOKEN=$(openssl rand -hex 32) \
REEVE_BLE_PROXY_TLS_CERT=/etc/reeve-ble-proxy/tls/cert.pem REEVE_BLE_PROXY_TLS_KEY=/etc/reeve-ble-proxy/tls/key.pem \
  node dist/bleProxyMain.js
```

| Variable | Meaning |
|---|---|
| `REEVE_BLE_PROXY_TOKEN` | Required, at least 32 characters. The proxy refuses to start without one. |
| `REEVE_BLE_PROXY_PORT` | Listen port, default `8460` |
| `REEVE_BLE_PROXY_HOST` | Bind address, default `0.0.0.0` |
| `REEVE_BLE_PROXY_HCI` | Adapter index. Omit it unless the host has several and you mean one, see below. |
| `REEVE_BLE_PROXY_TRANSPORT` | `tls` (the default) or `plain`, in any case. `tls` needs `REEVE_BLE_PROXY_TLS_CERT` and `REEVE_BLE_PROXY_TLS_KEY` and refuses to start without them; it never falls back to plain. `plain` serves `ws://`, logs a warning at every start, and refuses to start if a certificate or key is also set. Anything else refuses to start. |
| `REEVE_BLE_PROXY_TLS_CERT` / `_KEY` | PEM paths inside the container. Required with the `tls` transport. Both or neither: half-configured TLS is refused rather than silently downgraded. See [TLS with the compose file](#tls-with-the-compose-file). |
| `REEVE_BLE_PROXY_CONNECT_TIMEOUT_MS` | How long a connection to a device may take before the proxy cancels it at the radio and resumes scanning. Default `15000`, at most `57500` (larger values are lowered, with a warning, so the adapter's own 120 s limit is never passed). It also bounds the wait to hear a device again (see below), so one connect can take twice this. |
| `REEVE_BLE_PROXY_RADIO_TIMEOUT_MS` | How long the radio has to reach `poweredOn` after start before the proxy logs an error naming the likely causes. Default `10000`. |

Do not pin `REEVE_BLE_PROXY_HCI` out of tidiness. A USB dongle can re-enumerate under load, `hci0` to `hci1` and back. noble reads the index once, at require time, so a pinned one survives until the first reset and then reports `poweredOff` for the life of the process. Left unset, the proxy resolves the adapter from `/sys/class/bluetooth` at start-up and says
which one it took.

The controller on the proxy machine has to have been initialised, so `bluetooth.service` must be unmasked and running on that host (see the
[FAQ](../faq.md#a-dongle-answers-no-hci-command-at-all)). The proxy does not need the adapter to be free: it drives the raw HCI
socket and coexists with a running `bluetoothd`. Without `CAP_NET_RAW` and `CAP_NET_ADMIN` it needs `sudo`, as any raw-HCI client
does.

In the plugin, set `bluetoothSource` to `bleProxy`, `bleProxyEndpoint` to `wss://<that-machine>:8460` and `bleProxyToken` to the
same value. Leave `bleProxyTransport` at `tls`; see [Plain ws://](#plain-ws) for the exception. A private TLS CA goes into the Reeve host setting
`Tls__TrustedCaCertificates`; restart the host, then redeploy the Matter adapter (on the Manual workload provider, render the
artifacts again and deploy them). An untrusted proxy certificate shows in Repair as "BLE proxy certificate not trusted".

In the log, `radio=` is the field worth reading:

```
BLE proxy connected  endpoint=wss://<host>:8460 radio=poweredOn protocolVersion=1
```

A proxy whose radio is `poweredOff`, `unauthorized` or `unsupported` accepts a scan and finds nothing, and every layer
above reports that as "the device is not in pairing mode". Anything but `poweredOn` is logged at `warn`.

The proxy does not leave that silent. If the radio is not `poweredOn` within `REEVE_BLE_PROXY_RADIO_TIMEOUT_MS` of start it logs
an `error` with the state and the likely causes: no permission to open the HCI socket (needs root, or `CAP_NET_RAW` and
`CAP_NET_ADMIN`; in the container image `no-new-privileges` removes them), the adapter down, or `rfkill`. A socket refused with `EPERM` is named as such at once. A scan asked of a radio
that is not `poweredOn` is accepted and starts when the radio comes up, with the same causes logged once; it is not refused,
because the adapter runs it beside discovery over the network and a refusal would fail that too. A connection asked of such a
radio is refused with the causes after a short grace.

What a commission does about a radio that cannot be used depends on how the device can be reached:

| Radio | Bluetooth-only QR code | Manual code, mixed QR code, sharing code, device on IP |
|---|---|---|
| reeve-ble-proxy: `poweredOn` | commissions | commissions over whichever path finds the device |
| reeve-ble-proxy: `poweredOff` for more than 8 s, `unauthorized`, `unsupported`, or connected and `unknown` for more than 15 s | fails at once with `ble_radio_not_powered`, naming the causes above | commissions over IP; Bluetooth finds nothing and the adapter logs why, once |
| reeve-ble-proxy: `poweredOff` for less than 8 s, `resetting`, or starting | waits for the radio, then commissions | commissions over IP |
| reeve-ble-proxy unreachable (adapter keeps redialling) | waits out the commission deadline; the adapter logs the proxy as unreachable | commissions over IP |
| ESPHome board, any state it reports | commissions, or waits out the deadline if the board hears nothing | commissions over IP |

An ESPHome board never produces `ble_radio_not_powered`: it reports nothing until it is asked to scan and reports `stopped`
whenever it is not scanning, so neither says the radio is unusable.

A device is only connected to if it was heard in the current scan. An advertisement heard before the scan that is now running
proves nothing: after a disconnect or a factory reset the device may be silent or at another address. The proxy waits (bounded by
`REEVE_BLE_PROXY_CONNECT_TIMEOUT_MS`) to hear it again, and refuses with a log naming it if it does not. A connection that does
not complete in time is cancelled at the radio and the scan resumes, so a fresh advertisement can be used.

### Security

The token is mandatory on both ends and cannot be switched off. It does not protect the pairing passcode: PASE is a
password-authenticated exchange, so an eavesdropper on this link learns nothing that lets them derive the session key. It
protects the radio. An open proxy is a Bluetooth adapter anyone on the network can drive, scan someone's home with, and use to
hold the one GATT connection a commissioner needs.

- Generate the token with `openssl rand -hex 32`. The minimum is 32 characters, enforced at startup.
- Do not reuse a Reeve credential. The value ends up on whatever machine holds the dongle, which is usually a laptop; it should be
  worth nothing anywhere else.
- The token travels in the `Authorization` header of the WebSocket upgrade, not in a protocol frame or a query string.
- TLS is on by default on both ends. The proxy refuses to start without a certificate and key, and the adapter dials only
  `wss://`. With `bleProxyTransport` at `tls`, a `ws://` address, loopback included, is not dialled: the adapter keeps running
  without a Bluetooth radio, logs the refusal at `error`, and Repair shows *BLE proxy refused: TLS is required and the address is
  plain ws://* until the link connects.
- The adapter always verifies the proxy's certificate: its chain against the system roots and the host's trusted CA list, and its
  host name against the address. No setting turns that off, and `NODE_TLS_REJECT_UNAUTHORIZED=0` in the adapter's environment
  does not either. An untrusted certificate shows in Repair as *BLE proxy certificate not trusted*.
- Plain `ws://` is an explicit decision on both ends, see [Plain ws://](#plain-ws). The token then crosses the network in clear,
  and with it the GATT stream of every commissioning and the advertisements the proxy hears.
- In the adapter's warning about plain `ws://`, loopback is judged on the URL's host after normalisation: `localhost`, an address
  in `127.0.0.0/8` (`127.1` included) or `[::1]`. `localhost.example`, `localhost.`, `foo.localhost`, `0.0.0.0`, `[::]` and
  `[::ffff:127.0.0.1]` are not loopback, and the warning says the traffic crosses the network.
- One client at a time; a second is refused with HTTP 409. There is one radio, and two commissioners driving it would each open
  GATT connections the other does not know about.
- The client slot is released on silence, not only on `close`. A link that dies without FIN or RST (a sleeping laptop, a Wi-Fi
  roam, a NAT idle expiry) raises neither `close` nor `error`. Both ends ping every 10 s and terminate the socket when the previous ping is still unanswered at the next 10 s tick, so a
  half-open link is detected between 10 and 20 s and the socket is terminated so its `close` fires: the proxy releases the radio
  and its peripherals, and the adapter falls into its ordinary redial backoff. Each end says so once, at `warn`: the proxy logs
  `a BLE proxy client stopped answering — releasing the radio it was holding`, the adapter `the BLE proxy stopped answering —
  dropping the link so it can be dialled again`. A commissioning in flight fails on the BTP session rather than on the detection.

#### TLS with the compose file

The compose file has no `volumes:` entry. Mount the certificate and key read-only through a second compose file, and pass both paths as seen inside the container:

```yaml
# tls.override.yml
services:
  ble-proxy:
    volumes:
      - /etc/reeve-ble-proxy/tls:/tls:ro
```

```bash
REEVE_BLE_PROXY_TOKEN="$(cat ble-proxy-token)" \
REEVE_BLE_PROXY_TLS_CERT=/tls/cert.pem REEVE_BLE_PROXY_TLS_KEY=/tls/key.pem \
  docker compose -f deploy/docker-compose.ble-proxy.yml -f tls.override.yml up -d
```

The certificate must name the host the adapter dials: put the machine's DNS name or IP address from `bleProxyEndpoint` in its
subject alternative names. Sign it with a CA the adapter trusts. For a private CA, add the CA certificate (not the proxy's own
certificate) to the Reeve host setting `Tls__TrustedCaCertificates`, restart the host, then redeploy the Matter adapter. One way
to make both with OpenSSL:

```bash
mkdir -p /etc/reeve-ble-proxy/tls && cd /etc/reeve-ble-proxy/tls
openssl req -x509 -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes -days 3650 \
  -subj "/CN=Reeve BLE proxy CA" -keyout ca.key -out ca.pem
openssl req -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes -subj "/CN=desk-pc.example.net" \
  -keyout key.pem -out proxy.csr
printf 'subjectAltName=DNS:desk-pc.example.net,IP:192.0.2.40\n' > san.ext
openssl x509 -req -in proxy.csr -CA ca.pem -CAkey ca.key -CAcreateserial -days 825 -extfile san.ext -out cert.pem
chmod 600 key.pem ca.key
```

Keep `ca.key` off the proxy machine once the certificate is signed. Put `ca.pem` in `Tls__TrustedCaCertificates`.

#### Plain ws://

On a network you trust with the dongle, TLS can be turned off. It takes both ends, so that neither falls back on its own:

- Start the proxy with `REEVE_BLE_PROXY_TRANSPORT=plain` and without `REEVE_BLE_PROXY_TLS_CERT` and `REEVE_BLE_PROXY_TLS_KEY`.
  It logs `TLS is off` at `warn` on every start.
- In the plugin, set `bleProxyTransport` to `plain` and `bleProxyEndpoint` to `ws://<that-machine>:8460`. The adapter logs
  `TLS to the BLE proxy is off` at `warn` on every start.

```bash
REEVE_BLE_PROXY_TOKEN="$(cat ble-proxy-token)" REEVE_BLE_PROXY_TRANSPORT=plain \
  docker compose -f deploy/docker-compose.ble-proxy.yml up -d
```

To go back to TLS, give the proxy a certificate and key, remove `REEVE_BLE_PROXY_TRANSPORT`, and set `bleProxyTransport` back to
`tls` and the address back to `wss://`.

### Known limits

- A dongle that re-enumerates makes the proxy exit, and it needs a supervisor to come back. `@stoprocent/noble` reads its
  device id once, at require time, and holds an HCI socket on that adapter. There is no supported way to re-point a loaded noble,
  so a process whose dongle moved cannot recover; only a fresh one can. On any state that is not `poweredOn` the proxy re-reads
  `/sys/class/bluetooth`, and if the adapter it bound is gone while another is present, it logs and exits with code 75
  (`EX_TEMPFAIL`). `deploy/docker-compose.ble-proxy.yml` sets `restart: unless-stopped`, so the container comes straight back and
  re-resolves the index. Run by hand from a terminal there is no supervisor: it exits and stays exited.

  It deliberately does not exit in the two neighbouring cases: an adapter that is still listed (switched off, `rfkill`-ed, or
  otherwise down: noble says `poweredOff` for all of these and raises `poweredOn` by itself when it returns), and no adapter at
  all (unplugged, where a restart policy would spin the container until somebody walks over).

- The adapter reconnects by itself, but a commissioning in flight is not resumed. If the proxy goes away, including silently,
  which the heartbeat above turns into a `close` within 20 s, the adapter reports every held peripheral as disconnected and dials
  again with a backoff capped at 30 seconds, forever. When it gets back in it re-announces the radio state and restarts the scan
  if one was running. A BTP session is state on a socket, so a commissioning that was mid-flight fails and you pair again.
- A proxy that is down when the adapter starts is retried, not written off. The radio is installed in a down state and dials
  in the background; the log says `commissioning over BLE is unavailable until it answers` and, when the proxy finally replies,
  `the BLE proxy answered at last`. Until then every Bluetooth operation is refused immediately rather than waiting out a
  two-minute connect.
- There is no npm package for the proxy. Run it from the image or from a checkout.

---

## What the adapter writes to the device

Reaching the device is half a commissioning; the other half is telling it which network to join. The adapter provisions that over
the NetworkCommissioning cluster (`0x0031`) during the handshake:

- Wi-Fi: from the SSID and passphrase you type into the commission form. Both or neither: a passphrase with no SSID is
  ignored.
- Thread: the dataset from the adapter's Thread source, read fresh for each commissioning. See
  [Commissioning a Thread device](./thread.md#commissioning-a-thread-device).

Both are offered together and matter.js runs only the stage the device has an interface for, so a Wi-Fi bulb and a Thread button
go through the same call. A device already on a network skips the stage entirely.

## Troubleshooting

Known problems and their fixes are in the [FAQ](../faq.md#bluetooth).
