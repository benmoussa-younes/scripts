#!/usr/bin/env bash
# SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
# SPDX-License-Identifier: GPL-3.0-or-later
# packaging/build-deb.sh — builds the Debian package scripts (scripts).
#
# Steps:
#   1. publish the Native AOT binary (dotnet publish -c Release -r linux-x64);
#   2. assemble a package tree (usr/bin/scripts, mode 755);
#   3. generate DEBIAN/control (packaging/debian/control, or built-in fallback);
#   4. normalize timestamps (SOURCE_DATE_EPOCH) for a reproducible build;
#   5. build the .deb with dpkg-deb -Zxz --build --root-owner-group (no dh/debuild);
#   6. write packaging/SHA256SUMS.
#
# No dependency on Debhelper: a package assembled by hand with dpkg-deb is enough.
set -euo pipefail

# --- Constants -------------------------------------------------------------
PACKAGE="scripts"
ARCHITECTURE="amd64"
BINARY="scripts"

# Single project version: computed from git (tools/scripts/binaries/version.sh), the same as
# the one built into the binary (LanguageReference.Version). The Version
# field of DEBIAN/control is rewritten below with this value. A tag build names the
# package X.Y.Z; a clean post-tag build names it X.Y.Z+N.<hash>, the version the
# binary also reports, so a development package never overwrites a release one.
REPOSITORY_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
FULL_VERSION="$(sh "${REPOSITORY_ROOT}/tools/scripts/binaries/version.sh")"
VERSION="$(printf '%s' "${FULL_VERSION}" | sed 's/[+_].*$//')"
[ -n "${VERSION}" ] || VERSION="0.1.0"
# The package carries the full computed version (tag: X.Y.Z, post-tag: X.Y.Z+N.<hash>), the one the
# binary reports, so a development package never overwrites a release one.
DEB_VERSION="${FULL_VERSION:-${VERSION}}"
# Reproducible timestamp: identical for all files and archive headers.
SOURCE_DATE_EPOCH="${SOURCE_DATE_EPOCH:-1700000000}"

PACKAGING_DIRECTORY="${REPOSITORY_ROOT}/packaging"
CONTROL_SOURCE="${PACKAGING_DIRECTORY}/debian/control"

# Temporary working directory (never /tmp directly).
TEMP_BASE="${TMPDIR:-/tmp}"
WORK_DIRECTORY="${TEMP_BASE}/scripts-deb-build.$$"

# Output of the published binary.
PUBLISHED_BINARY="${REPOSITORY_ROOT}/src/Scripts.App/bin/Release/net10.0/linux-x64/publish/${BINARY}"

# Name of the produced .deb (where this script lives, next to SHA256SUMS).
DEB_FINAL="${PACKAGING_DIRECTORY}/${PACKAGE}_${DEB_VERSION}_${ARCHITECTURE}.deb"

# --- Utilities --------------------------------------------------------------
msg()  { printf '%s\n' "$*"; }
info() { printf '[build-deb] %s\n' "$*"; }
warn() { printf '[build-deb] WARNING: %s\n' "$*" >&2; }
die()  { printf '[build-deb] ERROR: %s\n' "$*" >&2; exit 1; }

cleanup() { rm -rf "${WORK_DIRECTORY}"; }
trap cleanup EXIT

# --- Preflight checks -------------------------------------------------------
# A dirty tree is refused: packaging uncommitted work under a released name is exactly how a
# released artefact gets overwritten (checked here, where `die` exists).
# A repository with no commit cannot be clean: `version.sh` falls back to 0.1.0 without a
# describe, so the `_dirty` suffix cannot appear; refuse explicitly.
if ! git -C "${REPOSITORY_ROOT}" rev-parse --verify HEAD >/dev/null 2>&1; then
    die "the repository has no commit: commit the release tree before packaging."
fi
# Untracked source files are compiled by the SDK globs but absent from git: a package
# built with them would not match the tagged source. `--untracked-files=all` also sees
# files inside an untracked directory.
if [ -n "$(git -C "${REPOSITORY_ROOT}" status --porcelain --untracked-files=all)" ]; then
    die "the tree is dirty or has untracked files: commit first, so the package matches the tagged source."
