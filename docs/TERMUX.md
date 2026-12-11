# Termux

Use an up-to-date Termux installation and clone the project into Termux's home
directory. Android blocks executable files in shared storage, so build and run the
tools from there. The Windows `.exe` downloads won't run on your phone.

```sh
pkg update
pkg install git
git clone https://github.com/Mainery-foxxie/bacon-deobfuscation.git
cd bacon-deobfuscation
bash tools/setup-termux.sh
```

The script installs Rust, the native compiler, Luau and the capture tools. It builds
the CLI and bot one compiler job at a time to keep memory use down, then installs
both in `$PREFIX/bin`. It also checks the three Luau tools and decompiles and runs
the project's safe fixture.

Allow several GB of free storage for the first build. Compilation can take a while;
keep Termux in the foreground until it finishes.

Use the CLI with local files:

```sh
bgdeobf --check
bgdeobf input.lua --no-clean -o output.recovered.lua
```

To download a paste through the supported authenticated protocol:

```sh
node tools/fetch_paste.cjs PASTE_ID results/my-sample
bgdeobf results/my-sample/stage3.payload.lua --no-clean -o recovered.lua
```

Capture uses Termux's native `curl`. The `luau` package supplies `luau`, `luau-ast`
and `luau-compile`. If you install those tools elsewhere, set `BGDEOBF_LUAU_DIR`
to their directory.

To run the Discord bot, create `.env` from `.env.example`, enter your bot token
there, and start the bot from that directory:

```sh
cp .env.example .env
nano .env
bgdeobf-bot
```

Start the bot from the directory containing `.env`, and keep that file private.
Android may stop the bot if Termux runs in the background for a long time.

The worker uses a private temporary directory, removes inherited environment
variables, and applies time and resource limits. It fails if the phone cannot
apply those limits or runs out of memory. Those limits don't make an unknown
script safe or provide a separate Android app sandbox.

The Android build checks don't prove runtime behavior. No Android device was
available during development, so let the setup finish its tool and safe-fixture
checks on your phone before using your own files. The batch reports cover Windows;
full live Roblox behavior remains untested.
