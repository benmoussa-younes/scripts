#!/usr/bin/env bash
# SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@pm.me>
# SPDX-License-Identifier: GPL-3.0-or-later
# script-helpers.sh — run the version and release helper regression scripts.
set -euo pipefail
repository="$(cd "$(dirname "${BASH_SOURCE[0]}")/../../.." && pwd)"
binary="${repository}/src/Scripts.App/bin/Release/net10.0/linux-x64/publish/scripts"
if [ ! -x "${binary}" ]; then
    echo "script-helpers: the AOT binary is missing: ${binary}" >&2
    exit 1
fi
cd "${repository}"
"${binary}" run tools/scripts/binaries/test-scripts.scs
"${binary}" run tools/scripts/binaries/test-release.scs
