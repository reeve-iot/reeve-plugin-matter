# CLAUDE.md

This file guides Claude Code and contributors working in this repository. [README.md](README.md) introduces the plugin,
[CONTRIBUTING.md](CONTRIBUTING.md) covers building, testing, pull requests and releases, and
[docs/README.md](docs/README.md) indexes the documentation.

## What this repository is

The Matter integration for Reeve, built and released independently of the platform
([reeve-iot/reeve](https://github.com/reeve-iot/reeve)) because it runs a Matter controller on the host network. It
ships three artefacts under one version: an in-process plugin DLL, the matter.js adapter image that the manifest
deploys, and a Bluetooth proxy image the operator runs next to a dongle. Wire messages live in `Reeve.Matter.Protocol`,
never in `Reeve.Adapters.Protocol`. It compiles against the published Reeve SDK packages and the adapter's npm workload
client, never the platform source tree; a cross-repository problem is fixed by releasing a package or raising a minimum
version.

## Build and test

```bash
dotnet build ReeveMatter.slnx -c Release
dotnet test ReeveMatter.slnx -c Release
cd src/Reeve.Adapters.Matter.Node && npm ci && npm run typecheck && npm run test:unit
```

The end-to-end suite commissions real matter.js nodes and takes minutes; its command is in
[CONTRIBUTING.md](CONTRIBUTING.md#testing), image builds and packing under [Building](CONTRIBUTING.md#building).

## Rules to read before changing code

[docs/architecture/README.md](docs/architecture/README.md#rules) holds the rules, including the deadlines on the two
sides of the wire that must stay ordered. [CONTRIBUTING.md](CONTRIBUTING.md#things-to-keep-in-step) lists what has to
stay in step and [docs/development](docs/development/README.md) the pins and the model table.

The plugin and the adapter share no assembly. The JSON files under `tests/fixtures/` hold the wire shape both sides are
tested against, so a message changes in the C# protocol, the adapter and the fixture together. The Reeve SDK pins,
`minBackendVersion` and the exact `@matter/*` pin all move by hand; which of them move together, and what a `@matter/*`
bump regenerates, is in the contributing guide. Keep `<EnableDynamicLoading>true</EnableDynamicLoading>` on the plugin
project.

## Engineering principles

Refuse rare cases instead of building mechanisms for them. The code does not have to survive every misuse: whoever
sets out to break an installation will manage it, and what matters is that the damage is noticed early and named in
plain words. Before adding a fallback, recovery path, retry, second check, compatibility shim or tolerant reader, ask
how often the case really occurs. If it is extremely rare, or only hand-crafted input reaches it, detect it, refuse it
with a clear error that says what the operator can do, and document the refusal. Stopping is a valid outcome; the
system does not have to recover from everything. When the choice is between a cheap detection with a refusal and heavy
machinery or a hopeful rescue, choose the refusal.

Source code carries no comments. Do not add any, including the explanatory comments a generated change tends to carry:
names, types and tests carry the meaning, and the documentation carries what code cannot show. The exceptions are tool
and compiler directives, doc comments on the public API of published packages, and licence headers of vendored files.

When review finds a serious defect, fix its cause and every other place that relies on the same assumption, not only the
line that showed it. When a plan disagrees with the code, the code wins.

Never claim a build or a test passed without the output that shows it. If you could not run something, say so.

## Tests

A test proves behaviour, never a value: assert what the code does, not that a constant holds its literal or that a file
contains a line. Never write a test that reads source or project files and matches a pattern; the few tests that compare
two artefacts that must agree are listed in [docs/development](docs/development/README.md#tests-that-read-source). No
fixed sleeps and no wall-clock assertions; use fake time or an awaited signal. The .NET tests use xUnit v3 and
AwesomeAssertions and the adapter uses Vitest.

## Documentation

Update the documentation a change affects in the same pull request. Describe the system as it is now, without history.
Use no internal hostnames, private addresses, home paths or credentials, in docs or anywhere else in a diff. Do not
commit plans, task lists, notes or scratch files.

## Pull requests

Open a pull request against `main` when the branch is finished and its tests pass. Use Conventional Commits and push
follow-up commits rather than force-pushing during review. Leave the Claude Code session link out of pull request
descriptions, comments and reviews, and end a description written by Claude with:

`🤖 Generated with [Claude Code](https://claude.com/claude-code)`
