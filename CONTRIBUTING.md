# Contributing

## Building

You need the .NET 11 SDK and, for the adapter, Node.js 26 or newer (`engines` in
`src/Reeve.Adapters.Matter.Node/package.json`). The native Bluetooth binding is ABI-sensitive, so the adapter images are built
on the same Node major. Every .NET project targets `net11.0`. The Reeve SDK packages come from nuget.org and the adapter's
`@reeve-iot/workload-client` from npmjs.com.

```bash
dotnet build ReeveMatter.slnx -c Release

cd src/Reeve.Adapters.Matter.Node
npm ci
npm run build       # tsc, output in dist/
npm run bundle      # the single file the adapter image runs, bundle/main.mjs
```

The images build with Docker BuildKit for `linux/amd64` and `linux/arm64`; CI and the release build each architecture natively on its own runner. Pass `--platform linux/amd64` or `--platform linux/arm64` to choose the architecture. The Dockerfiles live in `src/Reeve.Adapters.Matter.Node`, which is the build context; the
repository root is passed as the named context `repo`, from which the images take `LICENSE` and
`tools/third-party-notices/os-packages.sh`:

```bash
docker build -f src/Reeve.Adapters.Matter.Node/Dockerfile \
  --build-context repo=. -t matter-adapter:dev src/Reeve.Adapters.Matter.Node

docker build -f src/Reeve.Adapters.Matter.Node/Dockerfile.ble-proxy \
  --build-context repo=. -t reeve-ble-proxy:dev src/Reeve.Adapters.Matter.Node
```

