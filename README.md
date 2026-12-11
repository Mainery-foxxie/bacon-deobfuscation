# Bacon Guard deobfuscator

On Windows, extract the ZIP and open PowerShell in the folder containing `bgdeobf.exe`. You don't need Rust or Python to run the bundled tools.

Download the tools and recovered sample files from [release v1](https://github.com/Mainery-foxxie/bacon-deobfuscation/releases/tag/v1).

For native Android builds, see [the Termux setup instructions](docs/TERMUX.md).

```powershell
.\bgdeobf.exe --check
.\bgdeobf.exe .\test\samples\safe_vm.lua -o .\example.deobf.lua
```

`--check` checks the three Luau tools in `lua_bin/`. The project's safe sample decompiles to a script that prints `safe fixture` and `41`, then returns `41`. Replace the input and output paths to use your own file. Run `.\bgdeobf.exe --help` for other options.

## Discord bot

Copy `.env.example` to `.env`, set `DISCORD_TOKEN` in that file, then run `.\bgdeobf-bot.exe`. Keep it beside `bgdeobf.exe`, which the bot uses as its worker. The other bot settings are documented in `.env.example`.

Send `!uwu` with a `.lua` attachment, or use `!uwu <raw-url>`. If a paste returns only a Bacon Guard message, the bot asks for the original file: there is no payload in that response.

For FORGE build `ed4875be66eb`, the CLI and `!uwu` return eleven recovered helper bodies in `.partial.lua` and a `.partial.json` index for all 148 prototypes. Seven callbacks use wrapper arguments for their unknown outer bindings. Stored links connect 423 of the entry function’s 444 records; its Lua behavior is unverified. The loader and application are read as data and never run for this result.

A field such as `{ width = argument2 }` can give the parameter the name `width`. If fields suggest conflicting names, the bot keeps the placeholder. Inferred names don't change the bytecode verification result.

The captured LuoBu image (`a76ace13e1d74925…`) also has a decoder. It reads all 25 functions, including both instruction formats, and preserves the generic-for callback. For an existing local copy of that earlier sample, run:

```powershell
.\bgdeobf.exe .\results\luobu-transformation-night\stage5_forge-vm.lua --no-clean -o .\luobu.recovered.lua
```

This support is limited to that exact image. The bytecode comparator reports 20 exact matches, two reordered matches, one difference in constant placement, and two unresolved function comparisons. The two string helpers and the generic-for callback also passed the recorded offline behavior comparisons. These checks do not establish complete runtime equivalence. See [the recovery notes](results/luobu-transformation-night/NOTES.md). URL retrieval for the newer boot/verify/stream chain still uses `tools/fetch_baconguard.py`; the bot can process the recovered VM as a file attachment.

## Build and test

The December 11 batch adds cached readers, stateful record decoding and the second
packed interpreter. Native-only bodies keep their decoded constants and capture
adapters. HTTP requests use `Delta` by default; custom agents survive redirects.

Process a captured payload without running its application:

```powershell
.\bgdeobf.exe .\payload.lua --no-clean --json -o .\payload.recovered.lua
```

Authenticated paste capture is a separate Node command:
`node tools/fetch_paste.cjs <paste-id> <output-directory>`. The CLI and bot can then
process `stage3.payload.lua`. See [the batch report](docs/reports/sample-batch.md)
for per-sample compilation, comparison differences, and native-body limits.

`src/` contains the Rust code and embedded Lua templates. `test/` contains the integration tests and fixtures. From the folder containing `Cargo.toml`, with the Windows MSVC Rust toolchain:

```powershell
cargo build --release --locked -j 1 --bins --example recover_baconboss
cargo test --locked -j 1 --all-targets -- --test-threads=1
```

## BaconBoss verification

`recover_baconboss.exe` includes `compare-saved` for checking saved compiler output offline. In the recorded sample, 216 of 222 functions matched exactly and two matched after reordering. Four (`177`, `216`, `220`, `221`) remain unverified as whole functions. One region inside `216` matched for 65,536 modeled outcomes; that does not establish a match for the whole function. Protection checks were retained and the application was not run. See [the verification report](test/verification/artifact-verification.json) for the evidence and recorded Rust test results.

## Download verification

Compare `Get-FileHash .\bacon-guard-batch-2026-12-11.zip -Algorithm SHA256` with
`bacon-guard-batch-2026-12-11.zip.sha256` before extracting. The archive also contains
`SHA256SUMS.json` with hashes for every packaged file.

The project uses [Apache-2.0](LICENSE). The Luau tools have a [separate MIT license](lua_bin/LICENSE-luau.txt); Rust dependency notices are in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
