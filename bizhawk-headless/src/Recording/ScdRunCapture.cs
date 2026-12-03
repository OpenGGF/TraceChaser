using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;

namespace OpenGGF.BizHawk.Headless
{
    /// <summary>Observes campaign program boundaries in one power-on BK2 playback.</summary>
    internal static class ScdRunCapture
    {
        private static readonly Encoding Utf8 = new UTF8Encoding(false);

        internal static void Capture(Bk2Movie movie, IGpgxHost host, IScdWordRamReader wordRam,
            ScdTraceInputs inputs, string date, string output, string runId, bool compress,
            IReadOnlyDictionary<string, string> stagePrograms, bool titleRun = false, string residentResultsProgram = null,
            ScdStageLoadInterruptObserver stageLoads = null)
        {
            var segments = new JArray();
            var transitions = new JArray();
            var hardwareTiming = new List<string>();
            int discOrdinal = 0;
            int stageLoadOrdinal = 0;
            var resultsTiming = new List<string>();
            int resultsOrdinal = 0;
            SegmentCapture active = null;
            ScdEndingRunTail ending = null;
            ScdSpecialRunCapture excursion = null;
            int specialIndex = -1;
            bool finishedResults = false;
            ScdTraceStart previousStage = null;
            string stageHeader = null;
            int sourceEnd = -1;
            int warpPeriod = -1;
            bool specialStage = false;
            bool interveningProgram = false;
            bool interveningMmd = false;
            int index = 0;
            using (var observer = new ScdSpecialRunObserver(host))
            using (var title = titleRun ? new ScdTitleRunCapture(host) : null)
            try
            {
                foreach (Bk2Frame input in movie.OpenFrameStream())
                {
                    if (input.Reset || input.Power)
                        throw new InvalidDataException("Sonic CD run movies cannot reset or power cycle.");
                    S1TraceCaptureRunner.ApplyFrame(input, host);
                    stageLoads?.BeginRow(index);
                    host.Advance();
                    ScdTraceCaptureRunner.RequireCompleted(host, index + 1);
                    stageLoads?.EndRow();
                    title?.CloseRow(host, index);
                    ending?.CloseRow(index);

                    var program = observer.CloseRow(host, out bool completedResults, out var fadeTiming,
                        out bool setupLag, out bool setupEnd);
                    if (setupLag || setupEnd)
                    {
                        var fingerprint = ScdDiscWork.ResultsSetupFingerprint(residentResultsProgram ??
                            throw new InvalidDataException("Missing resident SPMM results identity"));
                        if (setupLag) resultsTiming.Add(FormatResultsTiming(index, resultsOrdinal, fingerprint, false));
                        if (setupEnd) resultsTiming.Add(FormatResultsTiming(index, resultsOrdinal++, fingerprint, true));
                    }
                    if (excursion != null && program == ScdSpecialRunObserver.Program.None)
                    {
                        segments.Add(excursion.Finish(inputs, date, compress));
                        excursion = null;
                        sourceEnd = index;
                    }
                    if (program != ScdSpecialRunObserver.Program.None)
                    {
                        bool results = program == ScdSpecialRunObserver.Program.Results;
                        if (excursion == null)
                        {
                            if (active != null || (results ? specialIndex < 0 : !specialStage || specialIndex >= 0)
                                || !(wordRam is IScdProgramRamReader))
                                throw new InvalidDataException("Unexpected special program at BK2 row " + index);
                            if (!results)
                            {
                                specialIndex = S1Ram.U8(host, ScdSpecialRunObserver.CurrentSpecialStage);
                                if (specialIndex > 6) throw new InvalidDataException("Invalid native special stage index.");
                                hardwareTiming.Add(ScdDiscWork.Format(index, discOrdinal++, ScdDiscWork.Role.RunMMD, stagePrograms["SPMM"]));
                            }
                            AddTransition(transitions, segments.Count, results ? "special_results" : "giant_ring", sourceEnd);
                            excursion = new ScdSpecialRunCapture(output, segments.Count, index, specialIndex, results);
                        }
                        excursion.Sample(input, host, (IScdProgramRamReader)wordRam, completedResults, fadeTiming);
                        if (completedResults)
                        {
                            segments.Add(excursion.Finish(inputs, date, compress));
                            excursion = null;
                            sourceEnd = index + 1;
                            finishedResults = true;
                        }
                        index++;
                        continue;
                    }
                    bool inStage = ScdTraceCaptureRunner.InStageMainLoop(host);
                    if (stageHeader != null)
                    {
                        bool stageProgram = ScdTraceCaptureRunner.StageProgramHeaderSha256(wordRam) == stageHeader;
                        interveningProgram |= !stageProgram;
                        if (!stageProgram && (active?.Start ?? previousStage)?.ActRaw == 2)
                            interveningMmd |= HasMmdEntry(wordRam);
                        inStage &= stageProgram;
                    }
                    if (active != null)
                    {
                        // IPX RunLevel reads the warp and special-stage flags when
                        // the source returns (src/CD Initial Program/IPX.asm:549-591).
                        // Latch while the stage still owns RAM.
                        if (inStage)
                        {
                            int timeZone = S1Ram.U8(host, ScdRam.TimeZone);
                            if ((timeZone & 0x80) != 0) warpPeriod = timeZone & 0x7F;
                            if (!specialStage && S1Ram.U8(host, ScdRam.SpecialStage) != 0)
                            {
                                specialStage = true;
                                observer.Arm();
                            }
                            bool first = active.IsFirstRow;
                            if (first && finishedResults)
                            {
                                active.ReturnedTimeStones = S1Ram.U8(host, ScdSpecialRunObserver.TimeStones);
                                finishedResults = false;
                            }
                            bool levelLoopServiced = active.Sample(input, host);
                            if (first)
                            {
                                bool representedLoad = previousStage != null || title != null || movie.CdRunSaveRam != null;
                                if (representedLoad || stageLoads != null)
                                {
                                    if (!levelLoopServiced)
                                        throw new InvalidDataException("Destination entry lacks its first level V-INT at BK2 row " + index);
                                    string identity = stagePrograms[StageFile(active.Start)];
                                    if (representedLoad)
                                        hardwareTiming.Add(ScdDiscWork.Format(index, discOrdinal++, ScdDiscWork.Role.RunMMD,
                                            identity));
                                    if (stageLoads != null)
                                    {
                                        string count = stageLoads.Take(index, stageLoadOrdinal, identity);
                                        if (representedLoad)
                                        {
                                            hardwareTiming.Add(count);
                                            stageLoadOrdinal++;
                                        }
                                    }
                                }
                            }
                        }
                        else
                        {
                            sourceEnd = index;
                            previousStage = active.Start;
                            segments.Add(active.Finish(inputs, date, compress));
                            active = null;
                            // RunR8 returns from Metallic Madness act 3 into GameDone (IPX.asm:283-326).
                            if (ending != null)
                            {
                                ending.SourceClosed(sourceEnd);
                                ending.CloseRow(index);
                            }
                        }
                    }
                    else if (inStage && S1Ram.U16(host, ScdRam.LevelFrames) == 0
                        && S1Ram.U16(host, ScdRam.DemoMode) == 0
                        && S1Ram.U16(host, ScdRam.DebugMode) == 0)
                    {
                        if (ending != null)
                            throw new InvalidDataException("A stage cannot follow Metallic Madness act 3 at BK2 row " + index);
                        ScdTraceStart start = ScdTraceCaptureRunner.ObserveStart(host, wordRam);
                        stageHeader = start.StageProgramHeaderSha256;
                        if (previousStage != null)
                        {
                            string kind = TransitionKind(previousStage, start, warpPeriod,
                                specialStage, interveningProgram, interveningMmd, finishedResults);
                            AddTransition(transitions, segments.Count, kind, sourceEnd);
                        }
                        else if (title != null)
                        {
                            if (StageFile(start) != "R11A")
                                throw new InvalidDataException("Expected the first retail stage from IPX NewGame.");
                            segments.Add(title.Finish(output, inputs, date, compress));
                            AddTransition(transitions, segments.Count, "new_game", title.End);
                        }
                        active = new SegmentCapture(output, segments.Count, index + 1, start, host, wordRam);
                        if (StageFile(start).StartsWith("R83", StringComparison.Ordinal))
                            ending = new ScdEndingRunTail(host, wordRam, stagePrograms, index + 1);
                        specialIndex = -1;
                        warpPeriod = -1;
                        specialStage = false;
                        interveningProgram = false;
                        interveningMmd = false;
                    }
                    index++;
                }
                ScdTraceCaptureRunner.RequireCompleted(host, movie.FrameCount);
                stageLoads?.VerifyComplete();
                if (ending != null && ending.Committed)
                {
                    ending.Finish(output, inputs, date, compress, segments, transitions, hardwareTiming,
                        ref discOrdinal, movie.FrameCount);
                    Console.Error.WriteLine(ending.Witness());
                }
                else
                {
                    if (active == null || segments.Count == 0)
                        throw new InvalidDataException("The movie must cross a supported stage boundary and end inside its destination.");
                    segments.Add(active.Finish(inputs, date, compress));
                }
            }
            finally
            {
                ending?.Dispose();
                excursion?.Dispose();
                active?.Dispose();
            }
            WriteTiming(output, ScdDiscWork.FileName, hardwareTiming, compress);
            if (resultsTiming.Count != 0)
                WriteTiming(output, "special_results_setup_timing.jsonl", resultsTiming, compress);
            WriteManifest(output, runId, inputs, segments, transitions);
        }

