# Thread

The Matter adapter has no Thread radio and runs no border router. A Thread device reaches Reeve the
way it reaches any other Matter controller: through a Thread Border Router on your network, over
plain IPv6. The adapter takes the Thread network from the border router you already run — Home
Assistant's OpenThread Border Router add-on, a standalone ot-br-posix, or anything that serves the
ot-br-posix REST API — and needs no capability, radio or device mount to do it.

Wi-Fi and Ethernet devices need nothing from this page. Bluetooth commissioning of a factory-fresh
device is a separate radio question: [Bluetooth setup](./bluetooth.md).

## What Reeve needs from the Thread network

| Need | Provided by | Used for |
|---|---|---|
| A route from the adapter's host to the mesh | the border router's Router Advertisement, accepted by the host | every operation on a Thread device |
| The mesh's Matter services on the LAN | the border router's mDNS advertising proxy | finding Thread devices |
| The Thread active dataset | a Thread source, below | putting a new device on the mesh over Bluetooth, and onboarding from a phone |

A Thread device that is already on the mesh needs only the first two. The dataset matters once, at
commissioning.

## The host accepts the border router's routes

A border router advertises its off-mesh-routable prefix on the LAN in a Router Advertisement with a
Route Information Option. The host running the adapter must accept it. On the LAN interface:

```bash
sudo tee /etc/sysctl.d/60-thread-ra.conf <<'EOF'
net.ipv6.conf.eth0.accept_ra = 2
net.ipv6.conf.eth0.accept_ra_rt_info_max_plen = 64
EOF
sudo sysctl --system
```

Replace `eth0` with the interface that faces the LAN. `accept_ra = 2` is required on a host that
forwards packets, which every Docker and Kubernetes node does; the default `1` ignores the
advertisement there. This is host configuration, not a privilege of the workload.

With host networking the adapter uses the host's interface, so the settings above are the whole fix. An
adapter in a container with its own interface, for example Multus or macvlan, has its own network
namespace: the sysctls that count are that interface's inside the pod, not the host's. Set
`accept_ra` (`2` when the pod forwards) and `accept_ra_rt_info_max_plen` (at least `64`) on that
interface in the pod's network configuration.

## Running a border router

### Border router requirements

Run the border router on the machine that holds the radio. What Reeve depends on, whatever the
image's own flags are called:

- The router advertises on the LAN itself, for routing and for mDNS.
- The radio, its device access and the privileges the router needs belong to the border router's
  container; follow the router's own documentation. The adapter asks for none of them.
