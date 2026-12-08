#!/usr/bin/env bash
# Complete orchestration of the scripts checks.
#
# Usage: check-all.sh [--no-build]
#   --no-build : skip the redundant `dotnet build`; the AOT publishes still compile.
#
# Runs, IN ORDER, every proof mechanism of the repository, stops at the first
# failure and prints a PASS/FAIL summary per step:
#   1. build                dotnet build Scripts.slnx -c Release
#   2. AOT app              dotnet publish src/Scripts.App -r linux-x64
#   3. script helpers       scripts run tools/scripts/binaries/test-scripts.scs and test-release.scs
#   4. packaging metadata   scripts run tools/scripts/binaries/check-packaging.scs
#   5. shell scripts        shellcheck -S warning on packaging/ and tools/scripts/binaries/
#   6. AOT tests            publish + run the six Native AOT xUnit executables
#   7. licences             reuse lint on the tree
#
# Tests only run as Native AOT executables: there is no `dotnet test` step and
# no VSTest host. The step count is asserted below: a silently skipped corpus
# (or a step that disappeared from the script) fails the gate instead of
# shrinking it.
#
set -u
export LC_ALL=C
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1

do_build=1
for argument in "$@"; do
  case "$argument" in
    --no-build) do_build=0 ;;
    *)
      echo "usage: check-all.sh [--no-build]" >&2
      exit 2
      ;;
  esac
done

# Seven steps with the build, six without it (the AOT app publish always runs).
expected_steps=7
if [ "$do_build" -eq 0 ]; then
  expected_steps=6
fi

script_directory="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
repository_root="$(cd "$script_directory/../../.." && pwd)"
cd "$repository_root" || exit 1

# The build references the pinned Core checkout, which is not tracked. Verify it
# before the build so a missing dependency names the clone command instead of a
# wall of MSBuild errors. `core-dependency.scs` performs the same check and can
# clone on demand with an installed scripts binary.
core_version="$(tr -d '[:space:]' < CORE_VERSION 2>/dev/null || true)"
core_commit="$(tr -d '[:space:]' < CORE_COMMIT 2>/dev/null || true)"
core_directory="build-dependencies/core"
if [ -z "$core_version" ] || [ -z "$core_commit" ]; then
  echo "error: CORE_VERSION and CORE_COMMIT are required" >&2
  echo "check-all : FAIL (missing core pin)"
  exit 1
fi
if [ ! -d "$core_directory/.git" ]; then
  echo "error: missing $core_directory; run: git clone --branch $core_version --depth 1 https://github.com/benmoussa-younes/core.git $core_directory" >&2
  echo "check-all : FAIL (missing core checkout)"
  exit 1
fi
core_tag="$(git -C "$core_directory" describe --tags --exact-match 2>/dev/null || true)"
core_head="$(git -C "$core_directory" rev-parse HEAD 2>/dev/null || true)"
if [ "$core_tag" != "$core_version" ] || [ "$core_head" != "$core_commit" ]; then
  echo "error: core checkout is $core_tag at $core_head, pinned $core_version at $core_commit" >&2
  echo "check-all : FAIL (core pin mismatch)"
  exit 1
fi

# Two .NET gates must not race: the build, the AOT publishes and the Native AOT
# suites share bin/obj and the machine's descriptors. flock holds the lock as a
# separate parent and --close keeps the descriptor out of the gate's children,
# so a dotnet node-reuse server cannot inherit the lock and outlive the run.
# `gate` calls this script, so it inherits the same lock.
gate_lock_directory="${SCRIPTS_GATE_LOCK_DIRECTORY:-${TMPDIR:-/tmp}/scripts-gate}"
if ! mkdir -p "$gate_lock_directory" 2>/dev/null; then
  gate_lock_directory="${TMPDIR:-/tmp}"
fi
gate_lock_file="${SCRIPTS_GATE_LOCK:-${gate_lock_directory}/scripts-gate.lock}"
if command -v flock >/dev/null 2>&1; then
  if [ "${SCRIPTS_GATE_LOCKED:-}" != "1" ]; then
    export SCRIPTS_GATE_LOCKED=1
    while true; do
      flock --close -n -E 42 "$gate_lock_file" "$0" "$@"
      status=$?
      if [ "$status" -ne 42 ]; then
        exit "$status"
      fi
      echo "gate: another .NET gate holds ${gate_lock_file}; waiting..." >&2
      sleep 1
    done
  fi
else
  echo "gate: flock not found; two .NET gates may race" >&2
fi

# The product binary the tests exercise: the Native AOT deliverable, never the
# JIT apphost under bin/Release/net10.0/.
scripts_binary="$repository_root/src/Scripts.App/bin/Release/net10.0/linux-x64/publish/scripts"
# Results per step (for the final summary).
step_names=()
step_results=()

run_step() {
  local name="$1"
  shift
  step_names+=("$name")
  echo
  echo "==================================================================="
  echo "== $name"
  echo "==================================================================="
  if "$@"; then
    step_results+=("PASS")
    echo "--- $name : PASS"
    return 0
  else
    local status=$?
    step_results+=("FAIL")
    echo "--- $name : FAIL (code $status)"
    return "$status"
  fi
}

print_summary() {
  echo
  echo "==================================================================="
  echo "== tools/scripts/binaries/check-all.sh summary"
  echo "==================================================================="
  local index
  for index in "${!step_names[@]}"; do
    printf '%-6s %s\n' "${step_results[$index]}" "${step_names[$index]}"
  done
}