        internal static void WriteManifest(string output, string runId, ScdTraceInputs inputs,
            JArray segments, JArray transitions)
        {
            var manifest = new JObject
            {
                ["trace_schema"] = TraceContract.Schema,
                ["recorder"] = TraceContract.NativeRecorder,
                ["recorder_version"] = TraceContract.RecorderVersion,
                ["game"] = ScdTraceMetadataWriter.Game,
                ["run_id"] = runId,
                ["source_bk2"] = inputs.MovieName,
                ["segments"] = segments,
                ["transitions"] = transitions,
                ["dynamic_art_gap_transitions"] = new JArray()
            };
            File.WriteAllText(Path.Combine(output, "run_manifest.json"), manifest.ToString() + "\n", Utf8);
        }

        private static string FormatResultsTiming(int row, int ordinal, string fingerprint, bool end)
        {
            return new JObject
            {
                ["event"] = end ? "results_setup_end" : "results_setup_lag",
                ["raw_frame"] = row,
                ["setup_ordinal"] = ordinal,
                ["submission_fingerprint"] = fingerprint,
                ["handler"] = end ? "vint_results" : "vint_lag"
            }.ToString(Newtonsoft.Json.Formatting.None);
        }

        internal static void WriteTiming(string output, string name, List<string> events, bool compress)
        {
            string path = Path.Combine(output, name);
            File.WriteAllText(path, events.Count == 0 ? "" : string.Join("\n", events) + "\n", Utf8);
            if (!compress) return;
            new TracePayloadCompressor(0).CompressAndVerify(path, path + TracePayloadCompressor.GzipExtension);
            File.Delete(path);
        }

