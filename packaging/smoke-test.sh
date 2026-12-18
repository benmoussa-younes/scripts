#!/usr/bin/env bash
# SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
# SPDX-License-Identifier: GPL-3.0-or-later
# packaging/smoke-test.sh — "smoke test" install test of the scripts package.
#
# Requires NEITHER sudo NOR root NOR chroot: it EXTRACTS the .deb (dpkg-deb -x) into an
# isolated directory and checks the contents of the extracted binary.
#
# Checks:
#   1. the .deb exists and is readable;
#   2. extraction into a temporary directory;
#   3. usr/bin/scripts --version prints the full package version "scripts <version>"
#      (a trailing +… or _… suffix is accepted);
#   4. usr/bin/scripts describe --format json produces valid JSON;
#   5. ldd of the extracted binary lists only libm / libc / ld-linux;
#   6. dpkg-deb --info and --contents show a well-formed package, without a Conflicts field;
#   7. lintian is run if available (warning only if it is absent).
set -euo pipefail

# --- Constants -------------------------------------------------------------
PACKAGE="scripts"
ARCHITECTURE="amd64"

REPOSITORY_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
PACKAGING_DIRECTORY="${REPOSITORY_ROOT}/packaging"
# We take the newest .deb produced by build-deb.sh (its name carries the version).
DEB="$(ls -t "${PACKAGING_DIRECTORY}"/${PACKAGE}_*_${ARCHITECTURE}.deb 2>/dev/null | head -1)"
if [ -z "${DEB}" ]; then
    printf 'ERROR: no %s_*_%s.deb package in %s\n(run packaging/build-deb.sh first)\n' \
        "${PACKAGE}" "${ARCHITECTURE}" "${PACKAGING_DIRECTORY}" >&2
    exit 1
fi
# Full version read from the .deb name; used to check the Version: field and --version.
VERSION="$(basename "${DEB}" | sed -E "s/^${PACKAGE}_(.+)_${ARCHITECTURE}\\.deb$/\\1/")"

TEMP_BASE="${TMPDIR:-/tmp}"
TEST_DIRECTORY="${TEMP_BASE}/scripts-deb-smoke.$$"
EXTRACTED_ROOT="${TEST_DIRECTORY}/root"

# --- Utilities --------------------------------------------------------------
ok()    { printf '  [OK]   %s\n' "$*"; }
fail() { printf '  [FAIL] %s\n' "$*" >&2; FAILURES=$((FAILURES + 1)); }
info()  { printf '[smoke-test] %s\n' "$*"; }

FAILURES=0

cleanup() { rm -rf "${TEST_DIRECTORY}"; }
trap cleanup EXIT

# --- Preflight checks -------------------------------------------------------
command -v dpkg-deb >/dev/null 2>&1 || { printf 'ERROR: "dpkg-deb" not found.\n' >&2; exit 1; }
[ -f "${DEB}" ] || { printf 'ERROR: package missing: %s\n(run packaging/build-deb.sh first)\n' "${DEB}" >&2; exit 1; }

info "package: ${DEB}"

# --- 6a. dpkg-deb --info / --contents ---------------------------------------
info "inspecting the package (dpkg-deb --info / --contents)…"
printf '%s\n' '--- dpkg-deb --info ---'
dpkg-deb --info "${DEB}"
printf '%s\n' '--- dpkg-deb --contents ---'
dpkg-deb --contents "${DEB}"

# A missing field or a broken header would make --info fail; we also check the
# required fields (one -f call per field, output without a prefix).
field() { dpkg-deb -f "${DEB}" "$1"; }
package_value="$(field Package)"
version_value="$(field Version)"
arch_value="$(field Architecture)"
depends_value="$(field Depends)"
conflicts_value="$(field Conflicts)"
printf 'fields: Package=%s Version=%s Architecture=%s Depends=[%s] Conflicts=[%s]\n' \
    "${package_value}" "${version_value}" "${arch_value}" "${depends_value}" "${conflicts_value}"
[ "${package_value}" = "${PACKAGE}" ]       || fail "unexpected Package field: \"${package_value}\""
[ "${version_value}" = "${VERSION}" ]      || fail "unexpected Version field: \"${version_value}\""
[ "${arch_value}" = "${ARCHITECTURE}" ]    || fail "unexpected Architecture field: \"${arch_value}\""
case "${depends_value}" in
    *"libc6"*) : ;;
    *) fail "Depends field does not contain libc6: \"${depends_value}\"" ;;
esac
# The package declares no Conflicts field.
if [ -n "${conflicts_value}" ]; then
    fail "unexpected Conflicts field (the package must no longer conflict): \"${conflicts_value}\""
