# MoonVeil 2.x decompiler (downloaded at build time)

Source: https://github.com/prostone4/Moonveil-2.x-Deobfuscator
Release: v1.0.0 (linux64 tarball, SHA-256
54fdb5f666ad2c530cc3a37663cbd511d1163f92f4e6671d3004937cb5661fe8)

The binary is not vendored in this repository. The Docker image downloads
the pinned release tarball, verifies its SHA-256, and places the `moonveil`
binary at `/app/moonveil2x/moonveil` (set via `BGDEOBF_MOONVEIL_2X_BIN`).
`src/moonveil.rs` invokes it only for the explicit `!uwu moonveil` command.

Local build: place the release binary beside `bgdeobf.exe` in a `moonveil2x/`
folder, or set `BGDEOBF_MOONVEIL_2X_BIN` to its path. `luau` must be on
`PATH` (the bundled `lua_bin/` is used automatically).
