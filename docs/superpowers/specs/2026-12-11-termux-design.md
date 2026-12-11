# Termux support in v1

The user requested Termux support while preparing the authorized GitHub v1 update.
Provide native builds of the existing CLI and Discord bot using Termux's `rust`
and `luau` packages. Preserve the private worker, process limits and current VM
recovery behavior. Windows executables remain a separate release download.

Approaches considered: native Termux builds reuse the existing Unix implementation
and official packages; a proot Linux distribution adds setup and storage overhead;
prebuilt Android binaries need a separate ABI and runtime release process. Use native
builds for this release, with an explicit statement that on-device runtime testing
is unavailable in the Windows workspace.

Fix Android's libc resource type, use the platform's curl command in authenticated
paste capture, and add one setup script and concise instructions. The script checks
Termux, installs required build/runtime packages, builds one Cargo job at a time,
installs the CLI/bot and runs `--check` plus the self-authored safe fixture.

Verification includes the actual process-limiter source compiled for Android,
cross-compilation checks of the complete binaries where a toolchain is available,
setup-script behavior using disposable command fixtures, capture-command regression,
and the affected Windows checks. A GitHub Android compilation workflow provides
reproducible coverage with an NDK toolchain. Do not claim real Android execution.
