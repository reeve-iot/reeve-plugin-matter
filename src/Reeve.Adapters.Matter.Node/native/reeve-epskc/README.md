# reeve-epskc

`reeve-epskc <border-agent-ip> <port>` reads one ePSKc line from stdin and writes the active operational dataset as one lowercase hex TLV line on stdout.

## Usage

Send the code followed by `\n` immediately, then close stdin. The process-wide 30-second alarm also covers reading stdin and commissioner initialization.

The code is 6 to 16 bytes.

The endpoint must be a numeric IPv4 or IPv6 literal. Scoped IPv6 literals such as `fe80::1%eth0` are accepted for link-local mDNS results, and names are rejected without a DNS lookup.

## Exit codes

| Exit | Meaning |
|---:|---|
| 0 | Dataset read succeeded; stdout contains its hex TLV |
| 1 | Unused |
| 2 | Usage, invalid IP/port, or missing/invalid code; no session started |
| 3 | DTLS rejected the code; an attempt was used |
| 4 | Connection could not be reached before the handshake completed |
| 5 | Petition was rejected after handshake; the code was consumed |
| 6 | Read or other post-handshake operation failed; the code was consumed |
| 7 | Internal error; no output is valid and session state may be unknown |
| 8 | Deadline expired; treat the code as consumed and generate a new one |

An OS signal or abort status is not a helper exit code; treat it as internal. Exit 1 is unused. Only exit 0 makes stdout valid.

## Timing and petition

The helper requests dataset flags `0`. A CoAP error or a timeout in the connect-only read triggers petition on the same connected session; it does not retry with flags `0xFFFF`.

The total deadline is 30 seconds, and the DTLS connect shares it. The connect-only read has an 8-second limit, leaving time for petition, a second read and a bounded best-effort resign. Petition is skipped unless at least two seconds remain for the request, plus the second-read and resign reserves.

Resign is sent asynchronously and the connection is closed after waiting up to one second for its callback; a reply is not guaranteed. The session flag is cleared after connect failure or read I/O/security errors rather than inferred from libcommissioner's state enum.

## Secrets and diagnostics

The stdin buffer and the local Config PSKc buffer are cleared with `explicit_bzero`; the process disables core dumps and dumpability. libcommissioner's internal copies remain until the process exits. The logger is null, DTLS debug is off, and no failure diagnostics are written. If petition times out, this libcommissioner version cancels it and moves its state to disabled; its subsequent `Resign` is a no-op. A late accepted petition can therefore remain active at the border agent until that agent's own commissioner-session timeout ends it.

## Release build

The release image builds from ot-commissioner `448f807e3246c46e5b82e4cdc12a9b0fb2a646ae` with its pinned gitlinks, using a full-history checkout so the SHA remains fetchable after upstream advances. The apt-provided compiler and build tools follow the `node:26-slim` distribution repositories and are not version-pinned, so the build is source-pinned but not bit-reproducible. Only commissioner and its dependency libraries are static; the executable uses the runtime's libc and libstdc++.

For local experiments, configure with `-DREEVE_EPSKC_TESTING=ON` to compile the test-only `REEVE_EPSKC_TEST_FORCE_PETITION=1` switch. The release build leaves this switch out of the binary, so adapter environment inheritance cannot enable it.

## Building and testing locally

From `src/Reeve.Adapters.Matter.Node`, with `git` and a C++ compiler installed (the build fetches ot-commissioner), the CMake build works without Docker and runs the contract tests against a recording fake; the image's
builder stage runs the same `ctest` gate.

```sh
python3 -m venv .venv-tools
.venv-tools/bin/pip install cmake ninja
.venv-tools/bin/cmake -S native/reeve-epskc -B native/reeve-epskc/build -G Ninja -DCMAKE_MAKE_PROGRAM="$PWD/.venv-tools/bin/ninja" -DCMAKE_BUILD_TYPE=Release -DREEVE_EPSKC_TESTING=ON
.venv-tools/bin/cmake --build native/reeve-epskc/build --parallel 4
.venv-tools/bin/ctest --test-dir native/reeve-epskc/build --output-on-failure
```

Probe a built binary against a test border agent only, feeding the code with a trailing newline on stdin:

```sh
printf '123456789\n' | ./native/reeve-epskc/build/reeve-epskc 127.0.0.1 9
```

An ICMP-refused local UDP port exits 4 at once; a silent peer exits 8 at the 30-second deadline; a code over 16 bytes or a host name exits 2
without touching the network. Against an OpenThread POSIX border agent with an ephemeral key started (`ba ephemeralkey start <code> 300000`),
the right code exits 0 with the dataset, a wrong one exits 3, and `REEVE_EPSKC_TEST_FORCE_PETITION=1` (testing builds only) exits 0 after a
petition that the border agent logs as resigned.
