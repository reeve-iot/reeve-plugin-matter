#!/bin/sh
set -u

script="$(cd "$(dirname "$0")" && pwd)/os-packages.sh"
base="$(mktemp -d)"
trap 'rm -rf "$base"' EXIT
failures=0
cases=0
glibc_copyright='glibc copyright'
bash_copyright='bash copyright'

check() {
    cases=$((cases + 1))
    if ! "$@"; then
        failures=$((failures + 1))
        echo "FAILED: $*" >&2
    fi
}

contains() { grep -qF -- "$2" "$1"; }
lacks() { ! grep -qF -- "$2" "$1"; }

new_root() {
    root="$base/root-$cases-$1"
    mkdir -p "$root/shims" "$root/etc" "$root/usr/share/common-licenses"
    printf 'ID=ubuntu\nPRETTY_NAME="Test Linux 1"\n' > "$root/etc/os-release"
    printf 'GPL text\n' > "$root/usr/share/common-licenses/GPL-3"
    ln -s GPL-3 "$root/usr/share/common-licenses/GPL"
    echo "$root"
}

add_dpkg_package() {
    mkdir -p "$1/usr/share/doc/$2"
    printf '%s\n' "$5" > "$1/usr/share/doc/$2/copyright"
    printf '%s\t%s\t%s\t%s\n' "$2" "$3" "$4" "$6" >> "$1/shims/packages"
}

install_dpkg_shim() {
    : > "$1/shims/packages"
    cat > "$1/shims/dpkg-query" <<SHIM
#!/bin/sh
cat "$1/shims/packages"
SHIM
    chmod +x "$1/shims/dpkg-query"
}

run_dpkg() {
    OS_PACKAGES_ROOT="$1" PATH="$1/shims:$PATH" sh "$script" "$1/out/OS-PACKAGES.md" > "$1/stdout" 2> "$1/stderr"
}

run_apk() {
    OS_PACKAGES_ROOT="$1" OS_PACKAGES_ALPINE_LICENSES="$1/licences" OS_PACKAGES_ALPINE_PACKAGES="$1/package-notices" \
        sh "$script" "$1/out/OS-PACKAGES.md" > "$1/stdout" 2> "$1/stderr"
}

new_apk_root() {
    root="$(new_root "$1")"
    rm -rf "$root/usr/share/common-licenses"
    mkdir -p "$root/lib/apk/db" "$root/licences" "$root/package-notices"
    echo 3.24.4 > "$root/etc/alpine-release"
    cat > "$root/lib/apk/db/installed" <<DB
P:musl
V:1.2.5-r1
o:musl
L:MIT

P:busybox
V:1.37.0-r2
o:busybox
L:GPL-2.0-only

P:libatomic
V:15.2.0-r5
o:gcc
L:GPL-3.0-or-later WITH GCC-exception-3.1
DB
    printf 'MIT licence text\n' > "$root/licences/MIT.txt"
    printf 'GPL2 text\n' > "$root/licences/GPL-2.0-only.txt"
    printf 'GPL3 text\n' > "$root/licences/GPL-3.0-or-later.txt"
    printf 'exception text\n' > "$root/licences/GCC-exception-3.1.txt"
    echo "$root"
}

