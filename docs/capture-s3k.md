# Capture Sonic 3 & Knuckles

Use the [native headless workflow](native-headless.md) with the locked-on S3&K
ROM (SHA-1 `CFBF98C36C776677290A872547AC47C53D2761D6`).

## Standard capture profiles

`gameplay_unlock` is the general default. `aiz_end_to_end` owns the reviewed AIZ
arming/tail semantics, while `level_gated_reset_aware` discards earlier level
attempts and publishes the selected completed capture. Choose the semantic
profile before recording; do not rename arbitrary profile strings into support.

```bash
"$TRACECHASER_ROOT/bizhawk-headless/run.sh" \
  --tracechaser-root "$TRACECHASER_ROOT" \
  --input-repository-root "$INPUT_REPOSITORY_ROOT" \
  --fixture-root "$FIXTURE_ROOT" \
  --mode trace --rom /absolute/roms/sonic3k-locked-on.gen \
  --movie /absolute/movies/s3k-aiz.bk2 \
  --trace-profile aiz_end_to_end \
  --load-queue-state \
  --output /absolute/scratch/s3k-aiz
```

S3K standard output includes `hardware_timing.jsonl`. Load-queue state is an
explicit capture capability, not an engine-state replacement.

## Complete game and detours

Use `--trace-profile complete_run` for an unnamed segment collection or
`--run-id NAME` for a named manifest. The recorder follows levels, bonus stages,
and special stages in one movie and publishes all discovered members as one
no-replace transaction.

When a named or detour manifest is emitted after every original BK2 input
row has advanced the core, it includes `expected_movie_end_mode` sampled from
the final frame's `Game_mode` RAM byte (`$F600`), before segment finalization.
The supported observations are `level` (`$0C` / PreLevel `$8C`) and
`title_screen` (`$04`). The ROM's `GameLoop` / `GameModes` dispatcher
(`sonic3k.asm:433-467`) distinguishes Save Screen `$4C` from Level; the
segmentation low-nibble family is not an endpoint classifier. Other modes
leave the optional field absent. Any effective-movie-length override also
leaves it absent, including an override equal to the real input count.

This observation authenticates the mode at original input exhaustion only.
`complete_run`, a movie name, and an observed `level` endpoint do not establish
campaign completion. Recorder correctness and independent review still precede
authoritative fixture use; existing manifests are never filled in by hand.

Complete-run level and bonus metadata also carry
`level_entry_placement_source`: which block the ROM used to place the player
for that segment's own load. `Get_LevelSizeStart` (`loc_1BE46`,
`sonic3k.asm:38186-38192`) reads the start table when `Last_star_post_hit`
(`$FE2A`) is clear (`start_table`). Otherwise `Load_Starpost_Settings` restores
the `Saved_*` block (`starpost_restore`: star posts, scripted checkpoints such
as AIZ1 `loc_1C522`, and every bonus-stage exit) or, when
`Special_bonus_entry_flag` (`$FE48`) is set, the `Saved2_*` block
(`special_stage_restore`, `loc_2D2C2`: both special-stage result exits,
`sonic3k.asm:12154-12157` and `loc_9D02` 12709-12712, and leaving the HPZ
arena). The value names the placement block only: `start_table` does not mean an
intro plays (a bonus-stage load skips it in `SpawnLevelMainSprites`).

Both bytes are latched at the first `Game_mode` `$8C` frame of each load:
`Level:` sets bit 7 before its fade (`sonic3k.asm:7536-7561`), and the load later
clears the flag (`sonic3k.asm:61836`) and masks the `$80` a star-post-less
special-stage return carries (`sonic3k.asm:7913`). The field describes the load
that preceded the segment's arm, not later death reloads inside the segment.
An absent key means unknown: either no load of the arming zone was observed
since the previous arm, or the fixture predates the field. Special-stage
metadata never carries it. It is observed ROM state for consumers that take the
same branch; it selects nothing in the recorder.

