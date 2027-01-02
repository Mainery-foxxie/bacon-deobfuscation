# Vendored MoonVeil deobfuscator

Source: https://github.com/prostone4/Moonveil-1.4.5-Deobfuscator
Upstream commit: 6a20a2463bc2e789010e62b55bb6a8d73784bcbc
License: MIT (see `LICENSE`, Copyright (c) 2026 LeakD)

This copy is built by the Docker image (`dotnet publish`, self-contained
single file) and invoked by `src/moonveil.rs` when a MoonVeil script is
detected. The behaviour-reconstruction tracer remains the fallback when
the tool is unavailable or cannot decompile a script.

Local patch: `Bytecode/Dump.cs` `Split` trims trailing block closers belonging
to a wrapper that precedes the obfuscated chunk (for example a top-level
`if game.GameId ~= ... then ... end`), which otherwise left an unmatched `end`
in the extracted chunk and broke VM dumps. `Cli/Driver.cs` and
`Bytecode/Dump.cs` also skip a UTF-8 BOM before the Latin1 decode.

Local build (requires .NET 10 SDK + `luau` on PATH):

```bash
dotnet publish MoonVeil.csproj -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true -o publish
```
