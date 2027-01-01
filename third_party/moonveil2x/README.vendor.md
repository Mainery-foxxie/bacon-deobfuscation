# MoonVeil 2.x decompiler (downloaded at build time)

Source: https://github.com/prostone4/Moonveil-2.x-Deobfuscator
Built from pinned commit 0ee79dfe6c655177fcffa5271ac9d97589a5e00c
(the v1.0.0 release content), not the release tarball.

The binary is not vendored in this repository. The Docker image clones the
pinned commit, reduces the worker thread stack in `src/main.rs` from
1 GiB to 256 MiB (the 1 GiB stack mmap fails under container limits), builds
with Cargo, and places the `moonveil` binary at `/app/moonveil2x/moonveil`
(set via `BGDEOBF_MOONVEIL_2X_BIN`).
`src/moonveil.rs` invokes it only for the explicit `!uwu moonveil` command.

Local build: place the release binary beside `bgdeobf.exe` in a `moonveil2x/`
folder, or set `BGDEOBF_MOONVEIL_2X_BIN` to its path. `luau` must be on
`PATH` (the bundled `lua_bin/` is used automatically).
