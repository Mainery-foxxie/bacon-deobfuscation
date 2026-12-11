# Sample Batch Implementation Plan

> **For agentic workers:** Execute inline, task by task; preserve the current workspace.

**Goal:** Turn the supplied links into a reproducible compatibility corpus and improve shared support where evidence permits.

**Architecture:** Reuse the reviewed ASCII85/LCG and authenticated source-delivery protocol in a shared Node tool. Exercise the Rust pipeline on captured payload files and retain explicit unsupported results.

**Tech Stack:** Existing Rust/Luau tools, Node standard crypto, curl, Python for batch orchestration.

**Spec:** `docs/superpowers/specs/2026-12-11-sample-batch-design.md`

## Global Constraints

- Default HTTP User-Agent: `Delta`.
- Preserve existing work, captured bytes, and hashes; no application execution.
- No new dependencies, guessed VM mappings, or unsupported universal-success claims.
- Keep nine available development payloads separate from three available validation payloads.

## Review Focus

- Missing pastes must retain HTTP status and cannot count as deobfuscation failures.
- Changed delivery crypto must fail explicitly before sending its token anywhere.
- Modified ciphertext must fail HMAC verification before a payload is written.
- Redirects must retain the selected User-Agent and existing URL/address restrictions.
- VM detection alone must not count as recovered or behaviorally verified output.

## Task 1: Executor header

Files: `src/fetch.rs`, `test/fetch.rs`.

- [x] Find every default/header override and existing header assertion.
- [x] Set the default to `Delta`; preserve explicit custom agents through redirects.
- [x] Run existing fetch integration and connection tests (21 passed).

## Task 2: Reusable delivery capture

Files: `tools/fetch_paste.cjs`, `tools/fetch_paste.test.cjs`, `results/batch-2026-12-11/`.

Interfaces: `unpack(Buffer) -> Buffer`, `delivery(Buffer, slug) -> {stream, token, publicKey}`,
`decrypt(Buffer, sessionKey) -> Buffer`, CLI `<slug> <output-directory>`.

- [x] Check envelope round trips, unsupported profiles/URLs, HMAC corruption and truncation (3 tests passed).
- [x] Implement bounded fetching and authenticated decryption from the reviewed protocol.
- [x] Capture available payloads, preserving the saved raw snapshots and checksums (12/14 URLs available).

## Task 3: Measure and address compatibility

Files: existing decoder modules only if an observed failure warrants a fix;
batch compatibility report and README instructions.

- [x] Run detection on every available payload; recover supported development inputs.
- [x] Diagnose the unsupported shared loop/handler layout. The attempted closure-arity relaxation did not improve recognition and was reverted; no speculative opcode changes were retained.
- [x] Run validation inputs after the baseline was frozen (2 exact recoveries, 1 unsupported layout).
- [x] Save reproduction commands, limitations, and results in `results/batch-2026-12-11/BATCH-REPORT.md`.

## Follow-up: implement missing layouts (authorized)

User requested fixing the remaining samples and ignoring HTTP 404 entries, then
confirmed continuation. Work uses the captured payloads; no further permission gate.

- [x] Reproduce `uzhematTRy` layout failure with a targeted optional corpus test.
- [x] Add a sibling-interpreter analyzer, deriving reader roles and masks from the AST.
- [x] Extract reviewed metadata/record readers without invoking application handlers.
- [x] Reuse behavioral classification and existing IR/render/fidelity checks.
- [x] Extend to the stateful/compact builds with verified incoming-state traversal.
- [x] Diagnose the two differing `GjzjJb9ye3` functions.
- [x] Verify all available samples, run affected tests, rebuild and update delivery.

Current checkpoint: all four stateful payloads extract and classify, with
104/122/90/146 prototypes. Saved renders compile for `st62uag7FS` (98 exact,
3 reordered, 3 differences), `83ySh5Z0cS` (88 exact, 2 differences),
`uzhematTRy` (99 exact, 1 reordered, 3 differences), and `GjzjJb9ye3`
(74 exact, 1 reordered, 2 differences). `adwd` preserves 114 native bodies;
compilation and reviewed leaf checks pass. No application entrypoint ran.

Ruling: continue in the existing uncommitted workspace and use this plan as the
ledger, preserving all prior user work and artifacts, as authorized in the task.
Final review covers the task diff, rather than creating commits or a new worktree.