        internal static void AddTransition(JArray transitions, int destination, string kind, int sourceEnd)
        {
            transitions.Add(new JObject
            {
                ["from_segment"] = destination - 1,
                ["to_segment"] = destination,
                ["entry_kind"] = kind,
                ["mode_change_bk2_frame"] = sourceEnd
            });
        }

        private static string TransitionKind(ScdTraceStart source, ScdTraceStart destination,
            int warpPeriod, bool specialStage, bool interveningProgram, bool interveningMmd, bool finishedResults)
        {
            if (warpPeriod >= 0 && interveningProgram && source.ZoneId == destination.ZoneId && source.ActRaw == destination.ActRaw
                && source.TimeZoneRaw != destination.TimeZoneRaw && warpPeriod == destination.TimeZoneRaw)
                return "time_warp";
            if (warpPeriod < 0 && source.ZoneId == destination.ZoneId
                && source.ActRaw < 2 && destination.ActRaw == source.ActRaw + 1)
            {
                if (specialStage && finishedResults) return "stage_exit";
                if (!specialStage && !interveningProgram) return "level_advance";
            }
            // IPX RunBossLevel returns to the campaign, which calls the next
            // round's Act 1 Present (src/CD Initial Program/IPX.asm:211-234,606-629).
            if (warpPeriod < 0 && !specialStage && !interveningMmd
                && source.ActRaw == 2 && destination.ZoneId == source.ZoneId + 1
                && destination.ActRaw == 0 && destination.TimeZoneRaw == 1)
                return "level_advance";
            throw new InvalidDataException("Unsupported Sonic CD run boundary: " + StageFile(source)
                + " -> " + StageFile(destination) + " (warp=" + warpPeriod
                + ", special=" + specialStage + ", intervening MMD=" + interveningMmd + ").");
        }

        private static bool HasMmdEntry(IScdWordRamReader wordRam)
        {
            // WriteSaveData temporarily replaces the header with the save record
            // (src/CD Initial Program/IPX.asm:1438-1475). RunMMD gets its actual
            // entry from mmdEntry (IPX.asm:1319-1321, src/_Include/MMD.inc:25).
            const int entryOffset = 0x08;
            uint entry = 0;
            for (int index = 0; index < 4; index++)
                entry = entry << 8 | wordRam.ReadWordRam2MByte(entryOffset + index);
            return (entry >= ScdVIntServiceObserver.WordRam2MBase + ScdRam.MmdHeaderBytes
                    && entry < ScdVIntServiceObserver.WordRam2MBase + ScdVIntServiceObserver.WordRam2MSize)
                || (entry >= 0xFF0000 && entry <= 0xFFFFFF);
        }

