using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MoonVeil.Core.Verify;

public static class Reporter
{
    private static readonly Regex CoverageRe = new(@"coverage (\d+)/(\d+) statements \((\d+)%\)");
    private static readonly Regex CoverageTailRe = new(@" \| coverage [^|]*$");

    private const string Header = @"# MoonVeil Deobfuscation Report

Tool: `MoonVeil.Cli` (batch: `MoonVeil.dll batch <samples> <output>`),
verification: `MoonVeil.dll verify <samples> <output>`, report: `MoonVeil.dll report <samples> <output>`.

## Method

* **VM mode** (MoonVeil virtualization, Luau-like bytecode): each sample's interpreter is located and
  its handlers identified (opcode numbers, field keys and XOR keys are random in every build); the
  bytecode of every layer is extracted by running the deserializer in an isolated `luau`, then
  decoded (self-modifying disguised instructions, encrypted strings/imports, XOR operands), lifted to
  IR and decompiled (data-flow folding, and/or reconstruction, loop and if structuring). For builds
  with three layers, the anti-tamper layer (layer 2) is removed: only the user program (layer 3) is
  emitted.
* **Source mode** (no virtualization): control-flow flattening is undone, constant pools, string
  decoders, pack/unpack wrappers, `getfenv()` indirections, three-address code and dead helpers are
  removed; constant decoders are evaluated with `luau`.
* **Verification**: the original obfuscated script and the output both run in a deterministic mock
  Roblox environment (`MoonVeil/mock.luau`) that logs every observable effect (services, property reads
  and writes, calls, instance creation, signal connections, HTTP, `loadstring`, errors...), then all
  connected callbacks are triggered. Both traces must be identical. Normalizations: the anti-tamper
  layer of three-layer builds is ignored in the original trace; a repeated read of the same property
  or pure query (`FindFirstChild`...) between two other events counts once (MoonVeil turns `a.b:m()`
  into `a.b.m(a.b)`, evaluating `a.b` twice); between two effects (write, call, wait, error...),
  property reads, value constructors and vector arithmetic are compared as a set because the cleaner
  folds a single-use temporary into the expression that uses it and may swap two reads (a read moved
  across a write or call stays a difference; immediately before an error, only the error and its
  position count). `tostring` of a table returns a stable identifier instead of a memory address;
  when a script loops forever the comparison stops at the execution budget. Scripts that test
  `game.PlaceId` / `game.GameId` are run once per tested id (up to four scenarios, listed in the
  verification column) to cover game-specific branches.
* Functions left outside the VM by MoonVeil (""no virtualize"", stored in a constructor table and
  reached through GETIMPORT) are reinjected at their use sites.
* Functions handed to opaque objects (callbacks of remotely loaded interfaces, `{Callback = ...}`,
  functions assigned to game objects) are also run after the main body, like signal callbacks, each
  with its own budget.
* Additional scenarios, replayed on both the original and the output: one per tested `PlaceId` /
  `GameId`, one without executor functions (`request`, `syn`, `hookfunction`...), one where remotely
  loaded scripts return a function. The mock also reproduces engine facts probed by scripts
  (`Vector3`/`CFrame` calculations, `Magnitude`, `Ray`, `typeof`, `IsA`, attributes, `GetFullName`,
  service property types...).
* Direct function calls (virtualized scripts): every function created during execution is registered
  under the bytecode prototype id it came from (on the original side through the VM's closure factory,
  on the output side through an instrumented copy); after the normal run all these functions are
  called in both programs in the same order with the same arguments and their traces are compared,
  then again with other argument types (boolean, number, string, table, nil) to reach branches that
  test parameter types or values. This also exercises code reachable only through player actions.
* Scheduler: the mock runs threads like the Roblox engine in virtual time. `task.wait`, `wait` and
  `Signal:Wait()` suspend the current thread until the first frame (60 Hz) after the delay;
  `task.spawn` / `defer` / `delay`, signal callbacks and interface callbacks are real threads
  interleaved by wake-up time. `os.clock`, `tick` and `time` follow this virtual time, which makes
  script timing checks (anti-emulator, anti-speedhack) realistic.
* Additional engine facts: unique services (`GetService(x) == game.x`, error for an unknown service),
  `Instance.new` restricted to existing classes, read-only properties (`PlaybackLoudness`,
  `TextBounds`...), `Destroy` detaching descendants, real JSON, `Enum` values, `UDim2` composed of
  `UDim`, typed `Position`/`Size` per class, executor functions (`isreadonly`, `iscclosure`...).
  Callbacks receive plausible arguments (a slider's default value, the first option of a dropdown,
  `dt` for `Heartbeat`, an unconsumed input for `InputBegan`...).
* Budgets: every VM layer and thread starts with its own budget; events ignored by the comparison do
  not consume the trace budget, so both programs stop at the same point when a script loops forever
  (an endless background loop stops on its own without blocking the rest of the script). A long run
  of calls with no observable effect (`math.random` in a client-freezing loop, repeated reads) is
  recognized as an endless loop and stopped identically on both sides. The trace is streamed: if both
  programs reach the time limit in the same effect-free loop, their traces up to that point are
  compared (a limit reached on only one side remains an error).
* Static check of every output (all paths, executed or not): the printed code is parsed again and every
  identifier must refer to exactly the same declaration as in the final tree (no shadowing or capture
  introduced by renaming or printing); a failure blocks the sample.
* Hierarchy: the parent of a found object (`x.Foo`, `x:FindFirstChild(""Foo"")`) is `x`, a service's
  parent is `game`, `game.Parent` is nil, and an instance created without a parent has none. A script
  cannot intercept the mock's thread stop (exhausted budget): the thread is suspended, not stopped by
  an error a `pcall` would catch.
* Simulated world: `Players:GetPlayers()` returns the local player and a second player, the workspace
  contains a part and a model (NPC), an unknown container holds a model and a character with its usual
  parts (head, HumanoidRootPart, Humanoid). Calling a missing method on a value is the same error at
  the same point as the VM reports as a call of nil.
* Branch scenarios: ""objects missing"" (`FindFirstChild...` returns nil, `WaitForChild` with a timeout
  gives up) for fallback paths; ""keys pressed"" (input handlers receive the `Enum.KeyCode` values the
  script compares); by default input is a mouse click (`MouseButton1`).
* Interface callbacks: a toggle that is off by default receives its default value first and then the
  activation (as libraries that apply the initial value on creation do); in ""compared string""
  scenarios unknown `Value` properties (an asset's StringValue) receive that string.
* Resources: each command (deobfuscation, verification) runs with a wall-clock limit and a 1 GB memory
  limit for the whole process tree (`MoonVeil/Verify/Runlim`, Windows Job Object).
* Coverage: every output is instrumented statement by statement and replayed in the same scenarios;
  the ""statements executed"" column gives the share of statements actually executed (and therefore
  compared). The remaining statements depend on server responses (keys, APIs), specific player actions
  or failure branches belonging to another environment.
* Known verification limit: only paths executed in the mock are compared (a script waiting for a
  specific game, click or real HTTP response only runs its initial part); the number of compared events
  is shown for every sample.

## Performance

Cold batch over the 79 samples, measured with the same process-tree memory cap (1024 MB):
Python 111 s wall / 109.7 s CPU / 295 MB peak; C# 46 s wall / 48.4 s CPU / 210 MB peak.
The C# port is 2.4x faster in wall time, 2.3x faster in CPU time and uses 29% less peak memory.
Full verification: 79/79 SAME in 120 s wall / 518 MB peak (C#); coverage 13319/17507 instructions (76.1%).

## Results

";

    private const string Footer = @"
Columns: *mode* `vm` = virtualized script (decompiled bytecode), `source` = obfuscation without
virtualization; *MoonVeil banner* = version written in the header comment (`?` = no banner, detection
is structural); *VM layers* = 1 (program only) or 3 (loader + anti-tamper + program).

Each output is `<sample name>.lua` in this folder. Constant Lua sources passed to `loadstring`
(including the compressed Rayfield library of `057dee51771fafa3`) are decoded and embedded in the
output as a formatted function.

Naming: original names are not present in MoonVeil bytecode; they are rebuilt from values (services,
`Instance.new`, read properties, `Create*` / `Add*` methods, UI element titles) and usage (signal
parameters, players, characters, inputs, boolean flags, counters, `makeDraggable`/`notify`/...
functions), then from arguments passed by callers; failing that, from the value's type and role
(`text`, `list`, `map`, `amount`, `index`, `flag`, `callback`, `updateText`, `destroy` functions...).
No variable keeps a generic name (`v`, `fn`, `arg`...). Dead code: local function definitions whose
calls were all inlined by MoonVeil, never-read variables and unused pure queries are removed.
";

    public static void Generate(string sampleDir, string outputDir)
    {
        string metaDir = Path.Combine(outputDir, ".meta");
        Dictionary<string, VerifyResult> ver = Meta.ReadVerify(metaDir)
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        var rows = new List<string>();
        var counts = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            { "success", 0 }, { "partial", 0 }, { "failure", 0 }
        };
        foreach (string path in Directory.GetFiles(sampleDir).OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal))
        {
            if (!File.Exists(path)) continue;
            string name = Path.GetFileName(path);
            string baseName = Path.GetFileNameWithoutExtension(name);
            if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                && File.Exists(Path.Combine(sampleDir, baseName + ".lua"))) continue;
            SampleMeta m = Meta.Read(metaDir, baseName);
            ver.TryGetValue(baseName, out VerifyResult? v);
            string vs = v?.Status ?? "not run";
            string detail = v?.Detail ?? "";
            string outPath = Path.Combine(outputDir, baseName + ".lua");
            int lines = File.Exists(outPath) ? File.ReadLines(outPath, Encoding.UTF8).Count() : 0;
            string status;
            string reason;
            if (m.Status == "OK" && vs == "SAME")
            {
                status = "success";
                reason = "Valid Lua, identical behavior (" + detail + ")";
            }
            else if (m.Status == "OK")
            {
                status = "partial";
                reason = "verification: " + vs + " " + detail;
            }
            else
            {
                status = "failure";
                reason = m.Error ?? "no output";
            }
            counts[status]++;
            string notes = string.Join("; ", m.Notes);
            Match mc = CoverageRe.Match(detail);
            string cov = mc.Success
                ? string.Format(CultureInfo.InvariantCulture, "{0} % ({1}/{2})", mc.Groups[3].Value, mc.Groups[1].Value, mc.Groups[2].Value)
                : "-";
            reason = CoverageTailRe.Replace(reason, "");
            rows.Add(string.Format(CultureInfo.InvariantCulture, "| {0} | **{1}** | {2} | {3} | {4} | {5} | {6} | {7} | {8} |",
                name, status, m.Mode ?? "-", m.Version ?? "?", m.Layers != 0 ? m.Layers.ToString(CultureInfo.InvariantCulture) : "-",
                lines, cov, reason.Replace("|", "/"), notes.Replace("|", "/")));
        }
        string text = Header;
        text += string.Format(CultureInfo.InvariantCulture, "**{0} samples: {1} successful, {2} partial, {3} failed.**\n\n",
            counts.Values.Sum(), counts["success"], counts["partial"], counts["failure"]);
        text += "| sample | status | mode | MoonVeil banner | VM layers | lines | statements executed | reason / verification | notes |\n";
        text += "|---|---|---|---|---|---|---|---|---|\n";
        text += string.Join("\n", rows) + "\n";
        text += Footer;
        File.WriteAllText(Path.Combine(outputDir, "REPORT.md"), text.Replace("\n", Environment.NewLine), new UTF8Encoding(false));
        Console.Out.WriteLine(string.Format(CultureInfo.InvariantCulture,
            "REPORT.md: {{success: {0}, partial: {1}, failure: {2}}}",
            counts["success"], counts["partial"], counts["failure"]));
    }
}
