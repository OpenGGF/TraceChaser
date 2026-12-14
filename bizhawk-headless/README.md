# Native headless GPGX trace harness

Records canonical Sonic 1 / 2 / 3&K physics traces by driving BizHawk 2.11's
Genesis Plus GX core directly under Mono — no EmuHawk, no X11, no Lua.

It exists because the Lua recorders in [`../bizhawk/`](../bizhawk/) need a real
EmuHawk window and a display, fail silently under `--chromeless`, and cannot be
run headlessly on this Linux box. This harness produces **byte-identical** output
to those recorders, proven by permanent ROM-backed differential gates, and is the
supported capture path on Linux for every game.

| Recorder | Native? |
|---|---|
| S1 standard, complete-run, run mode | yes — gated |
| S2 all three modes, complete-run | yes — gated |
| KiS2 plain and full run | yes — chip observer profile, without native load audit; [contract](docs/kis2-run-mode.md) |
| S3K standard (both profiles) | yes — gated |
| S3K complete-run (level / bonus / special-stage) | yes — gated |
| Sonic CD (USA) stage | scratch producer, not gated — [section](#sonic-cd-stage-recorder) |

**This harness is the preferred capture path**, and the intended direction is that
the Lua recorders are retired rather than kept at feature parity. It is roughly
1,300-2,800 fps against Lua's ~840, genuinely headless, fails loudly where Lua
under `--chromeless` swallows errors into a silent no-output run, and is the only
one of the two with a test suite.

**This harness is also the canonical fixture-publication authority.** Establish
recorder correctness before publication from named ROM/disassembly semantics,
behavioral and unit tests, and independent review. Existing fixture vectors and
Lua byte parity are optional corroboration, not publication prerequisites.

Never make a capture certify itself. Freeze the candidate's literal hashes,
lengths, versions, inventories, counts, ordering, and ranges; tests must not
derive their expected values dynamically from the same invocation. Obtain
explicit user approval for the exact bytes and deltas before installing them.

Keep the Lua recorders runnable for optional differential evidence and ad-hoc
debugging. The `event.onmemoryexecute` / `onmemorywrite` families live only there,
and a twenty-line throwaway script beats adding a `.cs` to two non-SDK csproj
files for something you intend to delete within the hour. Frozen and
unmaintained Lua is fine; it is not the fixture publisher.

## Requirements

- **Mono 6.12** with `xbuild` on `PATH`, plus Mono's Roslyn compiler at
  `/usr/lib/mono/msbuild/Current/bin/Roslyn/csc.exe`. The build fails closed
  unless that compiler is version `3.9.0-6.21124.20 (db94f4cc)` with SHA-256
  `81e98ade50f3e4127237128211778bd6ebe0c3998c9cc2f5eb44f3196a0297f8`.
  The projects are non-SDK `.csproj` and the source is **C# 7.x** — newer
  language features will not compile. `build.sh` always uses this Roslyn path,
  deterministic PE/MVID generation, and a canonical source path map; direct
  ambient `mcs`/`xbuild` compilation is rejected by the project contract. Its
  response file is created under `obj/` for one build and removed on exit.
  `test.sh` and `run.sh` both rebuild through this contract before execution.
- A **BizHawk 2.11 distribution**. `common-env.sh` defaults `BIZHAWK_HOME` to the
  checkout-local `.dependencies/BizHawk-2.11-linux-x64`, validates that it is an existing
  absolute path, and runs the shared exact-version/runtime-capability preflight
  before checking the required DLLs under `dll/`. Install or select it using
  [`../docs/install-bizhawk-2.11.md`](../docs/install-bizhawk-2.11.md).
- **User-supplied ROMs**, passed by environment variable and SHA-1 verified:
  `S1_ROM_PATH`, `S2_ROM_PATH`, `S3K_ROM_PATH`. No ROM is committed to this repo.

For tests that inspect consumer inputs, set `TRACECHASER_TEST_INPUT_REPOSITORY_ROOT`
to the absolute OpenGGF checkout and `TRACECHASER_TEST_FIXTURE_ROOT` to its
absolute canonical trace directory. Producer-source checks use the checkout that
owns the running test build, including standalone worktrees.

## Build, run, test

```bash
./build.sh                       # xbuild both projects into bin/Release
./run.sh <args>                  # exec mono against the harness executable
./test.sh [options]              # the differential + unit suite
./test.sh --no-gates             # ~4s: everything except the ROM-backed gates
./test.sh --game s3k             # just the S3K gates
./test.sh --jobs 1               # sequential, the debugging path
```

To prove the pinned production and test executables are independent of checkout
location, run two clean builds under a new durable output root:

```bash
./verify-deterministic-build.sh \
  --bizhawk-home /abs/path/to/BizHawk-2.11-linux-x64 \
  --output /absolute/external/scratch/deterministic-headless-build
```

The output root must not already exist. One copied checkout includes spaces in
its path and hostile ambient compiler properties. The verifier byte-compares
both executables and PDBs, proves direct ambient `xbuild` is rejected, and runs
the strict S2 capability binding against each production assembly. It retains
the two build roots and direct-build failure log as durable evidence.

`test.sh` skips cleanly when a ROM variable or the BizHawk distribution is
absent, and fails loudly when one is present but wrong (it re-verifies the ROM
SHA-1 rather than trusting the path).

A full run is minutes, not seconds, because the ROM-backed gates replay entire
movies — about 1.4 million frames of real Genesis emulation per run. The runner
therefore executes them **in parallel by default**, and takes selectors so you
can run a slice instead of all of it.

| Option | Meaning |
|---|---|
| `--filter <substr>` | Case-insensitive substring of the test name |
| `--game s1\|s2\|s3k` | Tests tagged with that game. **Untagged tests are excluded** |
| `--movie <substr>` | Tests replaying a matching BK2 movie, e.g. `--movie s3k-complete-sonic-tails`. **Untagged tests are excluded** |
| `--gates-only` / `--no-gates` | The ROM-backed differential gates, or everything else |
| `--jobs <n>` | Worker threads, default 8. `--jobs 1` is sequential and reproduces the pre-parallel output exactly |
| `--slowest <n>` | Slowest-test report size. Default 10 in parallel, 0 (off) at `--jobs 1` |
| `--timings <path>`, `--update-timings` | Read / rewrite the recorded timings used to order the queue |
| `--help` | The above, from the runner itself |

Selectors combine and intersect. `--game` and `--movie` select on tags rather
than on names, so a test that declares neither is excluded by them — use
`--filter` for name-based selection. Exit codes: **0** all passed, **1** a test
failed, **2** the selection matched nothing, **3** a malformed command line.

### What bounds a parallel run

Measured on a 32-core box: the full suite is **957 s sequential and 383 s at the
default `--jobs 8`**, 372 passed / 0 failed / 0 skipped either way, with an
identical per-test outcome set. `--jobs 4` measures 388 s — both are within
noise of the floor below, which is the point.

**One gate sets the floor.** The 466,334-row S3K complete-run capture is **379 s**
on its own, and no amount of concurrency makes a full run shorter than it — the
383 s above is that gate plus ~4 s of serial-tagged tests. That is why the queue is ordered **longest first**, from the recorded
`tests/test-timings.tsv` (refreshed by `--update-timings`, and falling back to
each test's static estimate when the file is missing): start that gate late and
the parallelism evaporates behind it.

**Nothing else throttles.** Each capture is a flat ~231 MB resident whatever the
movie length — that floor is the emulator core, ROM and framebuffers, not the
recording — so on a box with GBs free, memory does not bind and the scheduler
does not model it. The default of 8 sits well inside the 32 cores here and well
above the point where extra workers stop helping; raise or lower it freely with
`--jobs`.

Gate scratch lives under `.scratch/` in this directory, **not** `/tmp`, and each
gate deletes its own root in a finally block, so peak usage is what is
concurrently running (2.7 GB observed at `--jobs 8`, and 0 once the run ends)
rather than what the run has ever produced. `/tmp` is
frequently a RAM-backed tmpfs: running four gates against one filled it and
three captures failed with ENOSPC — correctly, because a full disk and a
recorder that stopped early are indistinguishable to a byte gate.

## Diagnostic rendered frames

`GpgxHost` separately implements `IGpgxVideoCaptureHost`. Ordinary `Advance()`
keeps the existing video-disabled trace behavior. `AdvanceWithVideo()` performs
exactly one normal core frame with video enabled and sound disabled; it does not
select a recorder, change controllers or write emulator RAM. After it returns,
`CapturePublishedFrame()` copies that completed frame's ARGB pixels, dimensions,
lag state and the exposed VRAM/CRAM/VSRAM domains. A frame advanced without video
or a failed advancing step is rejected as stale. State loading invalidates the
rendered generation even when it restores the same completed-frame number. Each snapshot owns its arrays;
mutating a snapshot cannot change the emulator or another snapshot.

This port was added for the independently specified S3K ending diagnostic
comparison task (2026-10-14). It is an observation/capture capability, not fixture
publication or a new trace hook. Use explicit ROM, runtime, inputs and external
output roots. Runtime domain names and sizes fail closed: VRAM 65,536 bytes, CRAM 128 bytes and
the pinned GPGX VSRAM backing 128 bytes (80 bytes are active Genesis VSRAM). The
snapshot also records each domain's exposed endianness. Dimensions come from
the video provider; no assumed crop, resize or frame offset is applied.

Samples are taken after the completed hardware frame, outside core advancement.
Frame-end VRAM/CRAM and RAM's prepared SAT/palette must not be substituted for
the pixels drawn earlier in that frame. A scene comparator must record its native
producer/publication and input ledger independently. Matching a phase, current
RAM coordinate or completed-frame count alone is not pixel parity. Existing
movie sync settings, timing differences and any declared one-time setup retain
their own provenance; reference data never supplies later gameplay state.

Bounded checks are registered with the existing host tests:
`test.sh --filter GpgxHost --jobs 1` covers dispatch flags, stale/failed generations,
owned copies and a serial real-S1 render-vs-ordinary full-RAM comparison. Supply
an explicit original `S1_ROM_PATH` and the official `BIZHAWK_HOME`; the real case
reports a skip when that ROM is absent. These checks qualify the port, not a scene
capture or a complete trace-fixture sweep.

## Exact S3K Kosinski service measurements

`S3kExactKosMeasurementObserver` is an optional, read-only diagnostic capability.
It does not replace `HardwareTimingEventEngine`, the canonical v5 ledger, or the
legacy `load-time-measurement-v1` stream. The separately versioned schema2/v2
stream records actual direct FIFO service opportunities, not elapsed hardware
frames. Its fixed instruction-byte checks run before any callback registration.

Default callbacks are module-child post-enqueue `$1B46`, actual occupied-head
service `$1C1A`, and committed retirement `$1CE4` before the remaining FIFO shifts.
An explicit `includeDirectSubmissions` option adds post-enqueue `$1BEE`; a return
from there to `$1B46` is skipped so a module child is not observed twice. Only
normal Level mode service returning to `$651C` or title-card service returning
to `$62D8` is classified, and both caller JSR opcodes are verified from supplied
ROM bytes. Any other service caller contaminates its head sample. Waiting jobs
receive no units. Resumed heads retain their original source/destination, with one
ROM-owned exception: a V-int bookmarked inside `Process_Kos_Queue_EndReached` after its
`$1CD2`/`$1CD6` stores leaves the still-busy head at its own end cursors (source, then
destination, from its ROM Kosinski shape) until a later `$1C1A` resumes it. Only that head,
only with the busy bit set, and only those two cursor states are accepted; consumed
cursors and decremented count are verified at retirement. Unobserved submissions
are labeled `head_service_censored` and cannot supply a runtime profile cost.

`--mode load-time --exact-kos-v2` attaches this observer to the same whole-movie
load-time run, with direct-submission provenance on, and publishes its stream as
`load_time_measurements_v2.jsonl` beside `load_time_measurements.jsonl`. Both files go
through the existing staged, no-replace publication set (a failed capture publishes
neither), with the same ordinary-exception behaviour as the other text outputs; it is
not a crash-atomic or durable multi-file guarantee. The switch adds no hook or RAM range beyond the
observer's fixed set and changes nothing in the v1 stream. It is rejected in every
other mode, and is diagnostic input for context recovery, not a runtime budget.

Supply explicit ROM/movie SHA identities, fixture name and raw hardware-frame
clock; dispose the returned registration scope. Call `Reset()` only for the
actual session/reset boundary: pending samples abort rather than emit a cost.
Snapshots, gameplay RAM, controllers, VDP domains and trace sync points are never
written by this observer. Caller PC, source/fingerprint and exact FIFO facts own
classification; scene, fixture name and frame number cannot select behavior.
A fail-closed observer error still aborts the capture; its message adds the raw frame,
hook PC, caller, `Game_mode`, count word and the expected (ledger) and actual (RAM) FIFO
entries, read from the observer's existing surface.

The registered `--filter ExactKosMeasurement --jobs 1` checks exercise same-frame
service, waiting, interrupted descriptor retention, bookmarked EndReached heads and
their negative controls, consumed cursors, caller/hook
revision gates, aborts, contamination and provenance validation. Existing
`--filter HardwareTiming --jobs 1` controls keep legacy behavior separately
qualified. Actual-native interrupted service and independent head/end observation
must corroborate a profile publication; pure test vectors alone do not grant a
cost. No measurement stream is a canonical trace fixture or replay input.

## Stock native-clock diagnostic adapter

[`StockKosLiveClockReader`](src/Core/StockKosLiveClockReader.cs) preserves the
2026-10-17 S3K ending6+46/fdf stock-core identity/access investigation. It is a
managed diagnostic helper in the harness assembly, with no CLI, recorder,
fixture, host-interface, gameplay or timing/readiness integration. The source
body is unchanged from reviewed prototype SHA256
`f4f2fbc81b2c7e0680b1596fab14f2795308ade5ca005a2926710f0da2c6ee5b`.

The diagnostic caller must supply an absolute BizHawk 2.11 DLL directory, the
hash-pinned decompressed stock GPGX ELF and a separately reviewed SHA256 for the
actual harness assembly. On one owning thread, call `Guard.BeforeOpen` immediately
before the existing `GpgxHost.Open`, then `BindAfterOpen` immediately after Open
and before any Advance. Keep the guard and owning host alive. Optional `ObserveAt`
registrations require explicit instruction PCs whose source and bytes the caller
has authenticated and reviewed; there are no default PCs or scene selectors.
Keep copied rows provisional until `VerifyAfterObservations` succeeds after the
last observation. Dispose the reader before the host and guard. No state restore,
concurrent owner/mapping/mount/filesystem mutation or asynchronous access is
supported. The helper does not open a core or drive a run for its caller.

The supported identity contract is Linux x64/little-endian with the reviewed
Mono 6.12.0.206 handle semantics. Pinned artifacts, exact managed owner shapes and
raw resolver anchors are checked. The existing held native-library descriptor's
kernel-exposed device/inode must match both loaded native anchors and every
executable byte range. Same-stream hashes bracket complete native RX equality;
immutable GPGX PT_LOAD bytes are compared under the owning monitor. Inaccessible
or inconsistent identities refuse; there is no map_files/pathname fallback in
the held-FD algorithm. Device/inode equivalence is not kernel `struct file`
pointer equality. Native RW/GOT and complete consumed GPGX ELF equality are not
attested. This diagnostic pin does not change the native observer build policy.

The original external prototype passed a zero-frame bind-only identity check
(request88245) against its reviewed old host: zero advances, callbacks and scalar
observations. That is historical identity-access evidence, not verification of
the maintained assembly. The three raw outputs are signed `cycles`, signed
`refresh_cycles` and unsigned encoded `int_level`, plus the declared callback PC.
No raw-scalar/callback correctness, cumulative clock, phase origin, SR, decoded
IRQ, bus events, kernel initialization or readiness authority is established.
Counters can cross frame rebases; never clamp them or infer a zero origin.
A later caller must independently qualify its context and missing semantic inputs.

## Capturing a trace

```bash
TRACECHASER_ROOT=/absolute/TraceChaser
INPUT_REPOSITORY_ROOT=/absolute/OpenGGF
FIXTURE_ROOT="$INPUT_REPOSITORY_ROOT/src/test/resources/traces"
BIZHAWK_HOME=/absolute/TraceChaser/.dependencies/BizHawk-2.11-linux-x64 \
"$TRACECHASER_ROOT/bizhawk-headless/run.sh" \
  --tracechaser-root "$TRACECHASER_ROOT" \
  --input-repository-root "$INPUT_REPOSITORY_ROOT" \
  --fixture-root "$FIXTURE_ROOT" \
  --mode trace \
  --rom "$S3K_ROM_PATH" \
  --movie /abs/path/to/movie.bk2 \
  --output /abs/path/to/output-dir \
  --trace-profile aiz_end_to_end
```

The game is auto-detected from the ROM's SHA-1; there is no `--game` flag.

| Flag | Meaning |
|---|---|
| `--mode smoke\|trace` | `smoke` is a short diagnostic run; `trace` is a full recording |
| `--rom`, `--movie`, `--output` | ROM, BK2 movie, destination. `--output` must **not** already exist |
| `--trace-profile <name>` | Per-game capture profile (see the specs in `docs/`) |
| `--gameplay-segment <n>` | S2 only — selects one segment of a multi-segment movie |
| `--run-id <id>` | Run mode: emits `run_manifest.json` and per-segment directories |
| `--effective-movie-length <n>` | Run mode only — overrides the movie-length signal |
| `--load-queue-state` | Trace mode only — records complete per-frame physical load-queue diagnostics and advertises `load_queue_state_per_frame`; off by default so legacy differential fixtures remain byte-identical |
| `--no-compress` | Trace mode only: publish the payloads uncompressed (compression is the default) |
| `--compress` | States the default explicitly; mutually exclusive with `--no-compress` |
| `--compress-threshold <bytes>` | Size floor for compressing a payload (default 1048576) |
| `--max-frames <n>`, `--bk2-frame-offset <n>` | Smoke mode only |

Output is published all-or-nothing: files are staged and only linked into
`--output` once the whole capture succeeds, so a failed run never leaves a
half-written trace behind.

### Capturing a diagnostic final-PCM window

`--final-pcm-window` records the sync sound provider's final 44.1 kHz PCM for
the first `--frames` rows of one movie, under that movie's own SyncSettings
(FM chip and audio filter included). It applies each row, advances with sound
enabled and drains the frame's samples. It registers no callbacks and writes no
emulator state. It is comparison evidence for OpenGGF's opt-in
native-compatible PCM stage, not a fixture publisher.

```bash
BIZHAWK_HOME=/absolute/BizHawk-2.11-linux-x64 bash -c \
  'source bizhawk-headless/common-env.sh && exec mono bizhawk-headless/bin/Release/BizHawk.Headless.Gpgx.exe \
     --final-pcm-window --rom /absolute/s3k.gen --movie /absolute/movie.bk2 \
     --output /absolute/scratch/window --frames 2400 \
     --tracechaser-root /absolute/TraceChaser --input-repository-root /absolute/OpenGGF \
     --fixture-root /absolute/OpenGGF/src/test/resources/traces'
```

The three root flags are required and go through the same producer boundary as
the other capture paths: after symlink resolution, `--output` must lie outside
both checkouts (so never under the fixture root), and the fixture root must
belong to the consumer checkout. Every flag may appear once. `--output` must be
absent or an empty real directory, never a symbolic link.

It receives `pcm.s16` (interleaved little-endian stereo), `frames.tsv` (row,
lag flag, stereo frames, cumulative) and, last, `metadata.json`.

`metadata.json` is the completion marker:
- it is written only after both data files are flushed to disk and closed;
- `pcm.s16` is then re-hashed from disk and must match the streamed digest and
  the expected length;
- it is published by temporary file and rename, and the success line
  (`FINAL_PCM_WINDOW … pcm_sha256= core_sha256=`) is printed after it.

A directory without `metadata.json` is an incomplete run, whatever else it holds.
Failures can leave partial data files but never a marker.

The marker records:
- ROM SHA-1 and movie SHA-256;
- the recorded FM chip and filter settings, and counts;
- `pcm_sha256` and `frames_tsv_sha256`;
- the core file WaterboxHost actually loads (`gpgx.wbx.zst` when present, else
  `gpgx.wbx`, under the validated `BIZHAWK_HOME/dll`) with its size and SHA-256,
  which must be unchanged at the end of the run;
- the managed BizHawk version and the `BizHawk.Emulation.Cores.dll` SHA-256.

These record input identity. They are not a host attestation.

### Observing constructor reset through the first VDP status read

`--native-reset-prefix --rom ABS --output ABS --observer on|off` runs one neutral
hardware frame with the fixed fresh S3K USA/NTSC, BIOS-off, three-button profile.
It requires the usual three producer-boundary root flags and the separately
built 0001–0006 core, and verifies its installed build,
source pins and current patch digests. Before `GpgxHost.Open`, the actual loaded
`GPGX` assembly must resolve to the explicit installation's
`dll/BizHawk.Emulation.Cores.dll` and match `source-lock.json`'s
`stock.cores_sha256`; a same-version wrong hash refuses. Immediately after
construction, the loaded assembly and source lock are rechecked. After
observations and immediately before publication, the native build identity is
rechecked together with those managed checks. The report records the verified actual loaded
managed digest. This constructor/source qualification does not attest host or
live memory or qualify the stock native-clock adapter's reset semantics.
The on report contains the genuine
constructor reset and bounded ordered first fetch/retire/data-access records;
the off report supplies the matched checkpoint control. Outputs stay outside the producer and consumer
checkouts and contain no canonical trace. See the [native contract and build
recipe](native/gpgx-audio-observer/README.md#constructor-reset-prefix-diagnostic-0006)
for field layout, fail-closed conditions, restore limits and exact source rules.

### Draining the 68000 CPU ledger (stall ABI v2)

`--m68k-ledger-window` needs a core built with 0001-0005. It starts from an explicit ingress savestate and its
provenance JSON (`--ingress-state`, `--ingress-provenance`), advances `--frames` frames with no input, and drains the
native ledger only between FrameAdvance calls.

- **Ingress.** The provenance must match the ROM, the loaded core, the movie and the state's SHA-256. Its region
  (`ntsc` or `pal`) is applied the way the producer applied it: `pal` forces Europe on the movie's SyncSettings.
  `ingress_kind` must be `declared_setup`, the only kind accepted until an authentic ingress producer exists. The
  ingress is produced outside TraceChaser; authentic movie-only coverage is a separate campaign.
- **Durability.** Every output stream and savestate is flushed to disk before the completion marker. The marker
  records each file's SHA-256 and the running host's SHA-256.
- **Options.** `--ledger off` gives the non-perturbation control. On the S3K ROM only, two options use
  `Level_frame_counter` as a frame label: `--save-state-when-label-exceeds` and `--audio-label-window`.
- **Boundary.** The three root flags and the output rules are the same as `--final-pcm-window`.
- **Outputs:**
  - `intervals.jsonl`: one row per closed VInt-to-VInt interval. The first row is the partial interval opened by
    enable and is marked `complete: false`;
  - `interval-slots.csv`: per-PC count and MCLK by context;
  - `accepts.jsonl`, `frames.jsonl`, `audio-window.s16` and savestates;
  - `metadata.json`, written last as the completion marker.
- **Fails closed** on any native flag, a gap, an empty or unjoined interval, more than one VInt in a frame, or an
  input-identity mismatch. MCLK conservation is checked separately by the external checker.

### Capturing a pinned complete-audio raw stream

The production-owned S2/S3K audio validation path uses a separate, closed raw
producer command. It selects exactly one reviewed capture runner (`s2` or
`s3k`); it accepts no trace profile, callback, address, capture bound, or test
filter. The service manifest and capability fixture below are TraceChaser
observer evidence, not an OpenGGF complete-run manifest.

```bash
BIZHAWK_HOME=/absolute/BizHawk-2.11-linux-x64 \
"/absolute/TraceChaser/bizhawk-headless/run-complete-audio.sh" \
  --complete-audio-game s2 \
  --rom /absolute/Sonic2Rev01.gen \
  --movie /absolute/sonic-2-sonic-tails-complete-emeralds.bk2 \
  --service-manifest /absolute/gpgx-audio-service-manifests-v1.json \
  --capability /absolute/gpgx-audio-capability-v1.json \
  --output /absolute/external/s2-complete-audio-raw.jsonl
```

Use `--complete-audio-game s3k` with the locked-on ROM and its pinned movie,
but omit `--capability`: the pinned S3K runner/profile has no capability input,
and the command rejects one rather than accepting an unused file. S2 requires
an existing absolute ROM, movie, service manifest, and capability file. S3K
requires the first three existing absolute files. For both games, `--output`
must be an absolute file name that does not already exist. The dedicated Linux
launcher accepts only this closed complete-audio argument surface, verifies the
fixed built harness assembly, clears `DISPLAY`, and executes it through Mono;
it neither builds nor accepts generic producer boundary roots.
The selected runner streams into a sibling staging file, closes and validates
the raw capture, then atomically creates the destination without replacement.
On a short or otherwise failed capture, neither a partial destination nor a
replacement is published. The S3K pinned runner continues to validate its
reviewed service-manifest profile and does not accept caller-configured
observation behavior.

### S1 ending credits demos

The eight Sonic 1 ending demos are captured without a BK2 movie. The harness
presses Start only to leave the title screen, redirects that level entry into
the ROM's credits flow by writing `f_demo = 0`, `v_creditsnum = 0`, and
`v_gamemode = GM_Credits`, then clears external input permanently. Each trace
row reads the ROM-held controller byte; directions are preserved, A/B/C become
the engine jump bit, and Start is ignored. The ROM—not the harness—selects
demo identities and any LZ restore/water state.

```bash
TRACECHASER_ROOT=/absolute/TraceChaser
INPUT_REPOSITORY_ROOT=/absolute/OpenGGF
FIXTURE_ROOT="$INPUT_REPOSITORY_ROOT/src/test/resources/traces"
BIZHAWK_HOME=/absolute/TraceChaser/.dependencies/BizHawk-2.11-linux-x64 \
"$TRACECHASER_ROOT/bizhawk-headless/run.sh" \
  --tracechaser-root "$TRACECHASER_ROOT" \
  --input-repository-root "$INPUT_REPOSITORY_ROOT" \
  --fixture-root "$FIXTURE_ROOT" \
  --mode trace --rom "$S1_ROM_PATH" \
  --trace-profile credits_demo --credits-target all \
  --output /absolute/external/credits-v5-candidate
```

`--credits-target` is `all` or `0` through `7`; a single target is diagnostic
only. `--movie`, run/segment arguments, and compression overrides are rejected
for this profile. The candidate root must not exist and must never be a
canonical fixture path. All selected directories are staged as one no-replace,
forced-compression transaction; only the publication workflow may install them.

For the one-time credits migration evidence, pass
`--credits-raw-observations <path>` and the required printable-ASCII
`--credits-raw-observation-id <id>` together with `--credits-target all`.
The JSONL sidecar is streamed from raw host reads outside both the candidate and
installed fixture roots, sealed only after candidate publication, and is never
replaced. A failed capture or seal leaves the final sidecar absent; a seal
failure quarantines the already-published scratch candidate.

S1/S2 player-art audit is mandatory. Standalone captures arm with an empty
submitted ledger. S1 may carry only an unpublished staging preparation; it
receives no transfer id or manifest descriptor until a verified VBlank probe
promotes the final replacement payload. S2 continuous named runs may carry
accepted FIFO work submitted in the represented `run_gap`; the next manifest
segment records the exact immutable initial descriptors and ledger
fingerprint, and the matching completion keeps its id and `run_gap` origin.
Manifest fields validate recorder continuity only and never seed engine state.

The two payloads **stream** into their staging files as the capture produces
them, for every run-mode capture (S1, S2 and S3K) — nothing holds a segment,
let alone a run, in memory. Plain trace mode still buffers, because the
`level_gated_reset_aware` profile can throw an armed recording away and has to
be able to.

### Output contract

- `physics.csv` — per-frame physics rows
- `aux_state.jsonl` — per-frame auxiliary events
- `metadata.json` — capture identity, profile, offsets, versions
- `run_manifest.json` — run mode only: segment inventory and transitions

Every production output uses the sole v5 envelope:

```json
"recorder": "native-bizhawk-headless",
"recorder_version": "3.0",
"trace_schema": 5
```

Provenance is opaque and never selects parser/replay behavior.
`lua_script_version` is removed, not renamed. Ordinary level rows are fixed at
42 columns; special stages are fixed by game/profile. Timing uses one
module-plus-direct grammar, and every run manifest includes
`dynamic_art_gap_transitions` (including empty).

Validate and compare a complete scratch fleet before publication:

```bash
python3 ../traces/validate_trace_v5.py /absolute/external/v5-candidate/traces
python3 ../traces/compare_trace_v5_candidates.py \
  /absolute/OpenGGF/src/test/resources/traces \
  /absolute/external/v5-candidate/traces \
  --mode credits-20-to-42 --output /absolute/external/v5-candidate-report.json
```

The comparator never installs output. Detailed capture-matrix, credits
raw-host-evidence, candidate-root replay, and exact-byte approval instructions
are consumer-owned; see [`../docs/migration-from-openggf.md`](../docs/migration-from-openggf.md).

**The two payloads are gzipped at publication by default**, landing as
`physics.csv.gz` and `aux_state.jsonl.gz` once they reach `--compress-threshold`
(default 1 MiB). `metadata.json` and `run_manifest.json` are never compressed,
matching the committed fixture layout. Below the threshold a payload keeps its
plain name.

Compression happens *inside* the same all-or-nothing publication, and for a
streamed payload it happens *during* it: the bytes are written **through** a
gzip stream into a `.gz` staging file, so the uncompressed form never exists on
disk at all. A complete-run capture that used to stage 2.84 GB now stages
roughly a tenth of that.

The verify-before-destroy guarantee is preserved exactly rather than traded
away for the streaming. The plaintext is SHA-256'd and counted on its way into
the compressor; when the file closes, the finished gzip is decompressed and
compared against those values by hash **and** length before it joins the
publication set. A payload that turns out to be below the threshold is expanded
back to its plain name by that same verifying decompression, so the threshold
rule is unchanged. A buffered payload (plain trace mode) takes the original
route: gzip to a second staging file, decompress, compare against the source,
then discard the source.

Either way a verification failure publishes nothing at all — no final is
linked, not even for a payload that compressed cleanly. Each compressed payload
is reported on stdout after publication commits.

The default is on because the risk is a **commit**, not disk space. A full
complete-run `aux_state.jsonl` measures ~254 MB raw against ~12 MB gzipped
(~21x); uncompressed it is past GitHub's 100 MB per-file hard limit, so it cannot
be pushed at all. An opt-in flag fails exactly when a human installing a fixture
forgets it. Pairing the default with the 1 MiB threshold makes the harness and
the repo's commit policy (`.githooks/validate-policy.sh` — same two name
patterns, same threshold) agree by construction. A repo-level guard,
`TestTraceFixtureCompressionGuard`, enforces the same rule on the fixture tree
whatever produced the file.

Output is deterministic: the gzip carries no timestamp (`gzip -n` equivalent), so
the same capture compresses to the same bytes and a fixture commit shows no noise
diff. Streaming does not weaken that — a streamed payload's `.gz` is
byte-identical to the bulk-compressed one for the same content, pinned by a test,
because nothing is flushed through the deflater mid-stream and the container
therefore cannot depend on the caller's write pattern. Container bytes could not
affect the gates in any case; they hash decompressed content.

**`--no-compress`** opts out, for consumers that read a capture by its plain name
and never commit it. Every ROM-backed differential gate here passes it: they
capture into a temp directory and compare raw bytes.

[`../traces/compress-traces.ps1`](../traces/compress-traces.ps1) implements the
same semantics for scratch output from the **Windows Lua diagnostic route**,
whose recorders still write uncompressed output. That output is corroborative
only and must never be installed as a canonical fixture.

## Sonic CD stage recorder

`--scd-trace` records one Sonic CD (USA) stage as a trace-v5-shaped
directory. It boots the disc on the same GPGX core in Mega CD mode, replays a
power-on BK2 and polls main-CPU RAM after each frame. One execute hook counts
V-INT entries for the `vint_service_timing.jsonl` companion (below); row state
never comes from it. Capture to a new directory outside both repositories.
The producer verifies deterministic gzip for all three payloads before making
the directory visible. Use `--no-compress` for diagnostics that need plain
files. Publishing into a consumer fixture tree is a separate approval step.

**Prerequisites.** You supply both inputs and pass them explicitly:

- The Sonic CD (USA) CUE/BIN set. The CUE and data track must match the pinned
  SHA-256 values in `ScdTraceCommand`.
- The Sega CD Model 1 US v1.10 BIOS. Its SHA-1 must be
  `f4f315adcef9b8feb0364c21ab7f0eaf5457f3ed`, and it is served only for the
  `GEN+CD_BIOS_US` firmware request.

Nothing is discovered or copied. Other regions and BIOS images are rejected,
because the RAM map is the USA build's.

```bash
python3 -I bizhawk-headless/scd_stage_movie.py --schedule /abs/scratch/route.schedule.json \
  --output /abs/scratch/route.bk2
BIZHAWK_HOME=/abs/BizHawk-2.11-linux-x64 bizhawk-headless/run.sh \
  --scd-trace --cue "/abs/media/Sonic CD (US).cue" --bios "/abs/media/Sega CD (U) - M1 V1.10.bin" \
  --movie /abs/scratch/route.bk2 --output /abs/scratch/new-trace \
  --tracechaser-root /abs/TraceChaser --input-repository-root /abs/OpenGGF \
  --fixture-root /abs/OpenGGF/src/test/resources/traces

python3 traces/validate_trace_v5.py /abs/scratch/new-trace
python3 traces/trace_fixture_inventory.py generate /abs/scratch/new-trace \
  --output /abs/scratch/inventory.json
python3 traces/trace_fixture_inventory.py verify /abs/scratch/new-trace /abs/scratch/inventory.json
```

`scd_stage_movie.py` turns a JSON list of held-button ranges (0-based BK2 rows)
into a BK2 that uses BizHawk 2.11's default GPGX SyncSettings. The movie
contains inputs only.

To reproduce exact bytes on another day, pass the original UTC date as
`--recording-date YYYY-MM-DD` and keep the movie basename unchanged. Verify
the second output against the first inventory. The inventory contains stored
lengths and SHA-256 for every file and the corresponding logical values for
each gzip. CD uses this explicit disc/BIOS path alongside the frozen
cartridge capture matrix, which compares against a fixed ROM fixture fleet.

**What is recorded.** The output has four files. The three payload names
below gain `.gz` by default, including an observed-empty timing payload.

- `physics.csv`: the ordinary 42-column level header with S1 formatting.
  Rings come from `rings`, `gameplay_frame_counter` from `levelFrames`, and
  `vblank_counter` from the low word of `levelVIntCounter`. `lag_counter` is a
  placeholder `0000`. The sidekick block is zero.
- `aux_state.jsonl`: the S1 standard event set. `object_*`, `slot_dump` and
  `cursor_state` come from the CD spawner, which is S1's ObjPosLoad. S1's
  `s1_obj64_state` is not emitted. A `lag_state` event (the emulator's lag flag
  and lag count) is added for every row. This is GPGX's input-poll detection,
  shared with the cartridge recorders: the core starts each frame lagged and
  clears the flag when input is polled. It does not distinguish a V-INT that
  ran without polling from a VBlank with no V-INT entry. Both observations
  use the same completed hardware frame; the timing companion needs its
  entry hook to distinguish the two outcomes.
- `vint_service_timing.jsonl`: always written, and empty when every row's VBlank
  was serviced. Each line is `{"event":"vint_not_serviced","raw_frame":N}` for a
  trace row N whose frame produced no interrupt entry: native V-INT was still
  running when that VBlank arrived, and the pending interrupt merged with the next
  one (owner-approved timing admission, 2026-11-13). Entry is observed by an
  execute hook on `VInterrupt`'s first instruction (`bset #0,GAIRQ2`,
  `src/Level/Main.asm:681-682`). Its address comes from the loaded program: the
  MMD header's `mmdVInt` (offset `$10`, `src/_Include/MMD.inc`) is `JmpTo_VInt`
  (`jmp VInterrupt`, `src/Level/Initialization.asm:11-13,40-41`), which the IPX
  loader installs as `_LEVEL6+2` (`src/CD Initial Program/IP.asm:84-87`). The
  vector is checked at arm and on every row, both instructions are byte-checked,
  and two entries in one frame fail the capture. The event is never derived
  from `levelVIntCounter`, `levelFrames`, `vintRoutine` or the lag flag.
  Recordings made before this file existed have no stream: a consumer treats
  that as "not observed", not as "no lost V-INT".
- `metadata.json`: written last. It has the v5 envelope, `game: "scd"` and
  `trace_profile: "scd_stage"`. It also records the time zone, the disc stage
  file (for example `R11A`), a SHA-256 of the stage program's MMD header in
  Word RAM, and the disc, BIOS, movie basename and movie SHA-256.

**When recording starts and stops.** Recording arms on the first frame where
all of these hold:

- `levelStarted` is 1 and `gameMode` bit 7 is clear;
- slot 0 holds ObjSonic with `oPlayerMoveLock` at 0;
- demo and debug mode are both off.

That detection frame is not recorded. Row N is sampled after BK2 row
`bk2_frame_offset + N` is applied and one frame completes.

Recording stops, without writing a partial row, when any of these happens:

- the stage re-enters LevelStart;
- the player leaves slot 0;
- the MMD header changes;
- the movie ends (under the S1 rule).

The CD title-card lock (`ctrlLocked`) falls inside the recording.

**What is not recorded.** The recorder does not capture:

- Sub-CPU, PCM or CDDA state;
- per-frame time zone or warp state;
- special stages, demos, or stage-to-stage runs.

**Checks.** `test.sh --filter Scd` runs the unit cases. The recorder does not
certify itself: `traces/compare_scd_player_reference.py` compares every row
with the independent OpenGGF `player_reference_probe.cs` output over the same
disc, BIOS and inputs. The [Lua stage diagnostic](../docs/lua-probes.md#sonic-cd-stage-diagnostic)
also cross-checks overlapping observations from an actual BK2 playback.

`traces/validate_trace_v5.py` accepts `game: "scd"` in metadata and run
manifests and checks its rows at the ordinary 42-column level width; the
conformance pack's `accept-scd-level` case pins that. It also checks
`vint_service_timing.jsonl`: exactly `event` and `raw_frame`, strictly
increasing rows inside the trace, `scd` only, and every event on a row that
repeats the previous row's `gameplay_frame_counter`. An event placed from the
counter instead (the first row whose `vblank_counter` falls short, which ran a
main loop) is rejected.

**Stage identity.** All 70 USA stage programs (`R11A`…`R83D`) begin with the
same 256-byte MMD header, so `stage_program_header_sha256` shows that a stage
program is loaded and detects a program change, but does not say which one.
`stage_file` is derived from the zone, act, time zone and good-future RAM
bytes. To prove the loaded file, compare Word RAM with the disc files.

**Reaching any stage.** Every stage program is an entry in the retail stage
select (`StageSels`, `src/CD Initial Program/IPX.asm`). At the title's PRESS
START, enter Up, Down, Down, Left, Right, B (`ObjMenu_StageSelCheat`,
`src/Title Screen/Objects/Menu/Main.asm`). Press each button for several
frames: the title reads the pad only on non-lag V-INTs, so a one-frame tap can
be missed. In the menu, holding Up or Down moves one entry every 8 loops, and
Up wraps from the first entry to the last.

### Sonic CD title to New Game

Use `--scd-title-run` with the USA disc, BIOS and an input-only power-on BK2
that enters New Game and ends in a supported stage. The leading `scd_title`
member begins on TITLEM's first armed VSync. It records comparison-only
service counter and routine observations and a separate
`title_lag_timing.jsonl.gz` for executed unarmed interrupts. The observer
qualifies TITLEM's installed V-INT vector and handler. Rows before that member
retain their physical movie positions as provenance. The `new_game` edge
uses the existing run-root readiness stream and independently resolved R11A
RunMMD identity at its actual first routine-$08 service.

### Sonic CD opening return

Use `--scd-attract-run` for the natural USA title rotation through OPEN_M,
DEMO11A and the first armed TITLEM after the ordinary demo. The input-only
movie must end inside that title on an armed service. The recorder verifies
the installed DEMO11A program, its initial routine-zero count, and the
executed $08/$00 handlers. The disc-work stream carries the verified program
and stream service boundaries. The demo segment's physics input column
still contains the external BK2 pad. Production reads the demo tape from the
disc.

Use `--scd-opening-run` for an input-only power-on movie that idles through
the first natural opening-film visit and ends on an armed service in the
returning title. The two `scd_title` members share one physical movie cursor
and an `opening_return` transition. The film between them is provenance.
The recorder observes OPEN_M entry, the first completed bank acquisition
after `WaitWordRAMSwap`, and returning TITLEM's first armed VSync. The
run-root disc-work stream binds those three services to the verified USA ISO
identities of OPEN_M, OPN.STM and TITLEM. There are no film comparison rows or
stream-progress records.

### Sonic CD natural ending

A `--scd-run` movie that clears a Metallic Madness act 3 (`R83C` or `R83D`)
continues into the natural ending when IPX falls through `RunR8` to
`GameDone`. The movie must then end on an armed service in the returning
title. The recorder hooks the act 3 program when its member starts. It
qualifies the native exit: the post-boss Amy Rose object sets the warp bit
and `restart_stage` (`loc_20D13C`), and `StageMainLoop` re-enters
`InitStage` in the row that closes the member. The recorder rejects a member
that closes on any other row. It then observes `InitStageClearWarp`'s act 3
return, `RunMMD` storing the program's return code, `RunR8` continuing with
lives left, IPX's restored V-INT, and `GameDone`'s resident bad or good
ending branch with its `endingID`. It then observes ENDING.MMD's Start, Start's first return from
`Ending_WaitWordRamSwap` with ENDING.MMD's V-INT installed, the resident image
program's V-INT, the natural return to IPX and TITLEM's first armed VSync.
The final `scd_title` member follows an `ending_return` transition. The
run-root disc-work stream binds the three services to the verified USA ISO
identities of ENDING.MMD, the selected BADEND.STM or GOODEND.STM and TITLEM.
The film and image program carry no comparison rows. The recorder prints the
observed rows to standard error as provenance; they are not written to the
fixture. A movie that ends inside the ending, or that replays it, fails.

### Sonic CD stage-to-stage movies

Use `--scd-run` in place of `--scd-trace` with the same explicit USA
CUE, BIOS, movie, output and repository-root arguments. The movie must be
power-on, cross a supported boundary and end inside a stage. USA Sonic CD
runs can start with BizHawk 2.11 GPGX internal backup RAM in the BK2.
The movie must declare `StartsFromSaveRam True` and contain one
`MovieSaveRam.bin` of 532,480 bytes with the stock empty external volume.
The producer records the member SHA-256 as `source_bk2_saveram_sha256`
in stage metadata and installs the image before frame zero. The recorder
advances one native core in movie order. It arms each segment just before
`Level_MainLoop` iteration 1 and records every physical BK2 row that still
belongs to the stage, including observed lag and lost V-INTs. Each new stage
re-resolves the installed V-INT entry using the existing stage observer.

The V5 manifest's `level` members use `scd_stage`, the disc `stage_file`
and the half-open span beginning at `bk2_frame_offset` with
`trace_frame_count` rows. A transition's `mode_change_bk2_frame` is the
first BK2 row outside the outgoing segment. The interval from that row
up to the next segment's offset is an unrepresented transition gap.
`level_advance` identifies the next act in the same round or the Act 1
Present entry in the following round after its predecessor’s boss returns.
`time_warp` identifies a new period of the same act, using the
`timeZone` warp bit observed before the source exits and the intervening
program change (IPX `RunLevel`, `src/CD Initial Program/IPX.asm:549-591`).
The manifest describes where comparisons are present. It carries no gap
lag census or destination save fields. The run-root
`hardware_timing.jsonl.gz` records one `disc_work` completion for each
disc program load, in absolute zero-based BK2 rows. The existing stage V-INT observer
qualifies the first destination interrupt by observing routine $08, the
`Level_MainLoop` VSync (Level/Main.asm:333–335). The recorder rejects a
destination whose first represented row lacks that interrupt. The fingerprint
uses the destination MMD's ISO extent and byte length, with `RunMMD` as the
operation variant. Standalone stage captures and the run's initial bootstrap
continue to use the existing initial-state contract.

For each represented fresh stage load the recorder adds a separate
`stage_load_interrupt_count` record after the disc readiness edge on the
first $08 row. It verifies the installed USA stage program before the
clock clear (Level/Main.asm:178–184, r5/main.asm:159–165, r4/main.asm:146–152,
common/main.asm:184–190). The long at $FF190A spans two aligned stores.
The hook at the last store opens the observation window only after validating
that the high word is clear. The observer counts actual V-INT handler
entries whose routine is zero and whose stage-started flag is clear. $0C
graphics waits, $12 fade services and the first $08 stay production-owned.
The observed count can be zero and uses an ordinal independent of the
readiness ledger. The recorder exports no absolute clock.

A campaign giant-ring excursion adds two members, `special_stage` with
`scd_special_stage` and `special_stage_results` with `scd_special_results`.
They share the entering `special_stage_index`. The recorder observes
`Start` and `Results` at their first serviced fade-in V-INTs
(Special Stage/Main.asm:162–166,348–353). It closes the results span on
`.Done`'s handoff to the exit fade (Main.asm:393–402). Both profiles store
one CSV row per physical BK2 frame in the represented span. The input column
uses the full Genesis pad byte.
The special-stage member also contains `special_stage_fade_timing.jsonl.gz`.
Its segment-local `raw_frame` rows record `special_stage_fade_lag` with
handler `vint_lag` and end with `special_stage_fade_end` with handler
`vint_copy_stage1_1`. The observer hooks the installed SPMM handler's lag
branch and the return from `FadeFromWhite`. It checks that 25 ordinary
VSyncs ran and that each covered physical row had one qualified interrupt.
The marker bounds the recorded phase for validation.
The gameplay rows sample SPSS Sonic state and
the timer fraction. Results rows sample SPMM's tally and the campaign's Time
Stones and next special-stage ID. The next level's metadata observes the Time
Stones again on its first comparable row.

The `giant_ring` edge uses the disc identity of `SPMM__.MMD` in the
same RunMMD readiness stream. `special_results` runs inside SPMM and has
no load edge. `stage_exit` records the next level's ordinary RunMMD edge.
Results exit and both entry loads retain their physical BK2 gaps.

The run-root `special_results_setup_timing.jsonl.gz` covers resident SPMM
preparation between the exit whiteout and the first routine-5 results VSync.
The observer qualifies the post-handshake entry, the actual `VInt_Lag`
branch and the arm site that leads to the first serviced results interrupt
(Special Stage/Main.asm:293–353,884–905,999–1007). Each setup carries its
run-local ordinal and separate fingerprint of the resident operation. Rows
are absolute BK2 indices. A final lag event can share a row with the end
event, in that order. The setup companion is absent from runs without a
campaign results transition.

Resets, boss-to-round progression, title, demos and endings are outside
this capture mode. Keep all derived CD
payloads in private scratch pending approval of the exact bytes.

## Publishing a canonical fixture

1. Establish the native recorder's correctness from named ROM/disassembly
   semantics, behavioral and unit tests, and independent review. Treat existing
   fixture vectors and Lua parity as optional corroboration.
2. Capture with the unchanged reviewed native implementation into scratch.
3. Record literal SHA-256 digests, byte lengths, metadata versions, segment
   inventories, row/event counts, ordering, ranges, and the named cause of every
   byte-level delta. Stop on any unexplained delta.
4. Obtain explicit user approval for those exact candidate bytes and reported
   deltas, then install the native output byte-for-byte with no hand edits.
5. Re-run native gates and repository fixture guards, then measure and record
   replay-frontier movement.

Publication tests assert the frozen literal evidence; they never rerun capture
to derive expectations. Until the exact-byte approval in Step 4, committed
fixtures remain read-only ground truth.

## The differential gates

Each gate captures with this harness and compares against a committed fixture:
`physics.csv`, `aux_state.jsonl` and `run_manifest.json` by raw sha256 with **zero
normalization**, and `metadata.json` line-for-line with only `recording_date` and
an exactly-pinned version line permitted to differ. Fixtures are decompressed into
the test's temp directory and hashed there — the gates never modify them.

These gates provide strong regression and cross-implementation evidence, but
they do not let the recorder certify a newly proposed fixture. Treat a
pre-publication gate failure as a defect in the recorder or its proposed
contract, never as a reason to relax the comparison or silently replace a
fixture.

## S2/S3K native audio observer gates

These gates run against a separately built and installed GPGX core carrying the
audio observer; see
[`native/gpgx-audio-observer/README.md`](native/gpgx-audio-observer/README.md)
for how to build and install one. Supply the reviewed ROMs and complete BK2s by
absolute path; the capability fixture rejects the wrong movie name, SHA-256, or
row count before opening the core.

```bash
export BIZHAWK_HOME=/absolute/observer-install
export OPENGGF_GPGX_Z80_CAPABILITY=1
export S2_ROM_PATH=/absolute/sonic2-rev01.gen
export S2_BK2_PATH=/absolute/sonic-2-sonic-tails-complete-emeralds.bk2
export S3K_ROM_PATH=/absolute/sonic3k-locked-on.gen
export S3K_BK2_PATH=/absolute/s3k-knuckles-complete-superemeralds.bk2
./test.sh --filter GpgxZ80AudioCapabilityTests --jobs 1
```

Add `OPENGGF_GPGX_Z80_PERFORMANCE=1` for the bounded three-lane performance
gate, or `OPENGGF_GPGX_Z80_FULL_RUN=1` for duplicate complete-movie event
digests. These gates stream aggregates only. They do not publish ROM, movie,
core, or reconstructive event payloads.

The streaming `CaptureFrame(..., consumer)` overload validates and projects the
frame transactionally while reusing its exact-count drain buffer; it does not
retain a `LastCapture`. Call `CaptureCanonicalFrame(...)` when the immutable raw
events, begin-ordered services, snapshots, reset lifecycle, and projected chip
writes must remain available after the synchronous consumer boundary.

At a complete-movie cutoff, call `CaptureCutoffFrontier()` before cleanup. The
immutable frontier preserves the outer-to-inner open stack, completed
descendants withheld in global begin order, their exact owned chip/snapshot
data, YM latches, and arm epoch. Record the normalized terminal Z80 state with
it, then call the internal cutoff cleanup. Task 9 must serialize this as a
canonical store/comparator record; `DiscardCutoffState()` is cleanup only and
must never stand in for terminal semantic publication.

## Specs

`docs/` holds the byte-level porting contracts — RAM maps, format strings,
emission order, profile predicates, publication and manifest layout, per-fixture
permitted deltas:

| Game | Specs |
|---|---|
| S1 | `s1-trace-recorder-behavior.md`, `s1-complete-run-behavior.md`, `s1-run-mode-behavior.md` |
| S2 | `s2-trace-recorder-behavior.md`, `s2-run-mode-behavior.md` (§11 = complete-run) |
| S3K standard | `s3k-trace-recorder-behavior.md`, `s3k-aux-events.md`, `s3k-profiles-and-hooks.md` |
| S3K complete-run | `s3k-complete-run-behavior.md`, `s3k-completerun-profiles.md`, `s3k-run-publication.md` |

Where sources disagree, resolve the behavior against the ROM/disassembly and
update the spec, implementation, or optional Lua corroboration accordingly.

## Layout

```
src/Bk2/          BK2 movie reader (input log, header, sync settings)
src/Bootstrap/    BizHawk installation discovery, ROM identity/SHA-1 validation
src/Core/         GpgxHost — the emulator core wrapper and controller
src/Recording/    Per-game capture runners, CSV/aux/metadata writers, publisher
src/Program.cs    CLI entry point and per-game dispatch
tests/            Dependency-free console runner: TestMain (registry, test
                  metadata), TestOptions (CLI), TestRunner (scheduling and
                  buffered output), TestConsoleRouter, TestTimings,
                  TestScratch, AssertEx
.scratch/         Per-test capture scratch, created and deleted per gate
docs/             Byte-level porting specs
fixtures/         Small synthetic inputs for unit tests
```

## Contributing

Read the [root agent guidance](../CLAUDE.md) before changing anything here — it
carries the constraints that are expensive to discover by trial: the owning
`.csproj` source lists and production project reference, the test registry that silently drops
unregistered classes, the ignored dependency/build roots that must not receive
source files, and which kinds of test cannot run beside anything else.

## S1 ending initialization observations

On S1 World REV01, run-mode `--initialization-timing` records resumable
ending and credits loads in the existing initialization
companion and includes S1 terminal lag admission. See
[the S1 capture guide](../docs/capture-s1.md#ending-initialization-timing) for
source identity, callback guards, publication requirements and bounded limits.
`test.sh --filter S1InitializationTimingObserver --jobs 1` exercises phase
ordering, cold-bootstrap exclusion, rejection paths, retail source vectors
and all fixed instruction opcodes; supply the original `S1_ROM_PATH` for the
last two controls. These units do not substitute for a native full-run capture.

## Stock S2 level initialization observations

Pass `--initialization-timing` with `--run-id` on a full stock S2 REV01
movie to record level loads after bootstrap. The [V5 companion](../docs/trace-v5.md)
contains only the phase identities and ordered hold, interrupt and resume
events. Use `--compress` for publication. Keep the original movie and compare
the other streams independently before installing a new companion.

The observer follows the masked title-art prefix, tile decode, map and
palette load, setup, placement and the first object pass. Sonic and CPU Tails
can submit separate art jobs. Sprite assembly and animated art also have
separate returns. An interrupt between them can publish the new sprite table.
Wet service instead selects the current palette. Neither service drains the
DMA queue. Competition, submerged service, a pending H-int transfer and
unverified interrupt cuts stop the recording. The ordinary title loop and
tile upload waits remain under their existing owners.
