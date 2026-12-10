#!/usr/bin/env bash
# SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@pm.me>
# SPDX-License-Identifier: GPL-3.0-or-later
set -euo pipefail

repository_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
archive="${1:-}"
if [ -z "${archive}" ]; then
    archive="$(find "${repository_root}/packaging" -maxdepth 1 -name 'scripts_*_src.tar.gz' -printf '%T@ %p\n' 2>/dev/null | sort -nr | head -1 | cut -d' ' -f2-)"
fi
if [ -z "${archive}" ] || [ ! -f "${archive}" ]; then
    printf 'verify-source-build: no source archive found\n' >&2
    exit 1
fi

version="$(basename "${archive}" | sed -E 's/^scripts_(.+)_src\.tar\.gz$/\1/')"
work="$(mktemp -d "${TMPDIR:-/tmp}/scripts-source-build.XXXXXX")"
trap 'rm -rf "${work}"' EXIT
tar -xzf "${archive}" -C "${work}" --strip-components=1
if [ ! -d "${work}/build-dependencies/core" ]; then
    printf 'verify-source-build: the archive has no build-dependencies/core\n' >&2
    exit 1
fi

(
    cd "${work}"
    dotnet publish src/Scripts.App/Scripts.App.csproj -c Release -r linux-x64 -m:1
)

reported="$("${work}/src/Scripts.App/bin/Release/net10.0/linux-x64/publish/scripts" --version)"
if [ "${reported}" != "scripts ${version}" ]; then
    printf 'verify-source-build: the binary reports « %s », expected « scripts %s »\n' "${reported}" "${version}" >&2
    exit 1
fi
printf 'verify-source-build: %s\n' "${reported}"