Active verification checklist:
- [x] Masked/moved/flat dedicated-handler regression (unsupported before fix; three dedicated tests pass).
- [x] Reviewed native leaf behavior and capture regression (two real leaves, copied/reference captures and nil returns pass).
- [x] Stateful compilation and strict fidelity reports for all four inputs.
- [x] All twelve CLI results; affected tests and complete repository suite.
- [ ] Final review, release binaries, updated report, verified GoFile delivery.

Latest evidence: 87 decompiler tests passed. Masked MOVE could match NOP when
both untransformed trial registers were nil; operand inference now precedes acceptance
of that match, and its failing regression is in the queued VM suite. Exact error-only
helpers are seeded for partitioned iterator checks and capture marker detection.
Native bodies cannot authorize VM-record fidelity; the engine reports it unavailable.
Shared branch merging now permits separate, uncaptured branch-local bindings only
when all uses remain inside their respective branch. Both changes have passing
behavior regressions. The optimized retry completed and is saved in final-artifacts.json.
An earlier full repository suite was interrupted during compilation by a restart;
the final completed suite is recorded below.

Ruling: the twelve zero-record prototypes in each of `MBhGsAhjL6` and
`CiWW12pMoX` use a second packed interpreter, not the adjacent native factories.
Lift its eight-byte records through the shared classifier and IR; keep the
native adapter restricted to established native bodies. Incorrectly assigning
the neighboring factories would silently change function behavior.

Packed recovery checklist:
- [x] Locate descriptor lookup, buffer, instruction decoder and handlers in both payloads.
- [x] Observe the corrected coverage/leaf regression fail, then implement the shared lift.
- [x] Verify all packed bodies, bounds and reviewed leaf behavior; retain strict differences.
- [ ] Complete repository tests, CLI batch, final review, release build and GoFile delivery.

Final shared-code review returned four findings, all reproduced and fixed:
- [x] Reject false NOP fallback when operand inference fails; accept terminal empty returns in inference.
- [x] Exclude written scalars from record-index folding, including nested closure writes.
- [x] Preserve native primitive aliases when copying original source spans.
- [x] Invalidate aliases written by implicit nil or expanded multiple-return assignments.

Packed evidence: the corrected optional regression failed with missing packed coverage,
then passed for both payloads after the shared AST decoder/classifier was added.
All 24 packed bodies lift, both complete outputs compile, and the reviewed PID 0
leaf preserves method receiver, argument order, mutations, and nil returns.

Review evidence: all four findings reproduced. The masked-return test decoded MOVE
as NOP; the inconclusive branch was accepted as NOP; the changed mask selected part 1
instead of rejecting an unresolved index; native alias invocation called nil; and
the normalized implicit-nil assignment returned 3 instead of raising an error.
All review regressions passed. The VM suite passed 43/43. The library suite passed
63 tests and exposed an incomplete self-authored packed fixture (missing its module
AST); that fixture is corrected. The decoder now accepts the raw AST spelling of
negative one as well as its normalized number; the signed-word/truncation check passes.

Final: Ruling: review did not execute applications or establish full runtime equivalence
— retain strict differences and state the validation boundary in the delivery report
— compiler acceptance alone could conceal behavioral differences.

Final verification job `sh_2644212e80012hhXQEpabPnFlA` completed the full all-targets
suite, six optional captured-format regressions, Node capture tests and release build.
Those results precede the compatibility fixes below and must be refreshed. Packaging
uses an explicit file list, rejects incomplete checks, verifies all archive hashes,
and excludes `.env` and private receipts. Then smoke-test extracted tools, upload the
ZIP/checksum through GoFile, and verify the returned size/MD5 metadata.

Completed final gates: 477 repository tests passed (17 opt-in ignored); all six
captured-format tests passed explicitly; three Node capture tests passed; release
binaries/example built. Eleven unrelated opt-in tests remain unrun. The completed
results are saved in `final-verification.json` and its corresponding logs.
Both packed render/comparison jobs also completed: `MBhGsAhjL6` 116 exact / 2 reordered /
differences [16,83,120,121]; `CiWW12pMoX` 139 exact / 1 reordered / differences
[9,11,13,17,144,145]. All 24 packed prototypes match exactly (797 instructions).
The first rebuilt CLI batch saved six successes before failing to parse empty error
output. Its stderr exposed missing mixing values in three named-layout builds and
an unsupported global assignment in `QxU6VyGTVW`; two remaining samples had not run.

Relocated release smoke passed: all three Luau tools resolved inside the temporary
package; the self-authored fixture passed syntax/bytecode checks and printed
`safe fixture\t41`. Saved `release-smoke.json` binds this to the final CLI SHA-256.