        private static string StageFile(ScdTraceStart start)
        {
            return ScdTraceMetadataWriter.StageFile(start.ZoneId, start.ActRaw, start.TimeZoneRaw, start.GoodFuture)
                ?? throw new InvalidDataException("Unknown Sonic CD stage file.");
        }

        internal sealed class SegmentCapture : IDisposable
        {
            private readonly string name;
            private readonly string demoProgram;
            private readonly string directory;
            private readonly int offset;
            private readonly ScdAuxEventEngine aux = new ScdAuxEventEngine();
            private readonly ScdVIntServiceObserver vint;
            private readonly StreamWriter physics;
            private readonly StreamWriter auxiliary;
            private readonly StreamWriter timing;
            private int row;
            private int previousLevelFrames;

            internal ScdTraceStart Start { get; }
            internal int? ReturnedTimeStones { get; set; }

            internal SegmentCapture(string output, int segmentIndex, int offset, ScdTraceStart start,
                IGpgxHost host, IScdWordRamReader wordRam, string demoProgram = null)
            {
                this.demoProgram = demoProgram;
                Start = start;
                this.offset = offset;
                name = segmentIndex.ToString("D3", CultureInfo.InvariantCulture) + "-" + (demoProgram ?? StageFile(start));
                directory = Path.Combine(output, name);
                Directory.CreateDirectory(directory);
                vint = ScdVIntServiceObserver.Attach(host, wordRam);
                try
                {
                    physics = Open("physics.csv");
                    auxiliary = Open("aux_state.jsonl");
                    timing = Open(ScdVIntServiceObserver.FileName);
                    physics.WriteLine(ScdTraceCsvWriter.Header);
                }
                catch
                {
                    Dispose();
                    throw;
                }
            }

            private StreamWriter Open(string file)
            {
                return new StreamWriter(Path.Combine(directory, file), false, Utf8) { NewLine = "\n" };
            }

            internal bool IsFirstRow => row == 0;

            internal bool Sample(Bk2Frame input, IGpgxHost host)
            {
                int levelFrames = S1Ram.U16(host, ScdRam.LevelFrames);
                if (row == 0 ? levelFrames != 1 : levelFrames != previousLevelFrames
                    && levelFrames != ((previousLevelFrames + 1) & 0xFFFF))
                    throw new InvalidDataException("Unexpected levelFrames on row " + row + " of " + name);
                physics.WriteLine(ScdTraceCsvWriter.FormatRow(row, S1InputMask.FromFrame(input), host));
                foreach (string line in aux.ProcessFrame(row, host, host.IsLagged, host.LagCount))
                    auxiliary.WriteLine(line);
                string lost = vint.CloseRow(row, out bool levelLoopServiced, demoProgram != null);
                if (lost != null)
                {
                    if (row == 0 || levelFrames != previousLevelFrames)
                        throw new InvalidDataException("Main-loop row lost V-INT: " + row + " of " + name);
                    timing.WriteLine(lost);
                }
                previousLevelFrames = levelFrames;
                row++;
                return levelLoopServiced;
            }

            internal JObject Finish(ScdTraceInputs inputs, string date, bool compress)
            {
                Dispose();
                if (row == 0) throw new InvalidDataException("Empty Sonic CD run stage: " + name);
                if (compress)
                {
                    var compressor = new TracePayloadCompressor(0);
                    foreach (string file in new[] { "physics.csv", "aux_state.jsonl", ScdVIntServiceObserver.FileName })
                    {
                        string plain = Path.Combine(directory, file);
                        compressor.CompressAndVerify(plain, plain + TracePayloadCompressor.GzipExtension);
                        File.Delete(plain);
                    }
                }
                string metadata = ScdTraceMetadataWriter.Format(Start, inputs, offset, row, date);
                if (ReturnedTimeStones.HasValue)
                {
                    var withStones = JObject.Parse(metadata);
                    withStones["time_stones"] = ReturnedTimeStones.Value;
                    metadata = withStones + "\n";
                }
                File.WriteAllText(Path.Combine(directory, "metadata.json"), metadata, Utf8);
                return new JObject
                {
                    ["dir"] = name,
                    ["kind"] = "level",
                    ["trace_profile"] = ScdTraceMetadataWriter.Profile,
                    ["bk2_frame_offset"] = offset,
                    ["trace_frame_count"] = row,
                    ["zone_id"] = Start.ZoneId,
                    ["act"] = Start.ActRaw + 1,
                    ["stage_file"] = demoProgram ?? StageFile(Start)
                };
            }

            public void Dispose()
            {
                vint.Dispose();
                physics?.Dispose();
                auxiliary?.Dispose();
                timing?.Dispose();
            }
        }
    }
}
