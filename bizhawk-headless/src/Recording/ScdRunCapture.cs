using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;

namespace OpenGGF.BizHawk.Headless
{
    /// <summary>Observes stage-to-stage boundaries in one power-on BK2 playback.</summary>
    internal static class ScdRunCapture
    {
        private static readonly Encoding Utf8 = new UTF8Encoding(false);

        internal static void Capture(Bk2Movie movie, IGpgxHost host, IScdWordRamReader wordRam,
            ScdTraceInputs inputs, string date, string output, string runId, bool compress, IReadOnlyDictionary<string, string> stagePrograms)
        {
            var segments = new JArray();
            var transitions = new JArray();
            var readiness = new List<string>();
            SegmentCapture active = null;
            ScdTraceStart previousStage = null;
            string stageHeader = null;
            int sourceEnd = -1;
            int warpPeriod = -1;
            bool specialStage = false;
            bool interveningProgram = false;
            int index = 0;
            try
            {
                foreach (Bk2Frame input in movie.OpenFrameStream())
                {
                    if (input.Reset || input.Power)
                        throw new InvalidDataException("Sonic CD run movies cannot reset or power cycle.");
                    S1TraceCaptureRunner.ApplyFrame(input, host);
                    host.Advance();
                    ScdTraceCaptureRunner.RequireCompleted(host, index + 1);

                    bool inStage = ScdTraceCaptureRunner.InStageMainLoop(host);
                    if (stageHeader != null)
                    {
                        bool stageProgram = ScdTraceCaptureRunner.StageProgramHeaderSha256(wordRam) == stageHeader;
                        interveningProgram |= !stageProgram;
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
                            specialStage |= S1Ram.U8(host, ScdRam.SpecialStage) != 0;
                            bool first = active.IsFirstRow;
                            bool levelLoopServiced = active.Sample(input, host);
                            if (first && previousStage != null)
                            {
                                if (!levelLoopServiced)
                                    throw new InvalidDataException("Destination entry lacks its first level V-INT at BK2 row " + index);
                                readiness.Add(ScdStageReadiness.Format(index, readiness.Count,
                                    stagePrograms[StageFile(active.Start)]));
                            }
                        }
                        else
                        {
                            sourceEnd = index;
                            previousStage = active.Start;
                            segments.Add(active.Finish(inputs, date, compress));
                            active = null;
                        }
                    }
                    else if (inStage && S1Ram.U16(host, ScdRam.LevelFrames) == 0
                        && S1Ram.U16(host, ScdRam.DemoMode) == 0
                        && S1Ram.U16(host, ScdRam.DebugMode) == 0)
                    {
                        ScdTraceStart start = ScdTraceCaptureRunner.ObserveStart(host, wordRam);
                        stageHeader = start.StageProgramHeaderSha256;
                        if (previousStage != null)
                        {
                            string kind = TransitionKind(previousStage, start, warpPeriod, specialStage,
                                interveningProgram);
                            transitions.Add(new JObject
                            {
                                ["from_segment"] = segments.Count - 1,
                                ["to_segment"] = segments.Count,
                                ["entry_kind"] = kind,
                                ["mode_change_bk2_frame"] = sourceEnd
                            });
                        }
                        active = new SegmentCapture(output, segments.Count, index + 1, start, host, wordRam);
                        warpPeriod = -1;
                        specialStage = false;
                        interveningProgram = false;
                    }
                    index++;
                }
                ScdTraceCaptureRunner.RequireCompleted(host, movie.FrameCount);
                if (active == null || segments.Count == 0)
                    throw new InvalidDataException("The movie must cross a supported stage boundary and end inside its destination.");
                segments.Add(active.Finish(inputs, date, compress));
            }
            finally
            {
                active?.Dispose();
            }
            string readinessPath = Path.Combine(output, ScdStageReadiness.FileName);
            File.WriteAllText(readinessPath, string.Join("\n", readiness) + "\n", Utf8);
            if (compress)
            {
                new TracePayloadCompressor(0).CompressAndVerify(readinessPath,
                    readinessPath + TracePayloadCompressor.GzipExtension);
                File.Delete(readinessPath);
            }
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

        private static string TransitionKind(ScdTraceStart source, ScdTraceStart destination,
            int warpPeriod, bool specialStage, bool interveningProgram)
        {
            if (warpPeriod >= 0 && interveningProgram && source.ZoneId == destination.ZoneId && source.ActRaw == destination.ActRaw
                && source.TimeZoneRaw != destination.TimeZoneRaw && warpPeriod == destination.TimeZoneRaw)
                return "time_warp";
            if (warpPeriod < 0 && !specialStage && !interveningProgram && source.ZoneId == destination.ZoneId
                && source.ActRaw < 2 && destination.ActRaw == source.ActRaw + 1)
                return "level_advance";
            throw new InvalidDataException("Unsupported Sonic CD run boundary: " + StageFile(source)
                + " -> " + StageFile(destination) + ".");
        }

        private static string StageFile(ScdTraceStart start)
        {
            return ScdTraceMetadataWriter.StageFile(start.ZoneId, start.ActRaw, start.TimeZoneRaw, start.GoodFuture)
                ?? throw new InvalidDataException("Unknown Sonic CD stage file.");
        }

        private sealed class SegmentCapture : IDisposable
        {
            private readonly string name;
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

            internal SegmentCapture(string output, int segmentIndex, int offset, ScdTraceStart start,
                IGpgxHost host, IScdWordRamReader wordRam)
            {
                Start = start;
                this.offset = offset;
                name = segmentIndex.ToString("D3", CultureInfo.InvariantCulture) + "-" + StageFile(start);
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
                string lost = vint.CloseRow(row, out bool levelLoopServiced);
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
                File.WriteAllText(Path.Combine(directory, "metadata.json"),
                    ScdTraceMetadataWriter.Format(Start, inputs, offset, row, date), Utf8);
                return new JObject
                {
                    ["dir"] = name,
                    ["kind"] = "level",
                    ["trace_profile"] = ScdTraceMetadataWriter.Profile,
                    ["bk2_frame_offset"] = offset,
                    ["trace_frame_count"] = row,
                    ["zone_id"] = Start.ZoneId,
                    ["act"] = Start.ActRaw + 1,
                    ["stage_file"] = StageFile(Start)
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