- For the `borderRouter` and `borderRouterProxy` sources, the REST API is reachable from the adapter at
  the address you configure. Read [What exposing REST means](#what-exposing-rest-means) before doing this.

### ot-br-posix in LXC

The same requirements, in the container: bridge it onto the LAN so it has its own address, pass the
radio through as a character device, allow `/dev/net/tun`, and set the host's RA settings above on
the LXC host as well as on the machine that runs the adapter. The adapter reaches the REST API at the
container's LAN address.

### A hub's border router

Home Assistant's OpenThread Border Router add-on serves the REST API, and exposing it on the LAN is an
add-on option. The border routers built into Apple, Google, Amazon and similar hubs do not serve it and
never disclose their dataset. They still carry Matter traffic to the mesh: use
[Sharing a device from a hub](#sharing-a-device-from-a-hub) to put a device on Reeve.

### A hub's border router as Reeve's Thread radio

Use this when you run no border router of your own and a Google TV Streamer, Nest Hub (2nd gen), Nest
Wifi Pro or another hub is the only Thread border router on the LAN. Reeve then needs no dataset: the
Android app puts the device on the hub's network, and Reeve reaches it over IP through the hub.

- Network interface. The interface the adapter uses must accept the hub's route: Router
  Advertisements with Route Information Options, `accept_ra = 2` when forwarding is on and
  `accept_ra_rt_info_max_plen` of at least `64`. On host networking that is the host's interface; with
  its own interface in the pod it is that interface, in the pod's namespace. See
  [the host accepts the border router's routes](#the-host-accepts-the-border-routers-routes).
- Source. Leave `threadSource` at `none` (labelled "None / External hub" in the form): no Reeve-managed source, the hub's
  border router forms the network.
- Commissioning. Commission the device with the Reeve Android app. Once Reeve has adopted the device
  nothing depends on the phone: Reeve talks to it over IP through the hub's border router.
- Route check. The Thread status shows, for each mesh the adapter sees on the LAN, whether its
  network namespace has a route to it. This is a diagnostic only: the plugin raises no issue for it. The
  verdict comes from the route table alone: any non-default, non-reject route covering the mesh prefix
  counts. The route comes from the border router's Router Advertisement Route Information Option, which the
  host accepts or ignores; the status shows the interface settings read. The check only reports and
  changes no setting. See [The status view](#the-status-view) and
  [the host accepts the border router's routes](#the-host-accepts-the-border-routers-routes).

The hub becomes a runtime dependency. While it is in standby, rebooting or installing a firmware update,
the mesh may have no border router, and the Thread devices behind it are unreachable until one is back.
Keep the hub powered.

A hub can also re-form its network, for example after a reset; devices commissioned onto the old network
must then be recommissioned. A second border router on the same Thread network, such as another hub, keeps
the mesh reachable when one of them is down.

#### When the hub's border routers lose power

A border router that loses power cannot withdraw its route, so the host keeps the route until its
lifetime runs out. Until then the route check still says the mesh is routed although nothing is
reachable. A node shows offline after at least 10 minutes without a report. The border-router list in the
status view drops a router when its mDNS records expire after it stops answering (see
[Border router discovery](#border-router-discovery)); it does not prove that the router's route or REST
API is usable.

## Border router discovery

The adapter browses `_meshcop._udp.local` with PTR queries on the mDNS interface selected by
`mdnsScope`, which is every interface with `all`. It queries at start-up, again after 2 and 6 seconds, and then every 40 seconds,
and sends no cached known answers, so devices that suppress known answers still refresh their SRV and
address records. A router whose records expire without a fresh answer drops from the list and returns
when it answers again.

IPv4 multicast membership uses the selected interface's IPv4 address, so IPv4 mDNS answers reach the
adapter on that interface. With `mdnsScope` set to `all`, IPv4 is still joined on the host's
default-route interface only: on a host with several networks set `interface` or `subnet`. An interface
that is removed and recreated needs an adapter restart.

## Thread sources

The adapter uses the source selected by `threadSource`. The manifest parameters reach the adapter as these environment variables:

| Parameter | Environment variable |
|---|---|
| `threadSource` | `MATTER_THREAD_SOURCE` |
| `threadBorderRouterUrl` | `MATTER_THREAD_BORDER_ROUTER_URL` |
| `threadBorderRouterProxyUrl` | `MATTER_THREAD_PROXY_URL` |
| `threadBorderRouterProxyHeaderName` / `threadBorderRouterProxyHeaderValue` | `MATTER_THREAD_PROXY_HEADER_NAME` / `MATTER_THREAD_PROXY_HEADER_VALUE` |
| `threadBorderRouterSshHost` / `Port` / `User` / `PrivateKey` / `HostKey` | `MATTER_THREAD_SSH_HOST` / `PORT` / `USER` / `KEY` / `HOST_KEY` |
| `threadDataset` | `MATTER_THREAD_DATASET` |

The adapter publishes its Thread status every 30 seconds. The interval is an internal setting, `Matter__ThreadStatusIntervalSeconds` (minimum 1, see [configuration](configuration.md#internal-settings)), not a manifest parameter. Keep it below 90, the age after which a status no longer counts for an import. With `none` (labelled "None / External hub": no
Reeve-managed source) the plugin can send an imported network at runtime. The plugin keeps the accepted dataset in its instance object storage with data protection,
and sends it again when a new adapter process starts. The dataset is not a workload parameter, so an import
does not restart the adapter or change the operator's configuration.

| Configured | Source | Dataset for commissioning and onboarding | Status |
|---|---|---|---|
| `borderRouter` (OTBR REST API) | `border-router` | read from the border router at `threadBorderRouterUrl` for every request | read from the border router every 30 seconds |
| `borderRouterProxy` (OTBR behind an authenticating proxy) | `border-router`, transport `proxy` | read through the proxy at `threadBorderRouterProxyUrl` for every request | read through the proxy every 30 seconds |
| `borderRouterSsh` (OTBR over SSH) | `border-router`, transport `ssh` | read with `ot-ctl` over SSH from the host named in `threadBorderRouterSshHost` for every request | read the same way every 30 seconds |
| `dataset` (Plain dataset) | `dataset` | the pasted `threadDataset` | whether it is valid |
| `none` with no imported network | `none` | none | none |
| `none` with an imported network | `imported` | the network supplied by the plugin | always usable; dataset is withheld |

An imported network is accepted only when a Thread status from the last 90 seconds can browse border routers on the LAN
and one advertises the dataset's extended PAN id. Configured `threadSource` values take precedence. While one is set (`dataset`, `borderRouter`, `borderRouterProxy`
or `borderRouterSsh`) neither the sharing-code import nor "Forget the Thread network" is offered, and a stored import is left untouched: it
stays dormant, shown as shadowed, and applies again when `threadSource` returns to `none`. To forget it, switch the
source back to `none` first. An existing import blocks another ordinary accept. A start from a menu older than the source change is refused by the host as no
longer available on the replica that owns the adapter session; the plugin's own refusal, "a Thread source is configured on this
instance", is the backstop for a replica whose view differs and for the adapter's own answer, and it changes nothing.

### Importing a hub's network with its sharing code

The action "Use a hub's Thread network (sharing code from the hub)" imports a network with the code the hub
shows under "Share Thread network credentials". It is listed only while `threadSource` is `none` (before the first Thread status arrives the source is unknown and it counts as `none`), and no network is imported. Under a
configured source it is never listed, not even for a run in flight. Otherwise it stays listed while one of its runs is
in flight on that replica, and for ten minutes after a network it imported, so a poll that arrives late still gets its answer. A poll
that delivers the run's result ends that stay on the replica that answered it; when the success poll lands on another
replica, the replica that ran the read can keep the flow listed for up to ten minutes, and a start there ends with
"a Thread network is already set" at the intro card. When several hubs offer a code the form also asks which one, and
a code whose check digit does not match is read anyway with a warning. A start from a menu that has gone stale is
refused by the host as no longer available, before anything is entered. The plugin also checks precedence when the
intro card is continued and again before it reads, which covers the ten minutes above, so a start in that window ends
with "a Thread network is already set" before a code is typed and without using an attempt.

One adapter read is made per entered code and is never retried, even when the flow moves to another replica or
the plugin restarts: the start is recorded in the plugin's distributed cache (the instance's object storage when the
cache is not granted) before the code is sent. The record holds no code and no network key. A poll that finds the
record but no result on its own instance keeps polling for up to two minutes, reports the outcome once the reading
instance records it, and otherwise ends with "the read was interrupted" and asks for a new code. Without the cache the
record is a best-effort object, so two replicas starting the same flow at the same instant can both read.

A wrong code uses an attempt, and a used-up or timed-out read needs a new code from the hub. Some hubs, the Google TV
Streamer among them, send no DTLS alert for a wrong code and simply stop answering, so the helper runs to its 30
second deadline: the step says so while it waits, and the outcome reads "the sharing code was wrong, the hub did
not answer, or the code was already used" (check the code on the hub's screen; a code lives 3 minutes; generate a new
one). A genuine rejection
(`sharing-code-rejected`) reads differently. After any of these, and after a used-up or timed-out read, the operator
is back on the code-entry step of the same flow and can enter the next code at once; each entry is one read of its own,
so the one-read rule above holds per entered code. A flow takes at most 10 entries; the last failed read ends it with an
error and the operator starts the action again. The stale-import repair
runs the same steps and replaces the stored network only after the new one is accepted.

### Importing the phone's network

The action "Use this phone's Thread network" imports the network the Reeve app's phone already knows. Only a client
that holds a Thread credential store lists it (`RequiredClientCapability` `thread.active-operational-dataset`), so the web
application never does. It is listed under the same rule as the sharing-code action, with no code and no attempts
involved. Its one step asks the app for the active operational dataset, with the extended PAN ids and names of the meshes
the plugin's Thread status lists, which every replica holds, as the non-secret hints `extendedPanIds` and `networkNames` (comma separated, same order). The value goes
through the same accept path with origin `phone`, and the outcomes reach the app as the sentences above. The host
resolves the flow before a submit and not again when it finishes; a resubmit after the network was stored is refused. A submit from a stale
menu ends with "a Thread network is already set" or "a Thread source is configured". The dataset is never logged, audited
or placed in an error.

### Forgetting an imported network

"Forget the Thread network" removes the imported network without changing `threadSource`. An imported record that cannot be read raises the `matter_thread_network_unreadable` issue while no source is configured; Forget removes it.

### When the imported network disappears

If the imported mesh is absent from browsed LAN status continuously for 30 minutes, the plugin raises the repair
issue `matter_thread_network_stale` with the import flow as its fix. Seeing the mesh clears the issue. The status view shows the import origin, date, name,
extended PAN id and whether a configured source shadows it.
The absence timer is process-local and resets after a plugin restart or handover, so a long outage across that
boundary can delay the issue until another full 30 minutes of browsed absence is observed.

### Choosing a source

The install wizard and the edit form show only the selected source's fields. The adapter reads only those
fields: values left in the other sources' fields are kept and never used. A selected source whose field is empty is
reported as unusable, not treated as `none`.

A change to any of these parameters reaches the adapter through a redeploy of the workload.
The runtime import is refused while any parameter source is selected. The heartbeat reports its source,
network name and extended PAN id, never the dataset or network key.

### `threadBorderRouterUrl`

The border router's address, for example `http://192.0.2.20:8081`. The scheme selects how the adapter
talks to it:

| Scheme | Reaches | Credentials |
|---|---|---|
| `http://` | the ot-br-posix REST API itself, on the open LAN | none |
| `https://` | the OTBR REST API over TLS | system roots plus the host trusted CA list |

The router behind either must be an ot-br-posix whose REST API serves `/node/dataset/active`:
thread-reference-20230710 or newer. Older builds have no dataset endpoint and report the node state as a
number, and show up as `border router answered unexpectedly`. The adapter only reads: `GET /node`,
`GET /node/dataset/active` and `GET /node/ba-id`. It has no operation that writes to the router.

A URL without a scheme (`192.0.2.20:8081`) is reported as not valid, and a scheme other than `http://`
or `https://` as unsupported.

#### TLS certificates

An `https://` border-router URL validates its certificate against Node's normal roots and the host CA
list in `Tls__TrustedCaCertificates`. Add the issuing CA to that host setting when the router uses
a private certificate, restart the host, then redeploy the Matter adapter: a changed list does not reach a running adapter on its
own. On the Manual workload provider, render the artifacts again and deploy them instead. Host CAs are also used for `wss://` BLE proxy connections. The certificate must
match the host name in the URL.

If the router is addressed by IP (e.g. `https://192.0.2.20:8443`), the certificate must include an IP
Subject Alternative Name (SAN) for that address. Host names (SNI) are not used for IP-addressed routers.

The adapter does not follow HTTP redirects.

### Behind an authenticating reverse proxy

Choose **OTBR behind an authenticating proxy** (`borderRouterProxy`) when the border router's REST API
sits behind a proxy that authenticates each request by one header: an Authentik outpost, oauth2-proxy,
or Caddy `forward_auth`, in front of the REST API on `127.0.0.1:8081`. The three reads are the ones
`threadBorderRouterUrl` makes, sent through the proxy.

| Parameter | Meaning |
|---|---|
| `threadBorderRouterProxyUrl` | `http://` or `https://`, with an optional path prefix (`https://otbr.example.net/otbr`); the three `GET`s go under it. |
| `threadBorderRouterProxyHeaderName` | The one header the proxy checks. Default `Authorization`. |
| `threadBorderRouterProxyHeaderValue` | Its value, for example `Bearer <token>`. Plain text or a reference to a secret provider. |

- The header is sent on every request. A name is refused when it is not an RFC 9110 token, or is `Host`,
  `Accept`, `Content-Length`, `Transfer-Encoding`, `Connection`, `Upgrade`, `TE`, `Keep-Alive` or
  `Proxy-Connection`. A value is written to the request exactly as given and is refused when it is empty or holds anything
  but a tab and printable ASCII (`0x20` to `0x7e`): a line break, NUL, any other control character or a
  non-ASCII character. That includes a trailing newline from a secret provider. Leading and trailing spaces
  are sent, but an HTTP receiver ignores them. A refused header leaves the adapter running and the Thread status says which parameter is
  wrong, without quoting the value.
- `https://` is checked as for the REST source: system roots plus `Tls__TrustedCaCertificates`, and
  the name must match. An untrusted certificate shows as an issue in Repair, as it does for the REST source.
- `http://` sends the header in clear. The adapter neither warns nor refuses: it is your network.
- The value never appears in a log, the status or an error message.
- A redirect is never followed. A forward-auth proxy set up for browsers answers a request it does not accept
  with a redirect to its sign-in page, so a redirect counts as a refusal: `border router proxy did not accept
  the header`. The warning in the adapter log names the redirect's scheme and host, never its path or query,
  and is written again only when that target changes, or after the proxy has answered normally in between.
- There is no OAuth2 flow in the adapter: it sends the value you give it, so the proxy must accept a
  long-lived credential in a header.

#### Recipes

Each recipe lets through `GET /node`, `GET /node/dataset/active` and `GET /node/ba-id` and nothing else, authenticated by the
header, in front of the REST API on `127.0.0.1:8081`. The match is on the exact request URI, case-sensitive: a query, a
percent-encoded character, a trailing slash, a dot segment, a doubled slash or another case is refused, and so are `POST`, `PUT`,
`DELETE` and any other path. In the examples `auth:8080` stands for your identity service and `otbr:8081` for the border router's
REST API: replace them with your own addresses. The nginx recipes return 401 to a request without a valid header; if your vhost
also serves browsers and you add `error_page 401 = @sign_in` there, a machine client gets a 302 instead, which the adapter
reports as not accepted.

**Caddy `forward_auth`**. Header name `X-Reeve-Token`, or any name your
auth service reads. Point `forward_auth` at your auth service, and set `uri` to its check endpoint.
The allowlist is the exact, case-sensitive request URI as received: `/Node`, `/node/`, `/node?x`, `/node%2Fba-id`
and `/node/dataset/pending/../active` are refused, so the recipe compares `{http.request.uri}` with `expression ... in [...]`.
`forward_auth` passes a 2xx on and returns any other answer of the auth service to the client, a sign-in
redirect included, which the adapter reports as not accepted.

```caddyfile
:8000 {
	@otbr {
		method GET
		expression {http.request.uri} in ['/node', '/node/dataset/active', '/node/ba-id']
	}
	handle @otbr {
		forward_auth auth:8080 {
			uri /auth/caddy
		}
		reverse_proxy otbr:8081
	}
	handle {
		respond "forbidden" 403
	}
}
```

**oauth2-proxy** behind nginx `auth_request`. Header name
`Authorization`, value `Bearer <jwt>`. Run oauth2-proxy with `--skip-jwt-bearer-tokens` and your OIDC
provider, and point the internal `/oauth2/auth` location at it
(`proxy_pass http://oauth2-proxy:4180/oauth2/auth`). The location carries the `Host`, `X-Real-IP` and
`X-Forwarded-Uri` headers oauth2-proxy's nginx integration page sets.

The adapter sends the same header until you change it. A token that expires stops working at expiry: the status then reads `border router proxy did not accept the header (refused, or redirected to sign in)` and you must set a fresh value. For a credential that does not expire, configure oauth2-proxy to accept one and send it in the header. See the oauth2-proxy documentation on JWT bearer tokens and on htpasswd authentication.

```nginx
events {}
http {
  server {
    listen 8000;
    location = /oauth2/auth {
      internal;
      proxy_pass http://auth:8080/oauth2/auth;
      proxy_set_header Host $host;
      proxy_set_header X-Real-IP $remote_addr;
      proxy_set_header X-Forwarded-Uri $request_uri;
      proxy_pass_request_body off;
      proxy_set_header Content-Length "";
    }
    location ~ ^/node(/dataset/active|/ba-id)?$ {
      limit_except GET { deny all; }
      if ($request_uri !~ "^/node(/dataset/active|/ba-id)?$") { return 403; }
      auth_request /oauth2/auth;
      proxy_pass http://otbr:8081;
    }
    location / { return 403; }
  }
}
```

**Authentik outpost** behind nginx `auth_request`. Header name
`Authorization`. Point the internal location at the proxy outpost
(`proxy_pass http://authentik-outpost:9000/outpost.goauthentik.io/auth/nginx`). The outpost needs `Host` and
`X-Original-URL` on that subrequest to know which provider and URL it is judging; Authentik's nginx
integration sets both, as the recipe does, and without them the outpost answers 500 to every request. The
`map` that defines `$ak_http_host` keeps a non-standard port in `Host`.
In the Authentik proxy provider, **External host** must equal the scheme, host and port of
`threadBorderRouterProxyUrl`, or the outpost finds no application for the request, and **Intercept header
authentication** must stay enabled (it is the default).

The adapter sends one fixed header and does not keep the outpost session cookie, so every poll authenticates anew. Send a credential the outpost accepts on every request, and see Authentik's documentation on header authentication for proxy providers. The recipe returns the outpost's refusal to the client.

```nginx
events {}
http {
  map $http_host $ak_http_host { default $http_host; '' $host; }
  server {
    listen 8000;
    location = /outpost.goauthentik.io/auth/nginx {
      internal;
      proxy_pass http://auth:8080/outpost.goauthentik.io/auth/nginx;
      proxy_set_header Host $ak_http_host;
      proxy_set_header X-Original-URL $scheme://$ak_http_host$request_uri;
      proxy_pass_request_body off;
      proxy_set_header Content-Length "";
    }
    location ~ ^/node(/dataset/active|/ba-id)?$ {
      limit_except GET { deny all; }
      if ($request_uri !~ "^/node(/dataset/active|/ba-id)?$") { return 403; }
      auth_request /outpost.goauthentik.io/auth/nginx;
      proxy_pass http://otbr:8081;
    }
    location / { return 403; }
  }
}
```

### `ot-ctl` over SSH

Choose **OTBR over SSH** (`borderRouterSsh`) when you would rather not expose the REST API at all. The
adapter logs in to the border router's host with a dedicated key and runs eight fixed, read-only `ot-ctl`
commands. The router side is a user whose key can run nothing else; the REST port stays on `127.0.0.1`.

| Parameter | Meaning |
|---|---|
| `threadBorderRouterSshHost` | The host name or IP address of the machine that runs the border router. |
| `threadBorderRouterSshPort` | The SSH port. Default `22`. |
| `threadBorderRouterSshUser` | The dedicated user, `reeve-ot` below. |
| `threadBorderRouterSshPrivateKey` | An unencrypted private key, ed25519 recommended. Plain text or a reference to a secret provider. A one-line input drops the line breaks of a pasted key; the adapter rebuilds it. An encrypted key, or text that is not a key, makes the source unusable and the status names the parameter. |
| `threadBorderRouterSshHostKey` | The SHA-256 fingerprint of the router's host key, `SHA256:<base64>`, as `ssh-keygen -lf` prints it (the adapter offers ed25519 first). Required. |

The adapter authenticates by public key only: no password, no keyboard-interactive, no agent. It never
trusts a host key on first use. A router that presents any other key than the pinned one is refused before
the adapter authenticates, because an impersonated router could hand over its own Thread dataset and pull
every device you commission into someone else's mesh. Read the fingerprint on the router's own console,
not over the network (`ssh-keyscan` would pin whatever answers):

```bash
ssh-keygen -lf /etc/ssh/ssh_host_ed25519_key.pub     # 256 SHA256:AbC... root@router (ED25519)
```

Use the second field. The adapter offers `ssh-ed25519` first, so a router that also has RSA and ECDSA host
keys presents the pinned one. If you replace the router's host keys, set the new fingerprint.

#### The router side

1. A dedicated user whose login shell is `/bin/sh`. sshd runs a forced command through the login shell, so
   `nologin` would break it. Give the user no password, and do not lock it with `passwd -l`, which blocks key
   logins on some systems:

   ```bash
   useradd --create-home --shell /bin/sh reeve-ot && usermod -p '*' reeve-ot
   ```

2. A key pair, made on a machine you trust. Paste the private key into `threadBorderRouterSshPrivateKey`
   and keep only the public half on the router:

   ```bash
   ssh-keygen -t ed25519 -N '' -C reeve-matter -f reeve-matter
   ```

3. In `~reeve-ot/.ssh/authorized_keys`, one line. `restrict` turns off port forwarding, agent and X11
   forwarding, a terminal and the user's rc file; `from` limits the key to the nodes the adapter can run on;
   `command` runs the wrapper whatever the client asks for:

   ```
   restrict,from="192.0.2.10,192.0.2.11",command="/usr/local/sbin/reeve-ot-read" ssh-ed25519 AAAA... reeve-matter
   ```

   Keep `.ssh` and the file owned by `root` or the user and not writable by anyone else, or sshd ignores them.

4. The wrapper, `/usr/local/sbin/reeve-ot-read`, mode `0755`, owned by `root`. It maps what the client asked
   for to one fixed command line by exact match, with no word splitting of the input, and refuses everything
   else with exit status 1:

   ```sh
   #!/bin/sh
   ot() { exec sudo -n /usr/sbin/ot-ctl "$@"; }
   case "${SSH_ORIGINAL_COMMAND-}" in
     "dataset active -x") ot dataset active -x ;;
     "state") ot state ;;
     "networkname") ot networkname ;;
     "extpanid") ot extpanid ;;
     "ba id") ot ba id ;;
     "version") ot version ;;
     "router list") ot router list ;;
     "child list") ot child list ;;
     *) echo "reeve-ot-read: command not allowed" >&2; exit 1 ;;
   esac
   ```

   Where `ot-ctl` lives is the wrapper's business; only the `ot()` line changes:

   | Border router | `ot()` body |
   |---|---|
   | ot-br-posix on the host | `exec sudo -n /usr/sbin/ot-ctl "$@"` |
   | ot-br-posix in Docker, container `otbr` | `exec sudo -n /usr/bin/docker exec otbr ot-ctl "$@"` |
   | ot-br-posix in an LXC container `otbr` | `exec sudo -n /usr/bin/lxc-attach -n otbr -- ot-ctl "$@"` |
   | ot-br-posix in an LXD container `otbr` | `exec sudo -n /usr/bin/lxc exec otbr -- ot-ctl "$@"` |
   | ot-br-posix in an Incus container `otbr` | `exec sudo -n /usr/bin/incus exec otbr -- ot-ctl "$@"` |

   Do not add the user to the `docker` group: that is root on the host.

5. A sudoers rule in `/etc/sudoers.d/reeve-ot` (check it with `visudo -c`) that lists exactly the same command
   lines, so the privilege is read-only too. For ot-br-posix on the host:

   ```
   reeve-ot ALL=(root) NOPASSWD: /usr/sbin/ot-ctl dataset active -x, /usr/sbin/ot-ctl state, /usr/sbin/ot-ctl networkname, /usr/sbin/ot-ctl extpanid, /usr/sbin/ot-ctl ba id, /usr/sbin/ot-ctl version, /usr/sbin/ot-ctl router list, /usr/sbin/ot-ctl child list
   ```

   For the container variants, repeat the eight commands with the wrapper's command in place of
   `/usr/sbin/ot-ctl`, for example `/usr/bin/docker exec otbr ot-ctl` or `/usr/bin/lxc-attach -n otbr -- ot-ctl`.

#### How the adapter reads

- The commands are `dataset active -x`, `state`, `networkname`, `extpanid`, `ba id`, `version`,
  `router list` and `child list`, each sent as one `exec` whose command string is exactly one of them.
  Nothing is built from your settings or from an answer. A node-state read needs `state` and fills the
  rest only from the commands that answer.
- An answer must end with a line `Done` and exit status 0. `Error 23: NotFound` to `dataset active -x`
  means the router has no active dataset; `ot-ctl` exits 0 after an `Error` line, and the adapter accepts
  that ending whatever the exit status. Any other ending, a non-zero exit status, more than 64 KiB, or
  no answer within 5 seconds is `border router answered unexpectedly`. When the wrapper refuses a command,
  the first line it wrote to stderr, cut to 200 characters, is in the adapter log at `warn`.
- One connection is kept, with keepalive, and each command is a channel on it. The adapter sends one
  command at a time. After a failure, or
  when a command does not answer in time, the connection is dropped and dialled again on the next read,
  with a backoff that grows to 30 seconds. An answer the adapter cannot use, such as a refusal by the
  wrapper, does not drop the connection.
- A connection older than 12 hours takes no new read: the next read dials a fresh one, calling for the key
  again. A read that has started finishes on its connection, which is closed afterwards. This is not a
  failure and shows nothing in the status.
- A change to the key or the pin reaches the adapter through a redeploy of the workload, like the other
  parameters.
- The private key never appears in a log, the status or an error message.

### `threadDataset`

The active operational dataset as hex. Read it from the border router:

```bash
ot-ctl dataset active -x
```

or from another source that shows the active dataset TLVs. Paste it as
it comes: spaces, line breaks, upper case, a `0x` prefix and the trailing `Done` are tolerated. The
adapter checks once at start that it is at most 254 bytes of whole TLVs and carries a network key (16 bytes), an extended PAN id (8 bytes) and a
channel (3 bytes); a TLV of another length reads as missing. A dataset that fails the check does not stop the adapter — Wi-Fi and Ethernet devices keep
working — and is reported in the status.

The dataset contains the network key. Treat it as a password. The status heartbeat never carries it,
and the adapter never logs it.

A pasted dataset is fixed until you change it. If you rebuild the mesh, edit the parameter and redeploy
the workload.

## What exposing REST means

The ot-br-posix REST API has no authentication and no TLS, and it accepts writes. Exposing it on the
LAN means that anyone on that LAN can read the Thread network key and rewrite the mesh. Expose it
only on a network you trust, and firewall it to the adapter's host if you can. Reeve's own requests are
reads; the exposure is the router's, not something the adapter adds.

`threadDataset` exposes nothing. If your network is not one you trust with that, paste the dataset and
leave REST on `127.0.0.1`.

A VPN such as WireGuard or Tailscale protects the path but not the API: every peer on the tunnel can still
write to the router. It needs no adapter setting; `http://` over the tunnel address works.

## The status view

Reeve's status view and diagnostics show the source, and when it is unusable, why. The message is also
the heartbeat's `Error`, and the plugin reports itself Degraded with it.

### Troubleshooting

| Message | Meaning and fix |
|---|---|
| `dataset invalid: <what is missing>` | `threadDataset` is not a usable dataset: `empty`, `not hex`, `odd number of hex digits`, `longer than 254 bytes`, `truncated TLV`, `extended TLV length is not supported`, `no network key`, `no extended PAN id` or `no channel`. Copy it again from `ot-ctl dataset active -x`. |
| `border router unreachable` | Nothing answered at `threadBorderRouterUrl` or `threadBorderRouterProxyUrl`, or what answered does not speak TLS for an `https://` address. For `borderRouterSsh`: nothing answered at the SSH host and port, the handshake did not finish, or the connection dropped. Check the address and port and the firewall; for the REST and proxy options also that the API is exposed beyond `127.0.0.1`. |
| `border router refused the credentials` | The address answered 401 or 403: something in front of the REST API, such as a reverse proxy, wants credentials. The `borderRouter` source sends no credential over either scheme; to reach a router behind an authenticating proxy choose `borderRouterProxy`. |
| `border router proxy did not accept the header (refused, or redirected to sign in)` | The proxy at `threadBorderRouterProxyUrl` answered 401, 403 or a redirect: the header name or value is wrong, or expired, or the proxy does not accept that credential for these three paths. |
| `threadBorderRouterProxyHeaderName ...` or `threadBorderRouterProxyHeaderValue ...` | The header is refused before any request: the message names the parameter and says why (not a token, a header the adapter sets itself, empty, or a character a header cannot carry such as a line break). |
| `border router refused the SSH key` | The router at `threadBorderRouterSshHost` rejected the key for `threadBorderRouterSshUser`: the public half is not in that user's `authorized_keys`, the `from` list does not include the node the adapter runs on, or sshd ignores the file because of its permissions. |
| `border router host key does not match the pinned fingerprint` | The router presented another host key than `threadBorderRouterSshHostKey`. If you replaced the router's host keys, pin the new fingerprint; if not, treat it as a possible impersonation and check what answers at that address. The adapter did not authenticate to it. The failure also shows as the Repair issue `matter_border_router_certificate_untrusted`, which clears when the key matches. |
| `threadBorderRouterSsh... is not set` / `is not a ...` | A setting of the SSH source is missing or malformed: the message names the parameter (`Host`, `Port`, `User`, `PrivateKey` or `HostKey`) and says why, without quoting the value. An encrypted key is refused with `use an unencrypted dedicated key`. |
| `border router certificate not trusted` | The `https://` address answered, but its certificate does not verify against system roots or `Tls__TrustedCaCertificates`, its host name does not match the URL, or it has expired. Check the host CA setting (restart the host, then redeploy the adapter after a change; on the Manual workload provider, render the artifacts again and deploy them) and certificate name. The failure also shows as the Repair issue `matter_border_router_certificate_untrusted`, which clears when the certificate verifies. |
| `border router answered unexpectedly` | Something answered that is not the ot-br-posix REST API, or reported a state the adapter does not know. Check the port. The same message covers an SSH wrapper refusal, a command that did not answer within 5 seconds, an answer over 64 KiB and a redirect on `borderRouter`. |
| `border router is detached` | The router is up but its Thread role is `disabled` or `detached`: it is not on the mesh. Check the radio and the Thread network on the router. |
| `unsupported border router URL scheme: <scheme>` | Use `http://` or `https://`. |
| `border router URL is not valid` | Write the address with its scheme, `http://<host>:8081` or `https://<host>:8443`. |
| `border router URL is not set` | `threadSource` is `borderRouter` and `threadBorderRouterUrl` is empty. Fill it in, or choose another source. |
| `border router proxy URL is not set` / `is not valid` | The same for `borderRouterProxy` and `threadBorderRouterProxyUrl`. |

With source `none` the view says "Thread: not configured" and lists the ways to add Thread devices.
Before the first heartbeat it says the status has not been received yet.

When the adapter sees Thread meshes on the LAN, the view adds a route line for each: routed, no route
or unknown. This is a diagnostic only; the plugin raises no issue for it. The verdict comes from the route
table alone, and any non-default, non-reject route covering the mesh prefix counts as routed. Without a published
off-mesh-routable prefix (the `omr` TXT key) the result is unknown. For "no route" the view also lists the
readable `accept_ra`, `accept_ra_rt_info_max_plen`, `accept_ra_rtr_pref` and `forwarding` values of the
adapter's interface, or of each IPv6 interface when none is selected, with the reminder that the adapter
needs a route to the prefix through the border router, normally learned from the router's Route
Information Option. Fixing it is up to the operator; see
[the host accepts the border router's routes](#the-host-accepts-the-border-routers-routes).

A router that loses power cannot withdraw its route, so "routed" can outlive it by up to the Route
Information Option lifetime; see
[When the hub's border routers lose power](#when-the-hubs-border-routers-lose-power). Once the verdict is
"no route", a node whose last known address lies in that prefix is reported as having no route to its Thread
mesh instead of no address: in the "No operational address" table, and in the log. If the verdict is already
"no route" when the node loses its address, the warning itself names the cause; otherwise one more log line
names it when the verdict arrives. The cause lasts only while a border router's
advertisement of that mesh is still listed; when it expires, the node reads as having no address again.

A healthy `border-router` source shows the network name, the role and the router count; over SSH it also shows the child count, and the diagnostics carry the ot-br-posix version.
A border router that is offline raises the same Degraded health as an invalid dataset; a pasted dataset
that is valid and a source that is `none` never do.

## Commissioning a Thread device

A factory-fresh Thread device is commissioned over Bluetooth, and the adapter must hand it the Thread
network. With a Thread source configured, it reads the dataset once when the attempt starts and hands it to the
device at the network stage.

With no source, or one that cannot supply a dataset, the commissioning fails at that stage with the
code `thread_dataset_unavailable`. With no source the message names importing the hub's network first (the action "Use a hub's Thread network
(sharing code from the hub)"), then the manual remedies: choose a `threadSource` and fill in `threadBorderRouterUrl`
or `threadDataset`, or commission the device in your hub's own app and share it to Reeve. When a source is configured
but failing it carries the source's own reason and offers no import, because a configured source blocks it: fix the
source, or set `threadSource` to None / External hub and import the hub's network. The reason is, for example `border router
unreachable` or `border router has no active dataset`. A device that is not Thread-only is unaffected,
and so is any commissioning of a device already on the network.

Each commissioning attempt reads its dataset once. A set or forget during that
attempt affects the next attempt, not the one already underway.

The same dataset is what a phone offers the operating system before it commissions a Thread device
onto your mesh. With source `none`, the phone commissions onto whatever Thread network it already
knows.

### Sharing a device from a hub

A device that is already on a mesh can be shared to Reeve without a dataset. Commission it with the
hub's own app first, then use the app's "share" or "link another service" action, which opens a
commissioning window and shows a pairing code. Give that code to Reeve's commission action. Reeve
joins over IP as a second administrator (multi-admin), and the device stays with its hub as well.
This is the route for a border router that never discloses its dataset.

The device must be reachable from the adapter over IPv6: [the host accepts the border router's
routes](#the-host-accepts-the-border-routers-routes), and the hub's border router advertises them.

## mDNS interface

`mdnsScope` chooses where Matter devices are discovered:

| `mdnsScope` | Discovery runs on |
|---|---|
| `all` (All interfaces, default) | every interface |
| `interface` (Via interface) | the interface named in `mdnsInterface`, for example `eth0` |
| `subnet` (Via subnet) | the first non-loopback interface holding an address in `mdnsSubnet`, an IPv4 or IPv6 CIDR such as `192.0.2.0/24`, resolved once at startup |

Only the selected option's field is read. A selected field left empty, a subnet that is not a CIDR, or a
subnet no interface holds an address in at startup stops the adapter with `refusing to start` (for the
subnet, with the interfaces it saw); it never falls back to every interface.

Unlike the Thread and Bluetooth sources, which only commissioning uses, mDNS is how devices are found at
runtime. `all` is fine on a host with one network and costly on a multi-NIC or VLAN host: choose the
interface the Matter devices and the border router share.
