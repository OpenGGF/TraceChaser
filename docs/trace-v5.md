# Trace schema v5

TraceChaser supports one live contract: `trace_schema: 5`. Older traces are not
an input compatibility promise. Recorder provenance is opaque; it never selects
parser or replay behavior.

## Fleet members

A level/special-stage member contains `metadata.json`, a physics CSV (plain or
deterministic gzip), and optional auxiliary/timing streams permitted by its
profile. Named runs add `run_manifest.json` and ordered segment directories.
Plain and gzipped files may not both represent the same logical member.

The `game` field of metadata and run manifests is one of `s1`, `s2`, `s3k` or
`scd` (Sonic CD stages, which use the ordinary level row layout).

Current native provenance is:

```json
{
  "recorder": "native-bizhawk-headless",
  "recorder_version": "3.0",
  "trace_schema": 5
}
```

`lua_script_version`, `csv_version`, `ss_csv_version`,
`hardware_timing_schema`, and `run_schema` were removed. They were not renamed
and must not appear in a v5 envelope.

## Rows and sidecars

Ordinary level physics has exactly 42 columns, covering frame/input/camera,
clocks, and symmetric player/sidekick state including animation and mapping
frames. S1, S2, and S3K special stages use their game-owned exact 14-, 48-, and
20-column shapes respectively. Numeric interpretation is field-specific; do
not normalize by guessing from appearance.

Auxiliary JSONL is comparison data. When a consumer requires frame-keyed
events, validate with `--require-frame-keyed-auxiliary`.

S3K complete-run level segments that observe a partial object pass advertise
`partial_object_pass` in `aux_schema_extras`. The auxiliary event uses
integer `frame`, `partial_frame`, and `vint_return_pc` fields. It pairs the
immediately preceding partial row with the completed sample of the same
level iteration. The next row advances V-int and lag once and holds the level
clock. The recorder verifies routine zero, a saved return PC in the audited
sprite scaler, and completion of the interrupted loop. The consumer uses the
completed gameplay sample for comparison and retains both raw rows for timing.
See [S3K complete-run behavior](../bizhawk-headless/docs/s3k-complete-run-behavior.md).

Hardware timing records scheduling outcomes only. The supported work kinds are
Kosinski module queue, direct Kosinski decompression queue, and the S1 Nemesis
PLC queue at their allowed service boundaries. Frame bounds, monotonic order,
contiguous ordinals, and `sha256:` submission fingerprints are mandatory.
Timing never supplies gameplay values or creates work.

Full named stock S2 REV01 runs may opt into the existing run-root
`initialization_timing.jsonl.gz`. After the masked `display_clear` prefix,
the recorder observes `level_data_decode`, `level_setup`, `initial_placement`,
`initial_objects` and `initial_presentation`. Each prepared operation has its
own ordinal and ROM fingerprint. Phase names can repeat within a load. Map
palette installation precedes background setup, each live slot dispatch
precedes its player art commitment if present, and sprite assembly precedes
animated art. No player data, queue payload or palette bytes are recorded.
Raw movie rows use
the same physical coordinate as the manifest, including its gaps. A native
zero-routine entry is recorded as `vint_0`. The observer emits only matching
phase identity and ordered hold/service/resume observations. The initial
bootstrap is excluded.

S3K uses a separate run-root `special_stage_initialization_timing.jsonl.gz`
for special-stage setup. It uses the same `load_phase_timing` fields and
absolute physical input rows. Visit ordinals start at one independently of
Level loads. If present, the companion must cover every special-stage
visit in manifest order. The run must name a movie in `source_bk2`.
The validator checks each installed special-stage member against that
movie name, the visit's movie offset and its consecutive
physics rows. Each `special_stage_setup` holds for zero or more
consecutive rows and resumes on the request row. On the next row,
`special_stage_entry_tail` resumes after at most one `vint_0` event.
Both phases must fall inside the visit and keep a stable fingerprint
within each phase. The validator accepts either plain or compressed
output and rejects a second copy. See the [native recorder](capture-s3k.md)
for the request and service boundaries.

Sonic CD stage traces may carry `vint_service_timing.jsonl`: one
`{"event":"vint_not_serviced","raw_frame":N}` per trace row whose VBlank
produced no observed V-INT entry, empty when none did. Only `scd` declares it;
each event must be on a row that repeats the previous row's
`gameplay_frame_counter`. Absence means "not observed", not "none lost".

Run manifests own ordered `segments`, `transitions`, and
`dynamic_art_gap_transitions` arrays. Member order is semantic, segment
directories must agree with their metadata, and every run includes the gap
array even when empty.

A transition may carry `gap_admission_runs` (main-loop admission per gap row)
and, from the S3K recorder, `gap_unserviced_vint_runs` over the same rows
(whether the frame's V-int reached `V_int_run_count`). Both are run lengths
that alternate from the ordinary outcome (admitted, serviced) and never row
indices. An unserviced row must be unadmitted. Absence of the V-int field means
"not observed", and consumers treat every unadmitted row as serviced.

The player dynamic-art journal records `submitted`, `completed`, and, for the
Sonic 2 DMA queue, `discarded` phases. A discard retires the outstanding transfer
at the verified ROM queue-clear callback. It retains the original transfer ID,
submission origin, owner, mapping frame and request descriptors. These requests
describe the work removed from the queue. `completed` records work serviced by
the native draw-art transfer routine. Discards and completions use the same
ledger and ordering rules in auxiliary rows and run gaps, with distinct
ROM callback sites for each phase. This is a schema 5 comparison event.

## Executable contract

`contracts/v5/manifest.json` inventories accept/reject fixtures, exact stored
identity, covered rules, expected diagnostics, consumer entry points, and
normalized semantics. It includes real deterministic gzip and collection/order
faults. Validate it with:

```bash
python3 traces/validate_v5_conformance.py contracts/v5
```

To prove reproducibility, generate into a new external directory and compare
the resulting tree byte-for-byte with `contracts/v5`; never regenerate over the
committed authority.

### S3K ordinary module-step hold

An S3K level member in the `complete_run` profile may contain a
`s3k_level_loop_module_hold` event in its hardware timing stream.
It contains `event`, the held physical `raw_frame`, and the
`vint_return_pc` shared with the native partial-pass observer.
The object scan can resume at the entry to `Obj_DashDust` (`$18B3E`),
the slot advance (`$1AB04`) or its return instruction (`$1AB0C`).
All three require the live `Process_Sprites`
call. Other audited returns are `$4EA5E` during block lookup in
`sub_4EA4A` and `$5502C` in the screen-event palette scan.
The two contiguous rows hold
the gameplay clock and advance VInt and lag once. The preceding
row starts the represented ordinary level iteration. An event comes
before any readiness edges on its row and does not name a job.