fi
case "${FULL_VERSION}" in
    *_*) die "the tree is dirty (${FULL_VERSION}): commit before packaging, so the package matches the binary." ;;
esac

command -v dotnet    >/dev/null 2>&1 || die "\"dotnet\" was not found in PATH."
command -v dpkg-deb  >/dev/null 2>&1 || die "\"dpkg-deb\" was not found (dpkg package required)."
command -v git       >/dev/null 2>&1 || die "\"git\" was not found in PATH (needed to prove the tree and its version)."

case "${SOURCE_DATE_EPOCH}" in
    ''|*[!0-9]*) die "SOURCE_DATE_EPOCH must be an integer of Unix seconds (received: \"${SOURCE_DATE_EPOCH}\")." ;;
esac

[ -f "${CONTROL_SOURCE}" ] || die "missing metadata: ${CONTROL_SOURCE}"

# The shipped changelog must describe the package that carries it: a package with a different
# top entry misleads `apt changelog` (release audit m6).
CHANGELOG_SOURCE="${PACKAGING_DIRECTORY}/debian/changelog"
if [ -f "${CHANGELOG_SOURCE}" ]; then
    CHANGELOG_VERSION="$(sed -n '1s/^[^(]*(\([^)]*\)).*/\1/p' "${CHANGELOG_SOURCE}")"
    if [ "${CHANGELOG_VERSION}" != "${VERSION}" ]; then
        if [ "${FULL_VERSION}" = "${VERSION}" ]; then
            die "debian/changelog starts at ${CHANGELOG_VERSION}, the tagged tree is ${VERSION}: add the release entry first."
        fi
        die "debian/changelog starts at ${CHANGELOG_VERSION}, the tree is ${FULL_VERSION} (base ${VERSION}): the package is built on its release tag."
    fi
fi

info "version=${DEB_VERSION} (base ${VERSION}) architecture=${ARCHITECTURE} SOURCE_DATE_EPOCH=${SOURCE_DATE_EPOCH}"

# --- 1. Publish the AOT binary ---------------------------------------------
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1
info "publishing the AOT binary (dotnet publish -c Release -r linux-x64)…"
if ! dotnet publish "${REPOSITORY_ROOT}/src/Scripts.App/Scripts.App.csproj" -c Release -r linux-x64; then
    die "the AOT publish failed (Native AOT unavailable or compilation error)."
fi
[ -x "${PUBLISHED_BINARY}" ] || die "the published binary is missing or not executable: ${PUBLISHED_BINARY}"

# --- 2. Assemble the package tree -------------------------------------------
info "assembling the package tree…"
rm -rf "${WORK_DIRECTORY}"
mkdir -p "${WORK_DIRECTORY}/root/usr/bin"
mkdir -p "${WORK_DIRECTORY}/root/DEBIAN"
mkdir -p "${WORK_DIRECTORY}/root/usr/share/doc/${PACKAGE}"

install -m 0755 "${PUBLISHED_BINARY}" "${WORK_DIRECTORY}/root/usr/bin/${BINARY}"

# Debian documents (copyright + compressed changelog).
if [ -f "${PACKAGING_DIRECTORY}/debian/copyright" ]; then
    install -m 0644 "${PACKAGING_DIRECTORY}/debian/copyright" \
        "${WORK_DIRECTORY}/root/usr/share/doc/${PACKAGE}/copyright"
fi
# Licence texts (GPL v3 for scripts, LGPL v3 for the pinned Core library), shipped verbatim,
# plus THIRD-PARTY, LICENSE.DOTNET and THIRD-PARTY-DOTNET, which record the provenance of the Core and runtime components.
install -m 0644 "${REPOSITORY_ROOT}/LICENSES/LGPL-3.0-or-later.txt" \
    "${WORK_DIRECTORY}/root/usr/share/doc/${PACKAGE}/LICENSE.LGPL3"
