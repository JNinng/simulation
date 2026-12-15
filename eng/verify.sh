#!/usr/bin/env bash
set -euo pipefail

script_dir="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
repo_root="$(cd -- "${script_dir}/.." && pwd)"

workspace="${1:-${repo_root}/Gsr.sln}"

if [[ ! -e "${workspace}" ]]; then
  printf '[verify] workspace not found: %s\n' "${workspace}" >&2
  exit 2
fi

case "${workspace}" in
  /*) ;;
  [A-Za-z]:/*|[A-Za-z]:\\*) ;;
  *) workspace="${PWD}/${workspace}" ;;
esac

if command -v cygpath >/dev/null 2>&1; then
  workspace="$(cygpath -w -- "${workspace}")"
fi

if ! command -v dotnet >/dev/null 2>&1; then
  printf '[verify] dotnet SDK not found on PATH\n' >&2
  exit 127
fi

run_step() {
  local name="$1"
  shift
  printf '\n[verify] %s\n' "${name}"
  local status=0
  "$@" || status=$?
  if (( status != 0 )); then
    printf '[verify] FAILED: %s (exit %d)\n' "${name}" "${status}" >&2
    exit "${status}"
  fi
}

cd -- "${repo_root}"

run_step "restore" dotnet restore "${workspace}"
run_step "build" dotnet build "${workspace}" -c Release --no-restore
run_step "test" dotnet test "${workspace}" -c Release --no-build --logger "trx;LogFileName=test-results.trx"
run_step "format" dotnet format "${workspace}" --verify-no-changes

printf '\n[verify] all checks passed\n'
