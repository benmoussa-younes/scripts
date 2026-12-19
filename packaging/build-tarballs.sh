#!/usr/bin/env bash
# SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
# SPDX-License-Identifier: GPL-3.0-or-later
set -euo pipefail

script_directory="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
repository="$(cd "${script_directory}/.." && pwd)"
project_root="${repository}"

command -v git     >/dev/null 2>&1 || { echo "[tarballs] git was not found in PATH" >&2; exit 2; }
command -v python3 >/dev/null 2>&1 || { echo "[tarballs] python3 was not found in PATH (archive normalization)" >&2; exit 2; }

version_full="$(sh "${repository}/tools/scripts/binaries/version.sh")"
version="$(printf '%s' "${version_full}" | sed 's/[+_].*$//')"
[ -n "${version}" ] || version="0.1.0"
release_version="${version_full}"
[ -n "${release_version}" ] || release_version="${version}"

binary="${repository}/src/Scripts.App/bin/Release/net10.0/linux-x64/publish/scripts"
binary_archive="scripts_${release_version}_linux-x64.tar.gz"
source_archive="scripts_${release_version}_src.tar.gz"
source_prefix="scripts-${release_version}"
checksums="tarballs.sha256"
stamp="${SOURCE_DATE_EPOCH:-1700000000}"

if [ "${1:-}" != "--skip-deb" ] && [ ! -x "${binary}" ]; then
    echo "[tarballs] publishing the AOT binary (build-deb.sh)"
    bash "${script_directory}/build-deb.sh"
fi
[ -x "${binary}" ] || {
    echo "[tarballs] binary not found: ${binary}" >&2
    exit 2
}

reported_version="$("${binary}" --version 2>&1 || true)"
if [ "${reported_version}" != "scripts ${release_version}" ]; then
    echo "[tarballs] the binary reports « ${reported_version} », expected « scripts ${release_version} »: rebuild it (build-deb.sh) before archiving" >&2
    exit 5
fi

packaging_relative="${script_directory#"${project_root}/"}"
if [ -n "$(git -C "${project_root}" status --porcelain --untracked-files=all -- . ":!${packaging_relative}/SHA256SUMS" ":!${packaging_relative}/tarballs.sha256" ":!${packaging_relative}/build-tarballs.sh")" ]; then
    echo "[tarballs] refusing to archive a dirty tree: commit first (the source must match the binary)" >&2
    git -C "${project_root}" status --short --untracked-files=all -- . ":!${packaging_relative}/SHA256SUMS" ":!${packaging_relative}/tarballs.sha256" ":!${packaging_relative}/build-tarballs.sh" >&2
    exit 3
fi


work="$(mktemp -d "${TMPDIR:-/tmp}/scripts-tarballs.XXXXXX")"
trap 'rm -rf "${work}"' EXIT

staging="${work}/${source_prefix}"
mkdir -p "${staging}/licences"
cp "${binary}" "${staging}/scripts"
chmod 755 "${staging}/scripts"
cp "${project_root}/LICENSES/LGPL-3.0-or-later.txt" "${staging}/licences/LICENSE.LGPL3"
for document in LICENSE LICENSE.DOTNET THIRD-PARTY THIRD-PARTY-DOTNET.txt THIRD-PARTY-ISCSODIUM.txt LICENSES/ISC.txt LICENSES/CC-BY-SA-4.0.txt; do
    [ -f "${project_root}/${document}" ] && cp "${project_root}/${document}" "${staging}/licences/$(basename "${document}")"
done
printf '%s %s\n%s\n' "$(cat "${project_root}/CORE_VERSION")" "$(cat "${project_root}/CORE_COMMIT")" \
    "https://github.com/benmoussa-younes/core.git" >"${staging}/CORE-COMMIT.txt"
cat >"${staging}/INSTALL.txt" <<EOF
scripts ${release_version} — Scripts (single native binary, no .NET runtime)

  install -m 755 scripts /usr/local/bin/scripts
  scripts --version

