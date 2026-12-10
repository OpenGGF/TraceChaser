using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace OpenGGF.BizHawk.Headless
{
    /// <summary>
    /// One finished run segment as it appears in run_manifest.json (Lua
    /// segments_done entry), shared by the S1 and S2 run recorders. The
    /// Lua-side per-segment row-count field is `rows`, emitted under the
    /// JSON key "trace_frame_count". Special-stage entries carry a
    /// special_stage_index and hardcode zone_id/act to 0.
    /// </summary>
    public sealed class RunManifestSegment
    {
        public const string LevelKind = "level";
        public const string SpecialStageKind = "special_stage";

        /// <summary>
        /// S3K-only third kind: gumball / pachinko / slots run under the
        /// ordinary level Game_mode family with zone ids 0x13-0x15, so they
        /// arm, record and finalize through the level path and differ only
        /// in kind / trace_profile / the bonus_stage_type extra
        /// (docs/s3k-complete-run-behavior.md §5.4). S1 and S2 never
        /// produce it.
        /// </summary>
        public const string BonusStageKind = "bonus_stage";

        /// <summary>
        /// level_entry_placement_source values: the ROM branch that chose
        /// the player's load position for a level/bonus segment. Observed
        /// ROM state, never a replay selector by itself.
        /// </summary>
        public const string PlacementStartTable = "start_table";
        public const string PlacementStarpostRestore = "starpost_restore";
        public const string PlacementSpecialStageRestore =
            "special_stage_restore";

        public RunManifestSegment(
            string dir,
            string kind,
            string traceProfile,
            int bk2FrameOffset,
            int traceFrameCount,
            int zoneId,
            int act,
            int? specialStageIndex)
            : this(
                dir,
                kind,
                traceProfile,
                bk2FrameOffset,
                traceFrameCount,
                zoneId,
                act,
                specialStageIndex,
                null)
        {
        }

        /// <summary>
        /// S3K overload carrying the bonus_stage_type extra. The optional
        /// extras stay mutually exclusive by kind — a bonus_stage entry
        /// renders bonus_stage_type, a special_stage entry renders
        /// special_stage_index, a level entry renders neither — so the S1
        /// and S2 emitters, which never produce
        /// <see cref="BonusStageKind"/>, are byte-unaffected.
        /// </summary>
        public RunManifestSegment(
            string dir,
            string kind,
            string traceProfile,
            int bk2FrameOffset,
            int traceFrameCount,
            int zoneId,
            int act,
            int? specialStageIndex,
            string bonusStageType)
        {
            if (dir == null)
            {
                throw new ArgumentNullException("dir");
            }
            if (kind == null)
            {
                throw new ArgumentNullException("kind");
            }
            if (traceProfile == null)
            {
                throw new ArgumentNullException("traceProfile");
            }
            Dir = dir;
            Kind = kind;
            TraceProfile = traceProfile;
            Bk2FrameOffset = bk2FrameOffset;
            TraceFrameCount = traceFrameCount;
            ZoneId = zoneId;
            Act = act;
            SpecialStageIndex = specialStageIndex;
            BonusStageType = bonusStageType;
        }

        public string Dir { get; private set; }
        public string Kind { get; private set; }
        public string TraceProfile { get; private set; }
        public int Bk2FrameOffset { get; private set; }
        public int TraceFrameCount { get; private set; }
        public int ZoneId { get; private set; }
        public int Act { get; private set; }
        public int? SpecialStageIndex { get; private set; }

        /// <summary>
        /// gumball / pachinko / slots for a <see cref="BonusStageKind"/>
        /// entry; null everywhere else. Emitted in the same trailing slot
        /// as <see cref="SpecialStageIndex"/>.
        /// </summary>
        public string BonusStageType { get; private set; }
        public IList<DynamicArtTransferDescriptor> DynamicArtInitialLedger
        {
            get;
            set;
        }
        public string DynamicArtInitialLedgerFingerprint { get; set; }
    }

    /// <summary>
    /// One recorded segment transition (Lua transitions_done entry), shared
    /// by the S1 and S2 run recorders. The optional RAM-sourced fields are
    /// emitted iff they were RECORDED for the transition kind, never keyed
    /// on the value: in Lua, 0 is truthy, so a sampled 0 (e.g.
    /// emeralds_before on the first detour) still renders. S2
    /// starpost_special records set the five *_before-side fields; S1
    /// giant_ring records set only rings_before / emeralds_before (S1 has no
    /// starpost machinery); stage_exit records set only rings_after /
    /// emeralds_after on both games. The S2 v9.13-s2 reload kinds
    /// (s2-run-mode-behavior.md §11.2) set rings/emeralds before+after, and
    /// death_restart additionally saved_x/y_pos + last_star_post_hit;
    /// neither sets special_bonus_entry_flag.
    /// </summary>
    public sealed class RunManifestTransition
    {
        public const string StarpostSpecialKind = "starpost_special";

        /// <summary>
        /// S3K-only: pushed at the level arm gate when the zone being armed
        /// is a bonus zone (docs/s3k-complete-run-behavior.md §7.2). Not
        /// S2's "starpost_special", which names the special-stage entry.
        /// </summary>
        public const string StarpostBonusKind = "starpost_bonus";
        public const string GiantRingKind = "giant_ring";
        public const string StageExitKind = "stage_exit";
        public const string DeathRestartKind = "death_restart";
        public const string LevelAdvanceKind = "level_advance";

        public RunManifestTransition(
            int fromSegment,
            int toSegment,
            string entryKind,
            int modeChangeBk2Frame)
        {
            if (entryKind == null)
            {
                throw new ArgumentNullException("entryKind");
            }
            FromSegment = fromSegment;
            ToSegment = toSegment;
            EntryKind = entryKind;
            ModeChangeBk2Frame = modeChangeBk2Frame;
        }

        public int FromSegment { get; private set; }
        public int ToSegment { get; private set; }
        public string EntryKind { get; private set; }
        public int ModeChangeBk2Frame { get; private set; }
        public int? SpecialBonusEntryFlag { get; set; }
        public int? SavedXPos { get; set; }
        public int? SavedYPos { get; set; }
        public int? LastStarPostHit { get; set; }
        public int? RingsBefore { get; set; }
        public int? RingsAfter { get; set; }
        public int? EmeraldsBefore { get; set; }
        public int? EmeraldsAfter { get; set; }

        /// <summary>
        /// Contract-1 main-loop admission census for the movie rows strictly
        /// between the source segment's last recorded row and the destination
        /// segment's first recorded row — the rows a run capture arms no
        /// segment over and therefore records nowhere else.
        ///
        /// <para>Run-length encoded, alternating, starting with a NON-lag run
        /// (a leading 0 when the gap opens lagged), so the list sums to the
        /// manifest-derivable gap length. Each entry counts physical emulator
        /// frames on which the ROM's main loop did (even index) or did not
        /// (odd index) run — BizHawk's <c>IInputPollable.IsLagFrame</c>,
        /// which coincides with the ROM's own <c>Vint_Lag</c> classification
        /// by construction: <c>Vint_Lag</c> never calls <c>ReadJoypads</c>
        /// (s2.asm:481-484, 501, 529-583) while the routines <c>WaitForVint</c>
        /// dispatches do (e.g. <c>Vint_TitleCard</c>, s2.asm:1005-1008).</para>
        ///
        /// <para>This carries one bit per physical frame — whether the main
        /// loop ran — and no position, speed, object state, or any other
        /// gameplay or comparison value. It is a scheduling outcome under
        /// contract 1 of the cross-game hardware-timing contract, and it
        /// stores run LENGTHS, never a movie frame index.</para>
        /// </summary>
        public IList<int> GapAdmissionRuns { get; set; }

        /// <summary>
        /// <para>Optional companion to <see cref="GapAdmissionRuns"/> over the
        /// same movie rows: whether the frame's V-blank interrupt reached the
        /// handler's run counter at all, run-length encoded and alternating from
        /// serviced (even index) to unserviced (odd index). S3K's
        /// <c>VInt</c> increments <c>V_int_run_count</c> on every completed
        /// dispatch, lag included (sonic3k.asm:532-561); a row on
        /// which it did not advance had its interrupt masked for the whole
        /// V-blank, as around <c>j_LevelSetup</c> in
        /// <c>SpecialStage_Results</c> (sonic3k.asm:63224-63226).</para>
        ///
        /// <para>One bit per physical frame, only counts. It carries no
        /// counter value, position, speed or object state.</para>
        /// </summary>
        public IList<int> GapUnservicedVintRuns { get; set; }
    }

    /// <summary>
    /// Shared byte-exact core of the Lua run-mode run_manifest.json
    /// emitters (s2_trace_recorder.lua write_run_manifest L998-1061;
    /// s1_complete_run_recorder.lua write_run_manifest L785-849). The two
    /// recorders share one structural layout; the per-game deltas are
    /// literals, quoting, and the S1-only nullable
    /// expected_movie_end_mode field, injected by the thin
    /// <see cref="S1RunManifestWriter"/> / <see cref="S2RunManifestWriter"/>
    /// front-ends: the game name, the inline rom_checksum, whether the
    /// run_id line may be absent
    /// (S1: emitted iff OGGF_TRACE_RUN_ID was set; S2: always present), and
    /// whether source_bk2 is rendered with Lua %q (S1) or the shared
    /// json_escape helper (S2), and whether expected_movie_end_mode is
    /// present (S1 true movie completion only; S2 omits it). The optional
    /// transition fields keep one
    /// fixed order — the S2 superset — of which S1 records only the last
    /// four, so both games' emission orders are preserved verbatim.
    /// </summary>
    public static class RunManifestWriter
    {
        public static string Format(
            string game,
            string runId,
            string sourceBk2,
            bool sourceBk2LuaQuoted,
            string romChecksum,
            string expectedMovieEndMode,
            IList<RunManifestSegment> segments,
            IList<RunManifestTransition> transitions)
        {
            return Format(
                game, runId, sourceBk2, sourceBk2LuaQuoted, romChecksum,
                expectedMovieEndMode, segments, transitions,
                null);
        }

        public static string Format(
            string game,
            string runId,
            string sourceBk2,
            bool sourceBk2LuaQuoted,
            string romChecksum,
            string expectedMovieEndMode,
            IList<RunManifestSegment> segments,
            IList<RunManifestTransition> transitions,
            IList<DynamicArtGapTransition> dynamicArtGapTransitions,
            IList<int> terminalAdmissionRuns = null)
        {
            if (game == null)
            {
                throw new ArgumentNullException("game");
            }
            if (sourceBk2 == null)
            {
                throw new ArgumentNullException("sourceBk2");
            }
            if (romChecksum == null)
            {
                throw new ArgumentNullException("romChecksum");
            }
            if (segments == null)
            {
                throw new ArgumentNullException("segments");
            }
            if (transitions == null)
            {
                throw new ArgumentNullException("transitions");
            }

            var json = new StringBuilder(1024);
            json.Append("{\n");
            json.Append("  \"game\": \"").Append(game).Append("\",\n");
            if (runId != null)
            {
                json.Append("  \"run_id\": ").Append(LuaQ(runId))
                    .Append(",\n");
            }
            if (sourceBk2LuaQuoted)
            {
                json.Append("  \"source_bk2\": ").Append(LuaQ(sourceBk2))
                    .Append(",\n");
            }
            else
            {
                json.Append("  \"source_bk2\": \"")
                    .Append(JsonEscape(sourceBk2)).Append("\",\n");
            }
            json.Append("  \"rom_checksum\": \"").Append(romChecksum)
                .Append("\",\n");
            TraceContract.AppendNativeEnvelope(json);
            if (expectedMovieEndMode != null)
            {
                json.Append("  \"expected_movie_end_mode\": \"")
                    .Append(expectedMovieEndMode).Append("\",\n");
            }
            if (terminalAdmissionRuns != null)
            {
                json.Append("  \"terminal_admission_runs\": [");
                for (int i = 0; i < terminalAdmissionRuns.Count; i++)
                {
                    if (i != 0) json.Append(',');
                    json.Append(Dec(terminalAdmissionRuns[i]));
                }
                json.Append("],\n");
            }
            json.Append("  \"segments\": [\n");
            for (var index = 0; index < segments.Count; index++)
            {
                RunManifestSegment segment = segments[index];
                json.Append("    {\"dir\": ").Append(LuaQ(segment.Dir));
                json.Append(", \"kind\": ").Append(LuaQ(segment.Kind));
                json.Append(", \"trace_profile\": ")
                    .Append(LuaQ(segment.TraceProfile));
                json.Append(", \"bk2_frame_offset\": ")
                    .Append(Dec(segment.Bk2FrameOffset));
                json.Append(", \"trace_frame_count\": ")
                    .Append(Dec(segment.TraceFrameCount));
                json.Append(", \"zone_id\": ").Append(Dec(segment.ZoneId));
                json.Append(", \"act\": ").Append(Dec(segment.Act));
                // Lua write_run_manifest's if/elseif on s.kind (S3K L1494,
                // S1/S2 special-stage-only): exactly one optional extra,
                // appended last, chosen by kind and never by which field
                // happens to be populated.
                if (segment.Kind == RunManifestSegment.BonusStageKind)
                {
                    json.Append(", \"bonus_stage_type\": ")
                        .Append(LuaQ(segment.BonusStageType ?? string.Empty));
                }
                else if (segment.Kind == RunManifestSegment.SpecialStageKind)
                {
                    json.Append(", \"special_stage_index\": ")
                        .Append(Dec(segment.SpecialStageIndex ?? 0));
                }
                if (segment.DynamicArtInitialLedger != null)
                {
                    json.Append(", \"dynamic_art_initial_ledger_descriptors\": [");
                    for (int descriptorIndex = 0;
                        descriptorIndex < segment.DynamicArtInitialLedger.Count;
                        descriptorIndex++)
                    {
                        if (descriptorIndex != 0) json.Append(',');
                        segment.DynamicArtInitialLedger[descriptorIndex]
                            .AppendJson(json);
                    }
                    json.Append("], \"dynamic_art_initial_ledger_fingerprint\": \"")
                        .Append(segment.DynamicArtInitialLedgerFingerprint)
                        .Append('"');
                }
                json.Append('}');
                if (index < segments.Count - 1)
                {
                    json.Append(',');
                }
                json.Append('\n');
            }
            json.Append("  ],\n");
            json.Append("  \"transitions\": [\n");
            for (var index = 0; index < transitions.Count; index++)
            {
                RunManifestTransition tx = transitions[index];
                json.Append("    {\"from_segment\": ")
                    .Append(Dec(tx.FromSegment));
                json.Append(", \"to_segment\": ").Append(Dec(tx.ToSegment));
                json.Append(", \"entry_kind\": ").Append(LuaQ(tx.EntryKind));
                json.Append(", \"mode_change_bk2_frame\": ")
                    .Append(Dec(tx.ModeChangeBk2Frame));
                AppendOptional(json, "special_bonus_entry_flag",
                    tx.SpecialBonusEntryFlag);
                AppendOptional(json, "saved_x_pos", tx.SavedXPos);
                AppendOptional(json, "saved_y_pos", tx.SavedYPos);
                AppendOptional(json, "last_star_post_hit", tx.LastStarPostHit);
                AppendOptional(json, "rings_before", tx.RingsBefore);
                AppendOptional(json, "rings_after", tx.RingsAfter);
                AppendOptional(json, "emeralds_before", tx.EmeraldsBefore);
                AppendOptional(json, "emeralds_after", tx.EmeraldsAfter);
                if (tx.GapAdmissionRuns != null)
                {
                    json.Append(", \"gap_admission_runs\": [");
                    for (int runIndex = 0;
                        runIndex < tx.GapAdmissionRuns.Count;
                        runIndex++)
                    {
                        if (runIndex != 0)
                        {
                            json.Append(',');
                        }
                        json.Append(Dec(tx.GapAdmissionRuns[runIndex]));
                    }
                    json.Append(']');
                }
                if (tx.GapUnservicedVintRuns != null)
                {
                    json.Append(", \"gap_unserviced_vint_runs\": [");
                    for (int runIndex = 0;
                        runIndex < tx.GapUnservicedVintRuns.Count;
                        runIndex++)
                    {
                        if (runIndex != 0)
                        {
                            json.Append(',');
                        }
                        json.Append(Dec(tx.GapUnservicedVintRuns[runIndex]));
                    }
                    json.Append(']');
                }
                json.Append('}');
                if (index < transitions.Count - 1)
                {
                    json.Append(',');
                }
                json.Append('\n');
            }
            json.Append("  ],\n  \"dynamic_art_gap_transitions\": [\n");
            IList<DynamicArtGapTransition> gapTransitions =
                dynamicArtGapTransitions
                    ?? new List<DynamicArtGapTransition>();
            for (int index = 0;
                    index < gapTransitions.Count;
                    index++)
            {
                json.Append("    ")
                    .Append(gapTransitions[index].Format());
                if (index < gapTransitions.Count - 1)
                {
                    json.Append(',');
                }
                json.Append('\n');
            }
            json.Append("  ]");
            json.Append("\n}\n");
            return json.ToString();
        }

        private static void AppendOptional(
            StringBuilder json,
            string name,
            int? value)
        {
            if (value.HasValue)
            {
                json.Append(", \"").Append(name).Append("\": ")
                    .Append(Dec(value.Value));
            }
        }

        /// <summary>
        /// Lua string.format %q: double-quoted with backslash-escaped
        /// quote/backslash; an embedded newline renders as a backslash
        /// followed by a literal newline, CR as \r and NUL as \0. Run-mode
        /// strings are plain identifiers in practice, but the escaping is
        /// ported faithfully.
        /// </summary>
        public static string LuaQ(string value)
        {
            if (value == null)
            {
                throw new ArgumentNullException("value");
            }
            var quoted = new StringBuilder(value.Length + 2);
            quoted.Append('"');
            foreach (char item in value)
            {
                switch (item)
                {
                    case '"':
                        quoted.Append("\\\"");
                        break;
                    case '\\':
                        quoted.Append("\\\\");
                        break;
                    case '\n':
                        quoted.Append("\\\n");
                        break;
                    case '\r':
                        quoted.Append("\\r");
                        break;
                    case '\0':
                        quoted.Append("\\0");
                        break;
                    default:
                        quoted.Append(item);
                        break;
                }
            }
            quoted.Append('"');
            return quoted.ToString();
        }

        /// <summary>
        /// json_escape (oggf_trace_common.lua): backslash then quote, no
        /// surrounding quotes.
        /// </summary>
        public static string JsonEscape(string value)
        {
            if (value == null)
            {
                throw new ArgumentNullException("value");
            }
            return value
                .Replace("\\", "\\\\")
                .Replace("\"", "\\\"");
        }

        private static string Dec(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>
    /// Contract-1 gap census shared by the S2 and S3K run recorders: for every
    /// transition, the main-loop admission outcome of each movie row strictly
    /// between the source segment's last recorded row and the destination
    /// segment's first recorded row, run-length encoded and alternating from
    /// non-lag. Only counts leave here, never a row index. Transitions whose
    /// span is not covered by the admission record keep no census.
    /// </summary>
    public static class GapAdmissionCensus
    {
        public static void Attach(
            IList<RunManifestSegment> segments,
            IList<RunManifestTransition> transitions,
            IList<bool> physicalLag)
        {
            foreach (RunManifestTransition tx in transitions)
            {
                if (tx.FromSegment < 0 || tx.ToSegment < 0
                    || tx.FromSegment >= segments.Count
                    || tx.ToSegment >= segments.Count)
                {
                    continue;
                }
                RunManifestSegment from = segments[tx.FromSegment];
                RunManifestSegment to = segments[tx.ToSegment];
                int start = from.Bk2FrameOffset + from.TraceFrameCount;
                int end = to.Bk2FrameOffset;
                if (start < 0 || end < start || end > physicalLag.Count)
                {
                    continue;
                }
                tx.GapAdmissionRuns = Encode(physicalLag, start, end);
            }
        }

        /// <summary>
        /// Attaches the unserviced-V-int companion over exactly the span the
        /// admission census covers. A row without a V-int is necessarily
        /// unadmitted; any other combination is rejected rather than encoded.
        /// </summary>
        public static void AttachUnservicedVint(
            IList<RunManifestTransition> transitions,
            IList<RunManifestSegment> segments,
            IList<bool> physicalLag,
            IList<bool> physicalVintUnserviced)
        {
            if (physicalVintUnserviced == null
                || physicalVintUnserviced.Count != physicalLag.Count)
                throw new ArgumentException("V-int census must cover every physical row");
            foreach (RunManifestTransition tx in transitions)
            {
                if (tx.GapAdmissionRuns == null) continue;
                RunManifestSegment from = segments[tx.FromSegment];
                RunManifestSegment to = segments[tx.ToSegment];
                int start = from.Bk2FrameOffset + from.TraceFrameCount;
                int end = to.Bk2FrameOffset;
                for (int row = start; row < end; row++)
                {
                    if (physicalVintUnserviced[row] && !physicalLag[row])
                        throw new InvalidDataException(
                            "movie row " + row + " admitted the main loop without a V-int");
                }
                tx.GapUnservicedVintRuns = Encode(physicalVintUnserviced, start, end);
            }
        }

        public static IList<int> Encode(IList<bool> physicalLag, int start, int end)
        {
            if (physicalLag == null || start < 0 || end < start || end > physicalLag.Count)
                throw new ArgumentOutOfRangeException("invalid admission census range");
            var runs = new List<int>();
            bool expectedLag = false;
            int length = 0;
            for (int row = start; row < end; row++)
            {
                if (physicalLag[row] == expectedLag) { length++; continue; }
                runs.Add(length); expectedLag = !expectedLag; length = 1;
            }
            runs.Add(length);
            return runs;
        }
    }
}