The same observation also publishes `last_star_post_hit`: the raw
`Last_star_post_hit` byte the load read, as a decimal integer immediately after
the source. Bit 7 is kept, so a special-stage return shows the results screen's
`$80` (for example 128 with no star post, 131 after post 3). A bonus-stage exit
shows the star post it restored, which the post keeps hit (`loc_4A024`). The
manifest's `starpost_bonus` `last_star_post_hit` is sampled after bonus entry
zeroes the byte (`loc_2D4CA`) and is not a substitute.

The same observation publishes `level_entry_ram`: the raw restore blocks and
carried counters at that first PreLevel frame, as unsigned integers in a fixed
order. It holds the `Saved_*` block (`sub_2D164`/`Save_Level_Data`, read by
`Load_Starpost_Settings`), the `Saved2_*` block (`Save_Level_Data2`, read by
`loc_2D2C2`), `Special_bonus_entry_flag`, `Life_count`, `Current_special_stage`,
`Extra_life_flags`, `Ring_count`, `Timer`, `Collected_special_ring_array`,
`Respawn_table_keep`, the emerald counts and array, `SK_special_stage_flag`,
and the full 16.16 `Camera_X_pos`/`Camera_Y_pos` longs and their `_P2` pair
(`camera_x_pos`, `camera_y_pos`, `camera_x_pos_p2`, `camera_y_pos_p2`; the low
word is the sub-pixel fraction, which only `Title_Screen` clears).
The same table includes `act3_flag` (byte `$FFEE5E`),
`act3_ring_count` (word `$FFEF5E`) and `act3_timer` (long `$FFEF60`).
These are the separate native LRZ/DEZ continuation bank, not live counters or
Saved/Saved2. The ROM writes them at `loc_63C14` and `loc_7F310`, clears the
flag at `loc_62FE`, then consumes the bank at `loc_59B1C` / `loc_5A49A`.
The first PreLevel latch precedes both consumers; later arming samples cannot
recover the flag or bank. Zero remains an observed zero, and absent fields in
older recordings remain unknown. Schema v5 governs this additive observation;
recorder provenance selects no behavior.
The addresses are checked against the encoded `Save_Level_Data` ($2D176) and
`Save_Level_Data2` ($2D1CC) instructions.

Every manifest transition also carries `gap_admission_runs`, the S2 census
shape: the main-loop admission of each movie row strictly between the source
segment's last recorded row and the destination's first recorded row (the arm
and special-stage entry frames the segmenter records in no segment), run-length
encoded and alternating from non-lag. Plain level-to-level boundaries have no
transition record and therefore no census.

The S3K recorder adds `gap_unserviced_vint_runs` over the same rows: whether
`V_int_run_count` advanced across the frame, run-length encoded and
alternating from serviced. A row with no V-int had its interrupt masked for the
whole V-blank, as around `j_LevelSetup` in `SpecialStage_Results`
(sonic3k.asm:63224-63226). Such a row is always unadmitted; the recorder fails
rather than encode an admitted row without a V-int. The field holds counts only.

```bash
"$TRACECHASER_ROOT/bizhawk-headless/run.sh" \
  --tracechaser-root "$TRACECHASER_ROOT" \
  --input-repository-root "$INPUT_REPOSITORY_ROOT" \
  --fixture-root "$FIXTURE_ROOT" \
  --mode trace --rom /absolute/roms/sonic3k-locked-on.gen \
  --movie /absolute/movies/s3k-complete.bk2 \
  --run-id s3k-reviewed-run \
  --output /absolute/scratch/s3k-complete
```

The native port intentionally rejects environment knobs for hook-only event
families, altered poll windows, or early stopping that it does not model. Use a
Lua probe for investigation rather than weakening publication semantics.

