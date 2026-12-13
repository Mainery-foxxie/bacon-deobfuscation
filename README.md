# Bacon Guard deobfuscator

On Windows, extract the ZIP and open PowerShell in the folder containing `bgdeobf.exe`. You don't need Rust or Python to run the bundled tools.

Download the tools and recovered sample files from [release v1](https://github.com/Mainery-foxxie/bacon-deobfuscation/releases/tag/v1).

The same executable handles files and runs the Discord bot. Keep the bundled
`lua_bin/` folder beside it. For Android, build it in Termux using the commands below.

```powershell
.\bgdeobf.exe --check
.\bgdeobf.exe .\test\samples\safe_vm.lua -o .\example.deobf.lua
```

`--check` checks the three Luau tools in `lua_bin/`. The project's safe sample decompiles to a script that prints `safe fixture` and `41`, then returns `41`. Replace the input and output paths to use your own file. Run `.\bgdeobf.exe --help` for other options.

## Discord bot

Copy `.env.example` to `.env`, set `DISCORD_TOKEN` in that file, then run:

```powershell
.\bgdeobf.exe --bot
```

Start it from the directory containing `.env`. The same executable starts separate
worker processes for deobfuscation. Other settings are in `.env.example`.

Send `!uwu` with a `.lua` attachment, or use `!uwu <raw-url>`. If a paste returns only a Bacon Guard message, the bot asks for the original file: there is no payload in that response.

For FORGE build `ed4875be66eb`, the CLI and `!uwu` return eleven recovered helper bodies in `.partial.lua` and a `.partial.json` index for all 148 prototypes. Seven callbacks use wrapper arguments for their unknown outer bindings. Stored links connect 423 of the entry function’s 444 records; its Lua behavior is unverified. The loader and application are read as data and never run for this result.

A field such as `{ width = argument2 }` can give the parameter the name `width`. If fields suggest conflicting names, the bot keeps the placeholder. Inferred names don't change the bytecode verification result.

Default cleanup decodes recognized private string helpers, including closures
capturing primitive aliases and constant builders using arithmetic dispatchers.
Clock-dependent builders keep their runtime choice and any unresolved fallback.
Cleanup removes immutable local copies even when unrelated functions reuse
the same name. It keeps copies when a later declaration could shadow the original,
as well as mutable captures, loop snapshots and typed aliases. Literal `Name`
properties help name constructed objects. When a returned table exports a clear
set of UI methods, the cleaner can distinguish `uiComponents` from `uiBehavior`
and name options after their method, such as `buttonOptions`.
The bytecode report describes the raw decompile; the cleaned attachment receives
its own syntax check. Use `--no-clean` to keep the raw output.

The captured LuoBu image (`a76ace13e1d74925…`) also has a decoder. It reads all 25 functions, including both instruction formats, and preserves the generic-for callback. For an existing local copy of that earlier sample, run:

```powershell
.\bgdeobf.exe .\results\luobu-transformation-night\stage5_forge-vm.lua --no-clean -o .\luobu.recovered.lua
```

This support is limited to that exact image. The bytecode comparator reports 20 exact matches, two reordered matches, one difference in constant placement, and two unresolved function comparisons. The two string helpers and the generic-for callback also passed the recorded offline behavior comparisons. These checks do not establish complete runtime equivalence. Recovery notes are included in the full release ZIP. The bot can process the recovered VM as a file attachment.

## Termux

Use an up-to-date Termux installation and keep the checkout in Termux's home
directory. Android blocks executable files in shared storage.

```sh
pkg update
pkg install git
git clone https://github.com/Mainery-foxxie/bacon-deobfuscation.git
cd bacon-deobfuscation
bash tools/setup-termux.sh
```

Setup installs Rust, the native compiler and Luau, then builds and installs `bgdeobf`
in `$PREFIX/bin`. It uses one compiler job to keep memory use down and checks the
Luau tools and the project's safe fixture. Allow several GB of free storage and
keep Termux in the foreground until the first build finishes.

```sh
bgdeobf --check
bgdeobf input.lua --no-clean -o output.recovered.lua
cp .env.example .env
nano .env
bgdeobf --bot
```

Enter your Discord token in `.env` before starting bot mode. Keep that file private.
Android may stop the bot if Termux stays in the background for a long time.
Termux's `luau` package supplies `luau`, `luau-ast` and `luau-compile`; set
`BGDEOBF_LUAU_DIR` if you install them elsewhere.

Android compilation and setup-script checks are separate from phone testing.
No physical Android device was available during development. Let setup finish
its tool and safe-fixture checks on your phone before using your own files.
The worker keeps its private temporary directories and resource limits; it fails
if the device cannot apply those limits or runs out of memory.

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
process `stage3.payload.lua`.

All twelve available batch samples compile. Five have no strict function-graph
comparison differences; six retain differing functions, and `adwd` has 114 native
bodies that the VM-record comparator cannot check. All 24 packed functions match
their recompiled bytecode. These checks don't establish full runtime equivalence,
and the downloaded applications haven't been run in Roblox.

[Download the twelve recovered samples](https://gofile.io/d/t4ugJXqr). The ZIP has
per-file hashes and a report with unresolved prototype IDs. `awdawdwad` and
`awdwad` returned HTTP 404 and are excluded. Its SHA-256 is
`668a973a6fd986b8785e9ffa8d870a0a6b3b27a3c41e41ad6d09ae049dcb41f8`.

`src/` contains the Rust code and embedded Lua templates. `test/` contains the integration tests and fixtures. From the folder containing `Cargo.toml`, with the Windows MSVC Rust toolchain:

```powershell
cargo build --release --locked -j 1 --bins --example recover_baconboss
cargo test --locked -j 1 --all-targets -- --test-threads=1
```

## BaconBoss verification

The `recover_baconboss` Cargo example includes `compare-saved` for checking saved compiler output offline. In the recorded sample, 216 of 222 functions matched exactly and two matched after reordering. Four (`177`, `216`, `220`, `221`) remain unverified as whole functions. One region inside `216` matched for 65,536 modeled outcomes; that does not establish a match for the whole function. Protection checks were retained and the application was not run. See [the verification report](test/verification/artifact-verification.json) for the evidence and recorded Rust test results.

For an existing, fully decoded `program.json`, `render-saved` renders and compiles
the saved instructions without invoking the original loader or readers:

```powershell
cargo run --locked -j 1 --example recover_baconboss -- render-saved .\program.json .\saved-render
```

Use a new output directory. The command saves `recovered.lua`, `compile.json` and
the strict `fidelity.json` comparison, including unresolved functions. Saved native
bodies require their prelude and receive `native-evidence.json` instead of a
VM-record comparison. Compilation does not establish runtime equivalence.

Keeping a callee lookup after an open-returning call may require a vararg helper.
Reports count these helpers and retain their added functions and calls in the
strict comparison. Caller environment replacement and stack inspection remain
unverified when a helper is used.

## Download verification

Compare `Get-FileHash .\bacon-guard-batch-2026-12-11.zip -Algorithm SHA256` with
`bacon-guard-batch-2026-12-11.zip.sha256` before extracting. The archive also contains
`SHA256SUMS.json` with hashes for every packaged file.

The project uses [Apache-2.0](LICENSE). The Luau tools have a [separate MIT license](lua_bin/LICENSE-luau.txt); Rust dependency notices are in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