fail_fast() {
  print_summary
  echo
  echo "check-all : FAIL (stopped at step « $1 »)"
  exit 1
}

# Every test project is part of the gate: a missing project is a failure, never
# a silent skip.
for required_runner in \
  tests/Scripts.Syntax.Tests/Scripts.Syntax.Tests.csproj \
  tests/Scripts.Checker.Tests/Scripts.Checker.Tests.csproj \
  tests/Scripts.Cli.Tests/Scripts.Cli.Tests.csproj \
  tests/Scripts.EndToEnd.Tests/Scripts.EndToEnd.Tests.csproj \
  tests/Scripts.Runtime.Tests/Scripts.Runtime.Tests.csproj \
  tests/Scripts.Corpus.Tests/Scripts.Corpus.Tests.csproj; do
  if [ ! -f "$required_runner" ]; then
    echo "error: missing test project: $required_runner" >&2
    echo "check-all : FAIL (missing $required_runner)"
    exit 1
  fi
done

# 1. Build.
if [ "$do_build" -eq 1 ]; then
  run_step "build (dotnet build Scripts.slnx -c Release)" \
    dotnet build Scripts.slnx -c Release || fail_fast "build"
fi

# 2. Native AOT app: the binary every test exercises.
run_step "AOT app (dotnet publish src/Scripts.App -r linux-x64)" \
  dotnet publish src/Scripts.App/Scripts.App.csproj -c Release -r linux-x64 -m:1 \
  || fail_fast "AOT app"

if [ ! -x "$scripts_binary" ]; then
  step_names+=("AOT app binary present")
  step_results+=("FAIL")
  echo "error: AOT binary not found: $scripts_binary" >&2
  fail_fast "AOT app binary present"
fi

# The AOT binary must carry the version of the tree it was built from.
expected_version="$(sh tools/scripts/binaries/version.sh)"
actual_version="$("$scripts_binary" --version | sed 's/^scripts //')"
if [ "$actual_version" != "$expected_version" ]; then
  step_names+=("AOT binary version matches the tree")
  step_results+=("FAIL")
  echo "error: AOT binary version $actual_version, tree version $expected_version" >&2
  fail_fast "AOT binary version matches the tree"
fi

# 3. Script helpers: the version helpers (computed from git, 0.1.0 fallback)
#    and the release tool (preflight and next, against throwaway repositories).
run_script_helpers() {
  "$scripts_binary" run tools/scripts/binaries/core-dependency.scs || return 1
  "$scripts_binary" run tools/scripts/binaries/test-scripts.scs || return 1
  "$scripts_binary" run tools/scripts/binaries/test-release.scs || return 1
  "$scripts_binary" run tools/sbom.scs --check || return 1
}
run_step "script helpers (version fallback, release tool)" \
  run_script_helpers || fail_fast "script helpers"

# 4. Packaging metadata: the version named by the Debian files, CHANGELOG and
#    README is one value (and the tag, when HEAD is tagged).
run_step "packaging metadata (Debian, CHANGELOG, README)" \
  "$scripts_binary" run tools/scripts/binaries/check-packaging.scs || fail_fast "packaging metadata"

# 5. Shell scripts: shellcheck on the repository's own tooling. The .sh files
#    under tests/Corpus are language fixtures, not shipped programs, and the
#    .scs files are not shell scripts; both stay out of the scan.
run_shellcheck() {
  local files=(
    packaging/build-deb.sh
    packaging/build-tarballs.sh
    packaging/smoke-test.sh
    packaging/verify-release.sh
    tools/scripts/binaries/aot-tests.sh
    tools/scripts/binaries/check-all.sh
    tools/scripts/binaries/gate
    tools/scripts/binaries/gate-static
    tools/scripts/binaries/version.sh
  )
  shellcheck -S warning "${files[@]}"
}
run_step "shell scripts (shellcheck)" run_shellcheck || fail_fast "shell scripts"

# 6. AOT tests: each xUnit project is published as a Native AOT executable and
#    run directly by aot-tests.sh (E2E and corpus receive the AOT app binary).
run_step "AOT tests (xUnit Native AOT)" \
  bash tools/scripts/binaries/aot-tests.sh --all || fail_fast "AOT tests"

# 7. Licences: `reuse lint` on the tracked tree.
run_licences() {
  local work list status
  work="$(mktemp -d)" || return 1
  list="$(mktemp)" || { rm -rf "$work"; return 1; }
  if ! git ls-files -z --cached --others --exclude-standard > "$list"; then
    rm -rf "$work" "$list"
    return 1
  fi
  while IFS= read -r -d '' file; do
    # A staged deletion (the owner has not committed yet) is not a file to lint.
    if [ ! -e "$file" ] && [ ! -L "$file" ]; then
      continue
    fi
    mkdir -p "$work/$(dirname "$file")" || { rm -rf "$work" "$list"; return 1; }
    cp -a -- "$file" "$work/$file" || { rm -rf "$work" "$list"; return 1; }
  done < "$list"
  rm -f "$list"
  ( cd "$work" && reuse lint )
  status=$?
  rm -rf "$work"
  return "$status"
}
run_step "licences (reuse lint)" run_licences || fail_fast "licences"

if [ "${#step_names[@]}" -ne "$expected_steps" ]; then
  print_summary
  echo
  echo "check-all : FAIL (expected $expected_steps steps, ran ${#step_names[@]})" >&2
  exit 1
fi

print_summary
echo
echo "check-all : PASS (${#step_names[@]}/$expected_steps steps)"
exit 0