Requires Linux x86-64-v3 (AVX2), glibc >= 2.34, libsodium23 or libsodium26, OpenSSL
(libssl3/libssl3t64), and util-linux unshare for policy child launches; the
binary links against libc and libm and loads libsodium and libcrypto at run time.
Licences: GPL-3.0-or-later (scripts), LGPL-3.0-or-later (the pinned Core library),
MIT (.NET 10 runtime components; see LICENSE.DOTNET and THIRD-PARTY-DOTNET.txt),
ISC (libsodium; see LICENSES/ISC.txt and THIRD-PARTY-ISCSODIUM.txt).
The complete corresponding source is in scripts_${release_version}_src.tar.gz.
EOF
tar --sort=name --owner=0 --group=0 --numeric-owner --mtime="@${stamp}" \
    -C "${work}" -czf "${script_directory}/${binary_archive}" "${source_prefix}"

git -C "${project_root}" archive --format=tar.gz --prefix="${source_prefix}/" HEAD \
    -o "${work}/scripts-src.tar.gz"
core_pin="$(cat "${project_root}/CORE_COMMIT")"
core_head="$(git -C "${project_root}/build-dependencies/core" rev-parse HEAD)"
if [ "${core_head}" != "${core_pin}" ]; then
    echo "[tarballs] Core checkout is ${core_head}, pinned ${core_pin}" >&2
    exit 4
fi
git -C "${project_root}/build-dependencies/core" archive --format=tar.gz \
    --prefix="${source_prefix}/build-dependencies/core/" HEAD -o "${work}/core-src.tar.gz"
python3 - "${work}/scripts-src.tar.gz" "${work}/core-src.tar.gz" "${script_directory}/${source_archive}" \
    "${stamp}" "${source_prefix}" "${release_version}" "$(cat "${project_root}/CORE_VERSION")" "$(cat "${project_root}/CORE_COMMIT")" <<'PYNORMALIZE'
import gzip, io, sys, tarfile
path, core_path, out_path = sys.argv[1], sys.argv[2], sys.argv[3]
stamp = int(sys.argv[4])
source_prefix = sys.argv[5] if len(sys.argv) > 5 else ""
release_version = sys.argv[6] if len(sys.argv) > 6 else ""
core_version = sys.argv[7] if len(sys.argv) > 7 else ""
core_commit = sys.argv[8] if len(sys.argv) > 8 else ""

def read_members(archive):
    with tarfile.open(archive, "r:gz") as source:
        return [(member, source.extractfile(member).read() if member.isfile() else None)
                for member in source.getmembers()]

members = read_members(path) + read_members(core_path)

def add_text(name, text):
    data = text.encode()
    info = tarfile.TarInfo(name)
    info.size = len(data)
    info.mode = 0o644
    info.uid = info.gid = 0
    info.uname = info.gname = "root"
    info.mtime = stamp
    members.append((info, data))

if release_version and source_prefix:
    add_text(f"{source_prefix}/VERSION", release_version + "\n")
if core_version and core_commit:
    add_text(f"{source_prefix}/CORE-COMMIT.txt",
             f"{core_version} {core_commit}\nhttps://github.com/benmoussa-younes/core.git\n")

buffer = io.BytesIO()
with tarfile.open(fileobj=buffer, mode="w", format=tarfile.GNU_FORMAT) as target:
    for member, data in members:
        member.uid = member.gid = 0
        member.uname = member.gname = "root"
        member.mtime = stamp
        if data is not None:
            member.size = len(data)
            target.addfile(member, io.BytesIO(data))
        else:
            target.addfile(member)
with open(out_path, "wb") as raw:
    with gzip.GzipFile(fileobj=raw, mode="wb", mtime=stamp) as compressed:
        compressed.write(buffer.getvalue())
PYNORMALIZE

(
    cd "${script_directory}"
    sha256sum "${binary_archive}" "${source_archive}" >"${checksums}"
)

echo "[tarballs] ${binary_archive} ($(stat -c %s "${script_directory}/${binary_archive}") bytes)"
echo "[tarballs] ${source_archive} ($(stat -c %s "${script_directory}/${source_archive}") bytes)"
echo "[tarballs] ${checksums} written"