dpkg_happy_path() {
    root="$(new_root happy)"
    install_dpkg_shim "$root"
    add_dpkg_package "$root" bash 5.2-1 bash "$bash_copyright" 5.2-1
    add_dpkg_package "$root" libc6 2.40-1 glibc "$glibc_copyright" 2.40-1
    add_dpkg_package "$root" libc-bin 2.40-1 glibc "$glibc_copyright" 2.40-1
    add_dpkg_package "$root" tzdata 1:2025b-1 tzdata 'tz copyright' 1:2025b-1
    out="$root/out/OS-PACKAGES.md"
    run_dpkg "$root" &&
        contains "$out" '| bash | 5.2-1 | bash | 5.2-1 |' &&
        contains "$out" '| libc-bin | 2.40-1 | glibc | 2.40-1 |' &&
        contains "$out" '| tzdata | 1:2025b-1 | tzdata | 1:2025b-1 |' &&
        contains "$out" 'Written offer for source code. Some of the packages listed above are licensed under the GNU GPL or LGPL.' &&
        contains "$out" 'Ask by opening an issue at https://github.com/reeve-iot/reeve/issues.' &&
        contains "$out" 'https://launchpad.net/ubuntu/+source/glibc/2.40-1' &&
        contains "$out" 'https://launchpad.net/ubuntu/+source/tzdata/1:2025b-1' &&
        contains "$out" "$glibc_copyright" &&
        contains "$out" 'GPL text' &&
        lacks "$out" 'also published next to this image version'
}

dpkg_debian_links_to_snapshot() {
    root="$(new_root debian)"
    printf 'ID=debian\nPRETTY_NAME="Debian GNU/Linux 13 (trixie)"\n' > "$root/etc/os-release"
    install_dpkg_shim "$root"
    add_dpkg_package "$root" bash 5.2-1 bash "$bash_copyright" 5.2-1
    add_dpkg_package "$root" libattr1 1:2.5.2-3 attr 'attr copyright' 1:2.5.2-3
    out="$root/out/OS-PACKAGES.md"
    run_dpkg "$root" &&
        contains "$out" 'Debian GNU/Linux 13 (trixie)' &&
        contains "$out" 'https://snapshot.debian.org/package/bash/5.2-1/' &&
        contains "$out" 'https://snapshot.debian.org/package/attr/1:2.5.2-3/' &&
        lacks "$out" 'launchpad.net'
}

dpkg_other_distribution_fails() {
    root="$(new_root other)"
    printf 'ID=mint\n' > "$root/etc/os-release"
    install_dpkg_shim "$root"
    add_dpkg_package "$root" bash 5.2-1 bash "$bash_copyright" 5.2-1
    ! run_dpkg "$root" && contains "$root/stderr" mint && [ ! -e "$root/out/OS-PACKAGES.md" ]
}

dpkg_prints_each_copyright_once() {
    root="$(new_root once)"
    install_dpkg_shim "$root"
    add_dpkg_package "$root" libc6 2.40-1 glibc "$glibc_copyright" 2.40-1
    add_dpkg_package "$root" libc-bin 2.40-1 glibc "$glibc_copyright" 2.40-1
    run_dpkg "$root" &&
        [ "$(grep -cF "$glibc_copyright" "$root/out/OS-PACKAGES.md")" = 1 ] &&
        contains "$root/out/OS-PACKAGES.md" 'Applies to: libc-bin, libc6'
}

dpkg_names_the_sources_reference() {
    root="$(new_root reference)"
    install_dpkg_shim "$root"
    add_dpkg_package "$root" bash 5.2-1 bash "$bash_copyright" 5.2-1
    OS_PACKAGES_SOURCES_REFERENCE=registry.example/product/image-sources:1.2.3 run_dpkg "$root" &&
        contains "$root/out/OS-PACKAGES.md" 'also published next to this image version as registry.example/product/image-sources:1.2.3;'
}

dpkg_missing_copyright_fails() {
    root="$(new_root nocopyright)"
    install_dpkg_shim "$root"
    add_dpkg_package "$root" bash 5.2-1 bash "$bash_copyright" 5.2-1
    add_dpkg_package "$root" ghost 1.0 ghost 'x' 1.0
    rm "$root/usr/share/doc/ghost/copyright"
    ! run_dpkg "$root" && contains "$root/stderr" ghost && [ ! -e "$root/out/OS-PACKAGES.md" ]
}

dpkg_no_packages_fails() {
    root="$(new_root empty)"
    install_dpkg_shim "$root"
    ! run_dpkg "$root" && contains "$root/stderr" 'nothing to document'
}