for document in "${REPOSITORY_ROOT}/LICENSE" "${REPOSITORY_ROOT}/LICENSE.DOTNET" "${REPOSITORY_ROOT}/THIRD-PARTY" "${REPOSITORY_ROOT}/THIRD-PARTY-DOTNET.txt" "${REPOSITORY_ROOT}/THIRD-PARTY-ISCSODIUM.txt" "${REPOSITORY_ROOT}/LICENSES/ISC.txt"; do
    [ -f "${document}" ] || continue
    install -m 0644 "${document}" "${WORK_DIRECTORY}/root/usr/share/doc/${PACKAGE}/$(basename "${document}")"
done
install -m 0644 "${REPOSITORY_ROOT}/LICENSES/CC-BY-SA-4.0.txt" \
    "${WORK_DIRECTORY}/root/usr/share/doc/${PACKAGE}/LICENSE.CC-BY-SA-4.0"
if [ -f "${PACKAGING_DIRECTORY}/debian/changelog" ]; then
    # gzip -n: records neither name nor timestamp in the header (reproducibility).
    gzip -n -9 -c "${PACKAGING_DIRECTORY}/debian/changelog" \
        > "${WORK_DIRECTORY}/root/usr/share/doc/${PACKAGE}/changelog.gz"
    chmod 0644 "${WORK_DIRECTORY}/root/usr/share/doc/${PACKAGE}/changelog.gz"
fi
if [ -f "${PACKAGING_DIRECTORY}/debian/lintian-overrides" ]; then
    install -d "${WORK_DIRECTORY}/root/usr/share/lintian/overrides"
    install -m 0644 "${PACKAGING_DIRECTORY}/debian/lintian-overrides" \
        "${WORK_DIRECTORY}/root/usr/share/lintian/overrides/${PACKAGE}"
fi

if [ -f "${PACKAGING_DIRECTORY}/debian/scripts.1" ]; then
    install -d "${WORK_DIRECTORY}/root/usr/share/man/man1"
    gzip -n -9 -c "${PACKAGING_DIRECTORY}/debian/scripts.1" \
        > "${WORK_DIRECTORY}/root/usr/share/man/man1/scripts.1.gz"
    chmod 0644 "${WORK_DIRECTORY}/root/usr/share/man/man1/scripts.1.gz"
fi

# md5sums: lets `dpkg -V` and `debsums` verify the installed files.
(
    cd "${WORK_DIRECTORY}/root"
    find . -type f ! -path "./DEBIAN/*" -printf '%P\n' | LC_ALL=C sort \
        | xargs -r md5sum > DEBIAN/md5sums
    chmod 0644 DEBIAN/md5sums
)

# --- 3. Generate the DEBIAN/control metadata --------------------------------
info "generating DEBIAN/control…"
# We start from the versioned file; we force the fields versioned by the script
# in case they diverge, then we guarantee a final newline.
{
    awk '
        BEGIN { vu_version=0; vu_arch=0 }
        /^Version:/       { print "Version: " DEB_VERSION;  vu_version=1; next }
        /^Architecture:/  { print "Architecture: " ARCH;    vu_arch=1;    next }
        { print }
        END {
            if (!vu_version) print "Version: " DEB_VERSION
            if (!vu_arch)    print "Architecture: " ARCH
        }
    ' DEB_VERSION="${DEB_VERSION}" ARCH="${ARCHITECTURE}" "${CONTROL_SOURCE}"
} > "${WORK_DIRECTORY}/root/DEBIAN/control"

# Installed-Size = sum of 1 KiB blocks rounded up (like dh_installdeb).
SIZE_KIB="$(du -sk "${WORK_DIRECTORY}/root/usr" | cut -f1)"
{
    awk -v size="${SIZE_KIB}" '
        BEGIN { replaced=0 }
        /^Installed-Size:/ { print "Installed-Size: " size; replaced=1; next }
        { print }
        END { if (!replaced) print "Installed-Size: " size }
    ' "${WORK_DIRECTORY}/root/DEBIAN/control" > "${WORK_DIRECTORY}/control.tmp"
}
mv "${WORK_DIRECTORY}/control.tmp" "${WORK_DIRECTORY}/root/DEBIAN/control"
printf '\n' >> "${WORK_DIRECTORY}/root/DEBIAN/control"