The opt-in `--initialization-timing` capability for S3K complete runs writes a
run-root `initialization_timing.jsonl` stream. Rows use absolute zero-based BK2
indices across segment gaps. It observes ordered `hold`, `resume`, and `vint_0`
outcomes for independently fingerprinted display clear, data decode, setup and
initial assembly. It exports no clocks, CPU state or decoded gameplay values.
The pre-trace seeded bootstrap is excluded: fresh-load hooks arm after the first
represented row, and the first represented fresh load has ordinal one.
Competition rejection remains active before that boundary too.
Unsupported ordinary interrupts or unproved initial-object
service placements fail capture. Gumball's first object operation ends at
the clock read in `Obj_GumballMachine` (`sonic3k.asm:127458-127466`).
A dry service in its `SetUp_ObjAttributes` call stays before that read.
The recorder checks dispatch, live slot, loop position, nested returns
and the instruction boundaries on either side of the read. A wet service
in the same setup or a missing read aborts capture.
For a service after the read, the interrupted machine must still be creating
its children. The saved return path must run through `CreateChild1_Normal`
or its nested `AllocateObjectAfterCurrent` call into the same live reader.
The recorder checks every later dispatched target, including newly placed
children. A callback that uses the RNG cannot precede a pending clock read.
Separate checks cover the wet palette copy and dry cuts in the snake-block
collision, shield and dust routines. Each check validates the interrupted
work and its callers before admitting a service.
A between-callback interruption can also commute to
completed object work only when the saved loop boundary is valid and every
subsequent actual callback, including new children, has a reviewed independent
closure. Unknown callbacks abort the entire staged capture; CPU/slot observations
never enter the timing stream. A cap before any represented rows, during a
represented load or during a provisional callback tail rejects publication.
The same opt-in also writes `initialization_hardware_timing.jsonl`. It mirrors
actual queue completions only while a represented fresh load owns the physical
row and no structural segment exports it. Each event has exactly seven fields:
`event` (`hardware_work_completed`), absolute zero-based `raw_frame`, `boundary`,
`kind`, `ordinal`, `submission_fingerprint`, and the matching `load_ordinal`.
The existing completion observer owns kind, ordinal, fingerprint and service
boundary; no new execute hook or elapsed-work estimate is introduced. The load
ordinal remains associated with its final physical row until frame-end queue
reconciliation, then is cleared. A completion row containing more than one
represented load is rejected rather than attributed to one arbitrarily.
Cold bootstrap and ordinary gaps emit nothing,
and structural rows retain their sole per-segment completion record. An enabled
capture with no eligible completions publishes an empty companion.

The same option writes `special_stage_initialization_timing.jsonl`. Each
special-stage visit has its own ordinal in a sequence independent of Level.
The observer arms on the final white-out interrupt and the start of masked
setup. It retains the unserviced rows until the ROM selects a board. The
fingerprint includes the setup code, selected board, bank and player mode.
Only the fingerprint enters the stream. The `special_stage_setup` phase
resumes on the first routine-`$1C` request. The request and wait entry
must share a row. On the next row, `special_stage_entry_tail` must observe
completion of the requested service, any additional routine-zero service
and the return to the caller. An interrupted capture or an unsupported
order aborts the staging transaction.

All three companions convert the owning host's completed advance count
`N` to absolute input row `N-1`. For the same completion the old interstitial
`bk2_frame` retains `N`; its integer must never be copied as `raw_frame`.
The old `hardware_timing_interstitial.jsonl` bytes and provenance-only frame
positions remain unchanged. They are not repurposed as readiness input.
All three companions share the staging transaction and incomplete-load rejection.
All three are gzip-compressed whenever compression is
enabled, including empty or tiny output below the ordinary payload threshold.
`--no-compress` remains available for diagnostics; use `--compress-threshold 0`
when all other small trace payloads must also be compressed. This capability is under qualification;
its output does not become a canonical fixture without independent review and
explicit approval of the exact native bytes.