dpkg_fence_outgrows_the_text() {
    root="$(new_root fence)"
    install_dpkg_shim "$root"
    add_dpkg_package "$root" tilde 1.0 tilde '~~~~~~~~~~' 1.0
    run_dpkg "$root" && contains "$root/out/OS-PACKAGES.md" '~~~~~~~~~~~text'
}

unknown_manager_fails() {
    root="$(new_root unknown)"
    mkdir -p "$root/bin"
    for tool in sh dirname mktemp rm; do
        ln -s "$(command -v $tool)" "$root/bin/$tool"
    done
    OS_PACKAGES_ROOT="$root" PATH="$root/bin" "$(command -v sh)" "$script" "$root/out.md" > /dev/null 2> "$root/stderr"
    [ $? -ne 0 ] && contains "$root/stderr" 'neither dpkg nor apk'
}

apk_happy_path() {
    root="$(new_apk_root happy)"
    mkdir -p "$root/package-notices/musl"
    printf 'Copyright musl authors\n' > "$root/package-notices/musl/COPYRIGHT"
    out="$root/out/OS-PACKAGES.md"
    run_apk "$root" &&
        contains "$out" '| busybox | 1.37.0-r2 | busybox | 1.37.0-r2 | GPL-2.0-only |' &&
        contains "$out" '| libatomic | 15.2.0-r5 | gcc | 15.2.0-r5 | GPL-3.0-or-later WITH GCC-exception-3.1 |' &&
        contains "$out" 'Written offer for source code.' &&
        contains "$out" 'https://gitlab.alpinelinux.org/alpine/aports/-/tree/3.24-stable` (the aport of a package is under `main/<origin>` or `community/<origin>` there' &&
        contains "$out" 'https://distfiles.alpinelinux.org/distfiles/v3.24/' &&
        lacks "$out" 'dl-cdn.alpinelinux.org' &&
        contains "$out" 'GCC-exception-3.1' &&
        contains "$out" 'exception text' &&
        contains "$out" 'Copyright musl authors'
}

apk_licence_operators_are_not_licences() {
    root="$(new_apk_root operators)"
    printf '\nP:dual\nV:1-r0\no:dual\nL:MIT or (GPL-2.0-only and GPL-3.0-or-later with GCC-exception-3.1)\n' >> "$root/lib/apk/db/installed"
    run_apk "$root" &&
        contains "$root/out/OS-PACKAGES.md" '#### GPL-2.0-only' &&
        lacks "$root/out/OS-PACKAGES.md" '#### or' &&
        lacks "$root/out/OS-PACKAGES.md" '#### and' &&
        lacks "$root/out/OS-PACKAGES.md" '#### with' &&
        lacks "$root/out/OS-PACKAGES.md" '#### (GPL'
}

apk_missing_licence_text_fails() {
    root="$(new_apk_root nolicence)"
    rm "$root/licences/GCC-exception-3.1.txt"
    ! run_apk "$root" && contains "$root/stderr" GCC-exception-3.1 && [ ! -e "$root/out/OS-PACKAGES.md" ]
}

apk_stale_package_directory_fails() {
    root="$(new_apk_root stale)"
    mkdir -p "$root/package-notices/removed-package"
    printf 'x\n' > "$root/package-notices/removed-package/NOTICE"
    ! run_apk "$root" && contains "$root/stderr" removed-package
}

check dpkg_happy_path
check dpkg_debian_links_to_snapshot
check dpkg_other_distribution_fails
check dpkg_prints_each_copyright_once
check dpkg_names_the_sources_reference
check dpkg_missing_copyright_fails
check dpkg_no_packages_fails
check dpkg_fence_outgrows_the_text
check unknown_manager_fails
check apk_happy_path
check apk_licence_operators_are_not_licences
check apk_missing_licence_text_fails
check apk_stale_package_directory_fails

echo "$((cases - failures))/$cases passed"
[ "$failures" -eq 0 ]