chmod 0755 "${WORK_DIRECTORY}/root/DEBIAN"
chmod 0755 "${WORK_DIRECTORY}/root" "${WORK_DIRECTORY}/root/usr" "${WORK_DIRECTORY}/root/usr/bin"
if [ -d "${WORK_DIRECTORY}/root/usr/share" ]; then
    find "${WORK_DIRECTORY}/root/usr/share" -type d -exec chmod 0755 {} +
fi

# --- 4. Normalize timestamps (reproducible build) ---------------------------
info "normalizing timestamps to @${SOURCE_DATE_EPOCH}…"
find "${WORK_DIRECTORY}/root" -exec touch -h -d "@${SOURCE_DATE_EPOCH}" {} + 2>/dev/null \
    || find "${WORK_DIRECTORY}/root" -exec touch -h -t "$(date -u -d "@${SOURCE_DATE_EPOCH}" +%Y%m%d%H%M.%S)" {} +

# --- 5. Build the .deb ------------------------------------------------------
# xz is pinned: dpkg 1.22 (Ubuntu 24.04) defaults to zstd, which a dpkg older
# than 1.21.18 cannot read, and the default would make the package differ
# between build hosts.
info "building the .deb (dpkg-deb -Zxz --build --root-owner-group)…"
DEB_TEMP="${WORK_DIRECTORY}/${PACKAGE}_${DEB_VERSION}_${ARCHITECTURE}.deb"
dpkg-deb -Zxz --build --root-owner-group "${WORK_DIRECTORY}/root" "${DEB_TEMP}" >/dev/null

# dpkg-deb 1.22.x does not honor SOURCE_DATE_EPOCH for the timestamp of the "ar"
# archive headers (mtime fields of the members debian-binary, control.tar.*,
# data.tar.*): they take the current time, which prevents a bit-for-bit
# identical build. We rewrite these fields to @SOURCE_DATE_EPOCH.
reproducible_ok=0
if command -v python3 >/dev/null 2>&1; then
    if python3 - "${SOURCE_DATE_EPOCH}" "${DEB_TEMP}" <<'PYEOF'
import sys
epoch = int(sys.argv[1])
path = sys.argv[2]
with open(path, "rb") as stream:
    data = bytearray(stream.read())
if data[:8] != b"!<arch>\n":
    sys.exit(3)
offset = 8
n = 0
while offset + 60 <= len(data):
    header = data[offset:offset + 60]
    if header[58:60] != b"\x60\n":
        break
    data[offset + 16:offset + 28] = (str(epoch).ljust(12))[:12].encode("ascii")
    n += 1
    size = int(header[48:58].decode("ascii").strip())
    offset += 60 + size + (size & 1)
with open(path, "wb") as stream:
    stream.write(data)
PYEOF
    then
        reproducible_ok=1
    fi
fi

if [ "${reproducible_ok}" -eq 0 ]; then
    warn "\"ar\" header timestamps not normalized: this .deb is not guaranteed"
    warn "bit-for-bit identical between two builds (dpkg-deb does not honor SOURCE_DATE_EPOCH"
    warn "and \"python3\" is unavailable to rewrite the archive headers)."
    warn "The package is published and the SHA256 below remains valid for THIS file."
fi

# --- 6. Output and checksum -------------------------------------------------
mv "${DEB_TEMP}" "${DEB_FINAL}"

(
    cd "${PACKAGING_DIRECTORY}"
    sha256sum "${PACKAGE}_${DEB_VERSION}_${ARCHITECTURE}.deb" > SHA256SUMS
)

size_bytes="$(stat -c '%s' "${DEB_FINAL}")"
digest="$(cut -d' ' -f1 "${PACKAGING_DIRECTORY}/SHA256SUMS")"

info "package: ${DEB_FINAL}"
info "size: ${size_bytes} bytes"
info "sha256: ${digest}"
if [ "${reproducible_ok}" -eq 1 ]; then
    info "reproducible build: timestamps normalized (SOURCE_DATE_EPOCH=${SOURCE_DATE_EPOCH})"
fi
msg ""
msg "Package built: ${DEB_FINAL}"
