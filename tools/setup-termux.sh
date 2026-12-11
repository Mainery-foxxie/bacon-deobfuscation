#!/usr/bin/env bash
set -euo pipefail

if [[ -z "${PREFIX:-}" || "$(uname -o)" != Android || ! -x "$PREFIX/bin/pkg" ]]; then
    printf 'Run this script inside Termux.\n' >&2
    exit 1
fi

repo=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)
cd -- "$repo"
pkg install -y rust clang make pkg-config luau nodejs-lts curl git nano

for tool in luau luau-ast luau-compile; do
    if [[ ! -x "$PREFIX/bin/$tool" ]]; then
        printf 'Missing %s. Update the Termux luau package and try again.\n' "$tool" >&2
        exit 1
    fi
done

cargo build --locked --release -j 1 --bins
install -m 755 target/release/bgdeobf target/release/bgdeobf-bot "$PREFIX/bin/"

bgdeobf --check
smoke=$(mktemp -d)
trap 'rm -f -- "$smoke/recovered.lua"; rmdir -- "$smoke"' EXIT
bgdeobf "$repo/test/samples/safe_vm.lua" --no-clean -o "$smoke/recovered.lua"
if [[ "$(luau "$smoke/recovered.lua")" != $'safe fixture\t41' ]]; then
    printf 'The safe fixture output did not match.\n' >&2
    exit 1
fi
printf 'Installed bgdeobf and bgdeobf-bot in %s/bin. Tool and safe-fixture checks passed.\n' "$PREFIX"
