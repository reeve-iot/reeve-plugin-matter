# Third-party notices

The Matter plugin and its images are under the MIT licence in [LICENSE](LICENSE).

Each artefact this repository publishes carries a notices file that its build generates. The file lists the third-party
works the artefact contains with their version and licence, and reproduces once each licence or notice text they carry:

| Artefact | Notices file |
|---|---|
| Plugin OCI artifact | `net11.0/THIRD-PARTY-NOTICES.md` in the plugin layer |
| `matter-adapter` image | `/app/THIRD-PARTY-NOTICES.md`, `/usr/share/doc/reeve/OS-PACKAGES.md` (every installed Debian package), and `/usr/share/doc/reeve-epskc/THIRD-PARTY-NOTICES.md` |
| `reeve-ble-proxy` image | `/app/THIRD-PARTY-NOTICES.md` and `/usr/share/doc/reeve/OS-PACKAGES.md` (every installed Debian package) |

The plugin's comes from [tools/third-party-notices/ThirdPartyNotices.targets](tools/third-party-notices/ThirdPartyNotices.targets)
when the plugin is published. When packaging strips host-shared packages, `SelectPluginLayerPackages.cs` picks the packages the layer keeps from the project's `project.assets.json`, as `reeve-plugindev pack` does. The file lists the NuGet packages in the publish output except
Reeve's own and those reachable only through the packages the host provides, which packaging strips from the layer. The plugin's direct dependencies are Reeve's own packages and host-shared ones, so its package list is empty. A
publish fails when a listed package carries no licence text and states no licence the generator holds a text for. A work
copied into the plugin itself, where the package list cannot see it, is declared in the project file: the Matter data
model tables in `src/Reeve.Plugins.Matter/Resources/matter-model.json`, generated from `@matter/model`, carry that
release's licence from [tools/third-party-notices/licenses](tools/third-party-notices/licenses). The release is the `@matter/main` pin in the adapter's
`package.json`, and the build fails when `licenses/matter.js-<release>.txt` does not exist.

The images' files come from [src/Reeve.Adapters.Matter.Node/scripts/third-party-notices.ts](src/Reeve.Adapters.Matter.Node/scripts/third-party-notices.ts),
which the image builds run with Node. The `matter-adapter` image lists the npm packages its bundle is built from, which
the bundler records in `bundle/packages.json`, and the packages copied beside the bundle; the `reeve-ble-proxy` image
lists every package in its production `node_modules`. Both leave out the `@reeve-iot` scope. A build fails when a listed
package carries no licence file and states no licence that needs no text, unless the generator holds its licence text in
`scripts/licenses` (the BSD-2-Clause text of `@yarnpkg/lockfile`, taken from the Yarn repository it is published from).

Works compiled or copied inside a package are declared in the generator with the package version they were reviewed in,
and the build fails when the image ships another version: Google's `cpu_features`, compiled into `cpu-features`, in both
images. Their licence text is read from the package itself. The `reeve-ble-proxy` image does not ship the npm package `usb`
(and so not the LGPL-2.1 `libusb` inside it): only the USB driver of `@stoprocent/bluetooth-hci-socket` loads it, and the proxy
runs on Linux, where that package uses the kernel HCI socket driver. The Dockerfile deletes `usb` after the production prune. The notices name `tini`, which the images
install from Debian, and point to its copyright file in `/usr/share/doc/tini/copyright`, and in the `matter-adapter`
image to the notices of the libraries linked into `reeve-epskc`, which
[native/reeve-epskc/THIRD-PARTY-NOTICES.md](src/Reeve.Adapters.Matter.Node/native/reeve-epskc/THIRD-PARTY-NOTICES.md)
lists by hand because CMake fetches them.

Both images also list their operating system userland. [tools/third-party-notices/os-packages.sh](tools/third-party-notices/os-packages.sh)
runs in the last step that installs packages (`tini`) and writes `/usr/share/doc/reeve/OS-PACKAGES.md`, which
`/app/THIRD-PARTY-NOTICES.md` points to: every installed Debian package, the base image's included (`node:26-slim`), with
its binary and source versions, the Reeve project's written offer for the source code of the GPL and LGPL packages
(valid at least three years after the last distribution of an image version, on request through this repository's issue tracker; the generator lists snapshot.debian.org source pages for convenience), each copyright file once and the common licence
texts. The build fails when the list is empty or a package has no `/usr/share/doc/<package>/copyright` file. The images
also carry the project's licence at `/usr/share/licenses/reeve/LICENSE` and the label
`org.opencontainers.image.licenses="MIT"`. [tools/third-party-notices/test-os-packages.sh](tools/third-party-notices/test-os-packages.sh)
covers the script's refusals and runs in CI.
