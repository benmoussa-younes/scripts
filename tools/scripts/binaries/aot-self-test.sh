#!/usr/bin/env bash
# SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@pm.me>
# SPDX-License-Identifier: GPL-3.0-or-later
# aot-self-test.sh — run the published binary on a fixed standard-input script.
set -u
binary="$1"
"${binary}" --version || exit 1
output="$(printf 'io.write_standard_output_line("self-test")\n' | "${binary}" run -)" || exit 1
if [ "${output}" != "self-test" ]; then
    echo "aot-self-test: unexpected output '${output}'" >&2
    exit 1
fi
