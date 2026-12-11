# Captured sample batch

The twelve available supplied payloads generate source that passes Luau compilation.
`awdawdwad` and `awdwad` returned HTTP 404 and are excluded. Capture used `Delta`
and verified the response HMAC before saving the payload bytes.

The [sample ZIP on GoFile](https://gofile.io/d/t4ugJXqr) contains the twelve recovered
files, comparison details and per-file SHA-256 checksums. Its SHA-256 is
`668a973a6fd986b8785e9ffa8d870a0a6b3b27a3c41e41ad6d09ae049dcb41f8`.

| Sample | Functions | Exact | Reordered | Unresolved prototype IDs / limit |
|---|---:|---:|---:|---|
| `st62uag7FS` | 104 | 98 | 3 | 18, 57, 103 |
| `MBhGsAhjL6` | 122 | 116 | 2 | 16, 83, 120, 121 |
| `83ySh5Z0cS` | 90 | 88 | 0 | 88, 89 |
| `uzhematTRy` | 103 | 99 | 1 | 34, 49, 102 |
| `adwd` | 116 | — | — | 114 native bodies; VM-record comparison unavailable |
| `F2naYujWnI` | 133 | 132 | 1 | None |
| `QxU6VyGTVW` | 182 | 182 | 0 | None |
| `JYlnkNDdYY` | 94 | 92 | 2 | None |
| `GjzjJb9ye3` | 77 | 74 | 1 | 25, 75 |
| `op6B8iGBXv` | 71 | 71 | 0 | None |
| `d4r3rnv6A8` | 83 | 83 | 0 | None |
| `CiWW12pMoX` | 146 | 139 | 1 | 9, 11, 13, 17, 144, 145 |

The function-graph comparator checks the lifted IR against its recompiled source.
Its exact/reordered results are separate from syntax checks and full runtime
equivalence. Closure allocation/capture changes and repeated branch blocks remain
visible as differences. In `GjzjJb9ye3`, prototype 75 repeats a condition and has
seven edge mismatches; it is not reported as equivalent.

Both 2.8.0 samples contain a second packed interpreter. All twelve packed functions
in each sample match the recompiled graph, covering 323 instructions in
`MBhGsAhjL6` and 474 in `CiWW12pMoX`. The complete scripts retain the differences
listed above. The stateful dumps also retain 87, 109, 82 and 124 unlinked descriptors
respectively for `st62uag7FS`, `MBhGsAhjL6`, `83ySh5Z0cS` and `CiWW12pMoX`;
these are outside the graph reached from prototype entries.

Two reviewed native leaves in `adwd` passed direct/register calling, mutation and
nil-containing multiple-return checks. The reviewed packed method-call leaf passed
receiver, argument-order, mutation and nil-return checks in both packed samples.
These are sampled offline behavior checks. No downloaded application entrypoint
or live Roblox script was executed, and runtime anti-tamper key changes were not
exercised.

The shared recovery changes passed 483 repository tests and six explicitly enabled
captured-format regressions. Eleven other optional tests require different private
fixtures or a special isolation setup. The Windows release passed a relocated
package test using its bundled Luau tools. The [Termux guide](../TERMUX.md) describes
the separate Android build and the limits of its validation.

The release bundle retains detailed test logs, compiler comparisons and payload/output
hashes. Large intermediate ASTs, images and IR stay in the development workspace.