fi
ok "dpkg-deb --info / --contents read the package without error"

# --- 2. Extraction ----------------------------------------------------------
info "extracting the package into an isolated environment…"
mkdir -p "${EXTRACTED_ROOT}"
dpkg-deb -x "${DEB}" "${EXTRACTED_ROOT}"
BINARY="${EXTRACTED_ROOT}/usr/bin/scripts"
[ -f "${BINARY}" ] || { fail "usr/bin/scripts missing after extraction"; printf 'Result: FAIL\n' >&2; exit 1; }
[ -x "${BINARY}" ] || fail "usr/bin/scripts is not executable"
ok "usr/bin/scripts extracted and executable"

# --- 3. --version -----------------------------------------------------------
# The binary reports the FULL version computed from git (e.g.
# `scripts X.Y.Z+N.<hash>` or `scripts X.Y.Z+build.<hash>`); build-deb.sh uses that
# same full version in the `.deb` name and the `Version:` field, and VERSION
# above is read from that name. The check therefore requires the `--version`
# output to equal `scripts <full version>` or to extend that prefix with a `+…` or
# `_…` suffix.
version_output="$("${BINARY}" --version 2>&1 || true)"
version_prefix="scripts ${VERSION}"
case "${version_output}" in
    "${version_prefix}"|"${version_prefix}"+*|"${version_prefix}"_*)
        ok "\"scripts --version\" => \"${version_output}\" (prefix \"${version_prefix}\" conforms)"
        ;;
    *)
        fail "\"scripts --version\" => \"${version_output}\" (expected the prefix \"${version_prefix}\")"
        ;;
esac

# --- 4. describe --format json ---------------------------------------------
json_output="$("${BINARY}" describe --format json 2>/dev/null || true)"
first_character="${json_output:0:1}"
if [ -n "${json_output}" ] && [ "${first_character}" = "{" ]; then
    if command -v python3 >/dev/null 2>&1; then
        if printf '%s' "${json_output}" | python3 -c 'import sys,json; json.loads(sys.stdin.read())' 2>/dev/null; then
            ok "\"scripts describe --format json\" produces valid JSON (${#json_output} bytes)"
        else
            fail "\"scripts describe --format json\": invalid JSON"
        fi
    else
        ok "\"scripts describe --format json\" starts with \"{\" (python3 absent: JSON validation not performed)"
    fi
else
    fail "\"scripts describe --format json\" does not produce a JSON object"
fi

# --- 5. ldd ----------------------------------------------------------------
if command -v ldd >/dev/null 2>&1; then
    info "dynamic dependencies of the extracted binary (ldd)…"
    ldd_output="$(ldd "${BINARY}" 2>&1 || true)"
    printf '%s\n' "${ldd_output}"
    unexpected=0
    while IFS= read -r line; do
        [ -z "${line}" ] && continue
        case "${line}" in
            *linux-vdso.so*|*libm.so*|*libc.so*|*ld-linux*|*libgcc_s*|*libpthread*|*libdl*|*librt*|*libstdc++*)
                : ;;
            *ldd:*|*"not a dynamic executable"*)
                : ;;
            *) unexpected=1; fail "unexpected dependency: ${line}" ;;
        esac
    done <<< "${ldd_output}"
    [ "${unexpected}" -eq 0 ] && ok "ldd: only base system libraries (libm/libc/ld-linux)"
else
    info "ldd unavailable: dependency check skipped"
fi

# --- 7. lintian -------------------------------------------------------------
if command -v lintian >/dev/null 2>&1; then
    info "lintian…"
    lintian_output="$(lintian --tag-display-limit 0 "${DEB}" 2>&1 || true)"
    printf '%s\n' "${lintian_output}"
    if printf '%s\n' "${lintian_output}" | grep -q '^E:'; then
        fail "lintian emitted at least one error (\"E:\" line above)"
    elif printf '%s\n' "${lintian_output}" | grep -q 'synopsis-too-long'; then
        fail "lintian: the Debian synopsis is too long (keep it under 80 characters)"
    elif printf '%s\n' "${lintian_output}" | grep -q '^W:'; then
        ok "lintian: no errors (non-blocking \"W:\" warnings above)"
    else
        ok "lintian: no remarks"
    fi
else
    info "lintian unavailable: static package analysis skipped"
fi

# --- Summary -----------------------------------------------------------------
printf '\n'
if [ "${FAILURES}" -eq 0 ]; then
    printf 'Result: SUCCESS (%s)\n' "$(basename "${DEB}")"
    exit 0
else
    printf 'Result: FAIL — %d check(s) failed\n' "${FAILURES}" >&2
    exit 1
fi