Ruling: review the new packed module separately because it was introduced after the
first shared-fixes review — the first review could not assess that code — costs one
additional read-only review; no re-review of the four fixed findings. Reviewer
`ses_d9ba29782ffe3uCbxua4di680M` completed its read-only review.

Final packed review and CLI regression pass:
- [x] Reproduce absent-environment reads falsely matching LOADNIL; model environment reads/writes explicitly.
- [x] Reproduce packed early returns being dropped; compare return presence for every packed candidate.
- [x] Reproduce LOADB byte value 2 accepted with inverted meaning; reject noncanonical boolean operands.
- [x] Reproduce string/fractional descriptor counts being coerced; require finite integral numeric counts.
- [x] Reproduce named-frame late dispatch initialization losing junk-edge mixing; refresh the permutation after reader initialization.
- [x] Record and continue non-JSON CLI failures; reuse only hash-matching successful results.
- [x] Finish the underscore-shadowing render regression and compatibility suites.
- [ ] Refresh full verification, build, twelve CLI results and smoke test; package and upload.

Ruling: add explicit GETGLOBAL/SETGLOBAL semantics through classifier, IR, renderer
and comparator — QxU6VyGTVW actually uses a global assignment that the former empty
environment trials hid as NOP, and the packed interpreter also contains global reads
— incorrect handling could drop environment mutations or change read order.
The environment read/write and read-order regressions failed before the change and
now pass; packed early-return/count/boolean cases also failed then passed. A separate
regression reproduced discarded-call-result `_` shadowing a global `_`, and its
printer correction passed. The affected gates completed 66 library, 89 decompiler,
30 format and 44 VM tests (229 total), with nine optional format tests ignored.
The refreshed all-targets compilation ran out of memory and the enclosing job was
cancelled during a server restart; no new full-suite result was recorded. Resume
with `finish_checks.py`, which now uses one compiler job and fingerprints each
completed check. Previous Node results remain valid because those files are unchanged.

Resumed job `sh_264837e15001slmKdSgPRgmXXs` completed `finish_checks.py`: all
verification stages, release build, smoke test, twelve-sample CLI and packed reports
passed. The final report was regenerated and inspected. Run `build_delivery.py`.
The packaging gate verifies source fingerprints and all sample/output/executable
hashes. Finally run `upload_delivery.py`; it saves private GoFile receipts only in
the approved temporary directory and exports public size/MD5-checked links in
`gofile-delivery.json`. No new approval is required for the previously authorized upload.

Latest user direction: send all recovered samples through GoFile. Prioritize a
sample-only ZIP using `package_samples.py` after the active final CLI completes;
this includes twelve recovered `.lua` files, comparison details and file checksums.
Upload that ZIP through the tested `upload_delivery.upload` function and return its
public link. Continue the already authorized tool/source delivery afterward.
Archive assembly was exercised with twelve disposable fixtures, repeat packaging,
and output tampering; receipt checks verified matching size/MD5 and private-token
exclusion from public output without contacting GoFile during these checks.

Refreshed complete suite: 483 passed, zero failed, 17 opt-in ignored. The six
captured-format regressions then passed explicitly on the same source fingerprint
`d0c3741c2887a52792530ec225248d0ab91c65b1915b282a9b0a3b2198a97e6a`.
Eleven other opt-in tests remain unrun. Counts are saved in `suite-counts.json`.
The `GjzjJb9ye3` diagnosis is saved in `investigation/difference-analysis.json`;
capture ordering and the repeated shared branch remain unresolved comparisons.

Sample delivery complete: all twelve recovered files compile, five have no strict
comparison differences, six retain differing functions, and `adwd` retains native
bodies with VM-record comparison unavailable. All 24 packed functions match exactly.
Sample-only ZIP uploaded to https://gofile.io/d/t4ugJXqr (229,253 bytes); GoFile
size/MD5 match. Local SHA-256:
`668a973a6fd986b8785e9ffa8d870a0a6b3b27a3c41e41ad6d09ae049dcb41f8`.
Final tool/source bundle packaging and upload remain. No application entrypoint ran.

Ruling: the user now explicitly requests publishing to
`Mainery-foxxie/bacon-deobfuscation` as `v1`. This supersedes the earlier local-only
no-commit/no-push preference. The remote has only `main` at the local HEAD and no
tags/releases. Publish the verified source/binaries on `main` and create the first
`v1` release, preserving all local captures and private files. No force push or
existing-tag replacement is needed. Verification fingerprints still match all
current source/test files; only release documentation and packaging metadata change.