`deploy/docker-compose.matter.yml` builds the adapter image from this tree. `deploy/docker-compose.ble-proxy.yml` pulls the
proxy image at the tag written in the file, the release the file belongs to; the release changes it, see
[Releasing](#releasing).

How the adapter is bundled, and how the third-party notices of the images are generated, is in
[docs/development](docs/development/README.md).

To pack the plugin, install the `Reeve.PluginDev` tool and run it against the manifest:

```bash
dotnet tool install Reeve.PluginDev --version 1.12.0 --tool-path .reeve-tools
.reeve-tools/reeve-plugindev pack --project src/Reeve.Plugins.Matter/Reeve.Plugins.Matter.csproj \
  --manifest reeve-plugin.json --out pack-out --version 0.0.0-dev --unsigned
```

The packer writes the generated `declared` section into the packed `reeve-plugin.json`; the source manifest never carries it, and
the CI pack check and the release fail when the packed manifest lacks it.

## Testing

```bash
dotnet test ReeveMatter.slnx -c Release
sh tools/third-party-notices/test-os-packages.sh

cd src/Reeve.Adapters.Matter.Node
npm run typecheck
npm run test:unit
npm run test:e2e
npm run test:chip
npm run bundle
MATTER_E2E_ENTRY=bundle/main.mjs npx vitest run --config vitest.e2e.config.ts test/e2e/process.e2e.test.ts
```

The .NET tests and the adapter's unit suite need no Docker, no radio and no Reeve backend. The e2e suite starts real matter.js
nodes and commissions them over real mDNS on the local machine, so it needs multicast on the loopback or a LAN interface and
takes minutes; do not run two e2e suites at once on one machine, because they starve each other and fail with commissioning
timeouts. The last command runs the process-level suite against the bundle the image runs. A test whose pass depends on machine
speed runs only with `REEVE_RUN_PERFORMANCE_TESTS=1`.

The SDK device suite (`test:chip`, `test/chip/`) commissions example devices from the Matter SDK (connectedhomeip) through the
adapter's own command handlers and drives them, so the controller is tested against the reference device stack and not only
against matter.js. Each device is a container of the pinned `connectedhomeip/chip-cert-bins` image on the host network; the
suite needs Docker and multicast like the e2e suite. Expectations come from the Matter specification and the device type, not
from what the adapter does today, and a case that disagrees with the specification is a defect to fix, not an expectation to
relax. The image exists for linux/arm64 only: CI runs the suite natively on the adapter job's arm64 leg, and an amd64 machine
needs the arm64 emulator registered once per boot:

```bash
docker run --privileged --rm tonistiigi/binfmt --install arm64
```

Without it the suite refuses to start and says so. `MATTER_CHIP_IMAGE` runs it against another build of the image.

A test should assert what the code does, not that a constant still holds its literal. The exceptions compare two artefacts that
must agree, and so read files other than fixtures; they are listed in [docs/development](docs/development/README.md#tests-that-read-source).

## Things to keep in step

- The plugin and the adapter share no assembly. The JSON files under `tests/fixtures/` hold the message payloads, frame kinds, error codes, timeouts and limits the two sides must agree on: the
  adapter's tests pin what its serializers emit and what its parsers accept to those files, and the C# tests read the same files
  through the real records and constants. Change a message in `src/Reeve.Matter.Protocol` and in the adapter together, and update
  the fixture. Matter wire types belong in `Reeve.Matter.Protocol`, never in the shared `Reeve.Adapters.Protocol`.
- `<ReeveSdkVersion>` in `Directory.Build.props` pins every `Reeve.*` SDK package the plugin uses. `reeve-plugindev pack` writes
  each build's `minSdkVersion` as the higher of the committed floor and the resolved `Reeve.PluginAbstractions`, so when you
  move the pin, set `minSdkVersion` in `reeve-plugin.json` to the same version. `manifestGuards.test.ts` fails when they
  drift. `PLUGINDEV_VERSION` in both workflows and the `--version` of `Reeve.PluginDev` in the command above move with the SDK.
- `@reeve-iot/workload-client` in the adapter's `package.json` equals `<ReeveSdkVersion>`; `versionPin.test.ts` asserts it.
- `@matter/*` is pinned to an exact version, because the adapter relies on behaviour verified against it. Bumping it also
  regenerates the embedded Matter model table, see [docs/development](docs/development/README.md#regenerating-the-model-table).
- When a deadline on one side of the wire changes, change the one that must outlast it. The pairs are tabled in
  [the architecture overview](docs/architecture/README.md#deadlines-that-must-stay-ordered).
- `<EnableDynamicLoading>true</EnableDynamicLoading>` stays on the plugin project. Without it the build emits no `.deps.json` and
  Reeve cannot resolve the plugin's dependencies.
- Matter message kinds, store keys, manifest parameter ids and volume ids are persisted or on the wire. Do not rename them.

## Pull requests

Open pull requests against `main`. The CI workflow (`.github/workflows/ci.yml`) builds the solution, runs the .NET tests on amd64 and the
adapter's typecheck and unit suites on both architectures, the adapter's e2e and process suites on amd64 only, the SDK device
suite on arm64 only, the OS package
notices test `tools/third-party-notices/test-os-packages.sh`, builds both images on both architectures without pushing them, and
packs the plugin without a signature. Update the documentation and `CHANGELOG.md` in the same pull request when behaviour, configuration, ports or the
manifest change.

CodeRabbit reviews a pull request once, when it is opened against `main`. Later pushes are not reviewed automatically:
comment `@coderabbitai review` to review the commits since the last review, or `@coderabbitai full review` to review
the whole change again. Renovate's pull requests are skipped. Its settings live in `.coderabbit.yaml`.

### Which jobs run

The first CI job, `changes`, uses `dorny/paths-filter` to tell which areas a change touches, and every other job waits for it
and runs only when its area changed:

| Output | Jobs | Paths that start it |
|---|---|---|
| `dotnet` | Build and test the plugin, with its SonarQube Cloud analysis and the OS package notices test | `src/`, `tests/`, `tools/third-party-notices/`, `.github/`, the .NET build files, `reeve-plugin.json` |
| `adapter` | Test the adapter on both architectures | `src/Reeve.Adapters.Matter.Node/`, the wire fixtures, `reeve-plugin.json`, `Directory.Build.props`, `MatterClusterMapper.cs` and `Resources/` of the plugin |
| `images` | Build the images and pack the plugin | `src/`, `LICENSE`, `reeve-plugin.json`, `tools/third-party-notices/`, the .NET build files |

The SonarQube Cloud analysis reads the whole of `src/`, the adapter included, so an adapter change also runs the `dotnet` job.
A change that touches none of the lists, such as documentation, `CHANGELOG.md`, `deploy/` or `renovate.json`, runs no job.

A change to `ci.yml` runs every job. So does a run started by hand and every release: the Release workflow calls `ci.yml` on
a tag, which the workflow treats as a full run, and its `ci` job grants the `changes` job the read permissions it needs. A push
to `main` is compared with the last green run on `main`, so an area changed by a run that was replaced or failed is tested by
the next one; with no usable green run every job runs. No ruleset requires a status check. A job skipped by the filter
reports success, but a skipped matrix job reports one check under its unexpanded name, so a required check on a single leg
such as `Test the adapter (amd64)` would never be reported.

A job that starts reading a new place, such as a new folder, a root file or a file of another job's area, needs that place in
its list in `ci.yml`. When unsure, add the path: an extra run costs minutes, a missed one lets a break through.

Renovate keeps NuGet packages, npm packages, the Dockerfile base images and GitHub Actions up to date. The Reeve SDK packages, `@matter/*`
and the major versions of .NET and Node are bumped by hand.

### SonarQube Cloud

The `CI` workflow also uploads a SonarQube Cloud analysis when the `SONAR_TOKEN` secret is present. The project uses the
built-in **Sonar way comprehensive** quality profile, and everything else about the analysis lives in
`.github/sonarqube/SonarQube.Analysis.xml`, which the scanner reads through `/s:`: the coverage settings and the rules
the repository turns off. SonarQube Cloud raises only rules scoped to test code in the test projects. The adapter's
unit tests write `src/Reeve.Adapters.Matter.Node/coverage/lcov.info` with paths relative to the repository root, and the
`dotnet` job runs them before the analysis ends.

The adapter's two process entry points, `src/main.ts` and `src/bleProxyMain.ts`, are covered by the e2e and process suites, not
by unit tests, and the coverage that reaches SonarQube Cloud comes from unit tests only. They are excluded from coverage and
nothing else: every rule, S3776 included, still applies to them.

The C# rules turned off:

| Rule | Why it is off |
|---|---|
| S108 empty block | An empty `catch` of a named exception is the deliberate form here, and the rule asks for a comment, which the code does not carry. Swallowing a generic exception is still caught by S2486. |
| S3267 loop to LINQ | A plain loop is kept where it allocates less; the choice is not a defect. |
| S3358 nested ternary | Style only. |
| S2325 could be static | Duplicates CA1822, which the build already reports. |
| S3265 bitwise on a non-flags enum | External APIs, such as Npgsql's `NpgsqlDbType.Array`, compose values of a non-flags enum by bitwise or; that is their API. |
| S1994 loop counter not in the condition | Flags the `for (var attempt = 1; ; attempt++)` retry form. |
| S3871 exception type not public | Internal exceptions that never leave the assembly are deliberate. |
| S1075 hard-coded path | Flags documented default paths and URIs. |
| S2094 empty class | Flags marker types. |
| S2699 test without an assertion | Tests prove behaviour through awaited signals and shared helpers that the rule does not recognise. |
| S3236 caller information passed explicitly | A guard on a member of an argument passes the argument's name, so `ParamName` names a parameter, as S3928 asks. |
| S6667 exception not passed to the log call | An expected condition, such as a timeout the code waits for or a lost race, is logged as a sentence; its stack trace says nothing. |
| S107 too many parameters | Constructors take their injected dependencies, and internal helpers take the state they work on explicitly. A parameter object made only to lower the count adds a type without making the code clearer. |

The rules turned off in the other languages:

| Rule | Where | Why it is off |
|---|---|---|
| S3358 nested conditional | TypeScript | Style only, as in C#. |
| S6759 React props read-only | TypeScript | Props are never assigned, and wrapping every props type in `Readonly<>` changes nothing at run time. |
| S7679 shell parameters assigned to locals | shell, workflow `run` steps | Style only; short functions read `$1` directly. |
| S8707 path injection | `src/Reeve.Adapters.Matter.Node/scripts/**` | The release tooling takes paths from the person who runs it; there is no untrusted caller. |

A rule is turned off here, with its reason in a table, never in the SonarQube Cloud quality profile. A single
finding that is wrong, or one the code keeps on purpose, is marked as a false positive or won't fix in SonarQube Cloud.

No method may exceed a cognitive complexity of 15 (S3776). The rule is on in SonarQube Cloud and reports on the pull
request; split the method rather than raising the limit.

## Releasing

1. Move the changes under a new version heading `## [X.Y.Z]` in `CHANGELOG.md`; the release fails without that heading.
2. Set `version` to `X.Y.Z` in `reeve-plugin.json`, `src/Reeve.Adapters.Matter.Node/package.json` and its `package-lock.json`, and set the proxy image tag in `deploy/docker-compose.ble-proxy.yml` to `X.Y.Z`.
3. Merge to `main`, wait for its CI run to pass, then push the tag `vX.Y.Z`. The tag sets the version of all three artefacts.

The Release workflow (`.github/workflows/release.yml`) runs CI and, at the same time, checks that the `REEVE_PLUGIN_SIGNING_KEY`
secret of the GitHub Environment `release` holds the Reeve publisher ML-DSA-65 key, packs and signs the plugin once against a placeholder image digest, builds both images
natively for amd64 and arm64 and extracts the release notes. Nothing is pushed until all of those have passed. Then it pushes each architecture's image to ghcr by digest and joins them into a multi-architecture index tagged `X.Y.Z` in
`ghcr.io/reeve-iot/reeve-plugin-matter/matter-adapter` and `ghcr.io/reeve-iot/reeve-plugin-matter/reeve-ble-proxy`. It stamps the
digest of the adapter's index and the tag into the manifest, packs the plugin with `reeve-plugindev pack`, signing it under the
`reeve` signer label, and pushes it to `ghcr.io/reeve-iot/reeve-plugin-matter:X.Y.Z`. Then it creates the GitHub Release with that
version's `CHANGELOG.md` section as its notes. A version whose plugin artifact is already on ghcr is not pushed again, and an image
tag that holds different per-architecture images fails the run, so do not move a published tag; to correct a bad release, publish
the next version. A registry answer other than "not found" or "denied" (ghcr answers "denied" for a package that does not exist yet) fails the run instead of being read as "not published". The run also fails when the tag is not on `main` or `deploy/docker-compose.ble-proxy.yml` does not use the proxy image of that version. After a failed
run, re-run only the failed jobs: a full re-run rebuilds the images, whose digests differ from the ones already tagged.

The jobs that read the signing key run in the GitHub Environment `release`. The key is an environment secret only, with
no repository-level copy: a maintainer creates the environment once, with the secret and a deployment rule that admits
only release tags (`v*`), as a tag rule rather than a branch rule, so no other workflow or branch can read the key.
