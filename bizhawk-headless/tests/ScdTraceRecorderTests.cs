using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;

namespace OpenGGF.BizHawk.Headless.Tests
{
    /// <summary>
    /// Sonic CD stage recorder (lane K2, 2026-11-12): RAM sources, stage-file
    /// naming, arm predicate, row phase and stop rules. Expected values are
    /// literals derived from the scddisasm labels cited in ScdRam, not from
    /// running the recorder.
    /// </summary>
    internal static class ScdTraceRecorderTests
    {
        private const string Sync =
            "{\"o\":{\"$type\":\"BizHawk.Emulation.Cores.Consoles.Sega.gpgx.GPGX+GPGXSyncSettings, BizHawk.Emulation.Cores\","
            + "\"UseSixButton\":false,\"ControlTypeLeft\":1,\"ControlTypeRight\":1,\"Region\":0,\"ForceVDP\":0,"
            + "\"LoadBIOS\":false,\"Overscan\":0,\"GGExtra\":false,\"SMSFMSoundChip\":1,\"GenesisFMSoundChip\":0,"
            + "\"Filter\":1,\"LowPassRange\":26214,\"LowFreq\":880,\"HighFreq\":5000,\"LowGain\":1.0,"
            + "\"MidGain\":1.0,\"HighGain\":1.0,\"BackdropColor\":4294902015,\"SpritesAlwaysOnTop\":false}}";
        private const string LogKey =
            "LogKey:#Power|Reset|#P1 Up|P1 Down|P1 Left|P1 Right|P1 A|P1 B|P1 C|P1 Start|"
            + "#P2 Up|P2 Down|P2 Left|P2 Right|P2 A|P2 B|P2 C|P2 Start|";

        public static void Register(ICollection<TestMain.TestCase> tests)
        {
            tests.Add(new TestMain.TestCase("Scd stage load counts only routine-zero entries after the last clock store",
                () => StageLoadCount(1, null)));
            tests.Add(new TestMain.TestCase("Scd stage load records an explicit zero",
                () => StageLoadCount(0, null)));
            tests.Add(new TestMain.TestCase("Scd stage load rejects duplicate entries, wrong identity, and partial clear", () =>
            {
                StageLoadCount(1, "duplicate");
                StageLoadCount(1, "identity");
                StageLoadCount(1, "clear");
            }));
            tests.Add(new TestMain.TestCase("ScdDiscWork fingerprints verified ISO identity and operation", DiscWorkCodec));
            tests.Add(new TestMain.TestCase("ScdRunCapture watches TITLEM and qualifies New Game entry", RecordsTitleRun));
            tests.Add(new TestMain.TestCase("ScdRunCapture records adjacent stage spans and re-arms V-INT",
                () => RecordsStageRun(false)));
            tests.Add(new TestMain.TestCase("ScdRunCapture records a boss clear into the next round",
                () => RecordsStageRun(true)));
            tests.Add(new TestMain.TestCase("ScdRunCapture rejects a different program before the next round",
                () => RecordsStageRun(true, otherProgram: true)));
            tests.Add(new TestMain.TestCase("ScdRunCapture observes a special stage, results, and returning level", RecordsSpecialRun));
            tests.Add(new TestMain.TestCase("ScdTraceCsvWriter reads the Sonic CD stage globals", RowReadsCdGlobals));
            tests.Add(new TestMain.TestCase("ScdTraceMetadataWriter names disc stage files", NamesStageFiles));
            tests.Add(new TestMain.TestCase("ScdTraceCaptureRunner arms after LevelStart and stops when it re-enters", ArmsAndStops));
            tests.Add(new TestMain.TestCase("ScdTraceCaptureRunner stops when the stage program changes", StopsOnProgramChange));
            tests.Add(new TestMain.TestCase("ScdAuxEventEngine maps the CD object spawner cursor", AuxMapsSpawnerCursor));
            tests.Add(new TestMain.TestCase("ScdVIntServiceObserver hooks VInterrupt through mmdVInt and the installed vector", ObserverResolvesVInterrupt));
            tests.Add(new TestMain.TestCase("ScdVIntServiceObserver rejects a vector or handler that is not the stage program's", ObserverRejectsForeignHandler));
            tests.Add(new TestMain.TestCase("Scd vint_service_timing marks only a frame with no observed entry, never from counters or lag", StreamFollowsObservedEntriesOnly));
            tests.Add(new TestMain.TestCase("Scd vint_service_timing is written empty when every VBlank was serviced", StreamIsEmptyWhenEveryRowServiced));
            tests.Add(new TestMain.TestCase("Scd timing payload is compressed even when empty", CompressesEmptyTiming));
            tests.Add(new TestMain.TestCase("ScdTraceCaptureRunner rejects two V-INT entries in one frame", RejectsTwoEntriesInOneFrame));
            tests.Add(new TestMain.TestCase("ScdTraceCaptureRunner rejects a V-INT vector change during recording", RejectsVectorChange));
            tests.Add(new TestMain.TestCase("ScdEndingRunTail rejects an act 3 member that closes off its native exit row",
                () => EndingTail(offExitRow: true)));
            tests.Add(new TestMain.TestCase("ScdEndingRunTail rejects a movie truncated inside the ending film",
                () => EndingTail(offExitRow: false)));
        }

        private static void Words(byte[] bytes, int at, params int[] words)
        {
            for (int i = 0; i < words.Length; i++)
            {
                bytes[at + i * 2] = (byte)(words[i] >> 8);
                bytes[at + i * 2 + 1] = (byte)words[i];
            }
        }

        /// <summary>
        /// The act 3 exit and ending sites are planted from the scddisasm encodings cited in ScdEndingRunTail; the
        /// observed order follows objects/r8/amy_rose.asm:114-117, common/main.asm:15-77 and IPX.asm:283-326,1372-1373.
        /// </summary>
        private static void EndingTail(bool offExitRow)
        {
            var host = new FakeS1Host(null);
            var wordRam = new FakeWordRam();
            Words(wordRam.Bytes, 0x2000, 0x08F9, 0x0007, 0x00FF, 0x152E, 0x33FC, 0x0001, 0x00FF, 0x1502, 0x4E75);
            Words(wordRam.Bytes, 0x2100, 0x4279, 0x00FF, 0x1580, 0x0C39, 0x007F, 0x00FF, 0x0F20);
            Words(wordRam.Bytes, 0x2200, 0x0C39, 0x0002, 0x00FF, 0x1507, 0x6606, 0x08B9, 0x0007, 0x00FF, 0x152E, 0x4E75);
            Words(host.Ram, 0x0310, 0x6100, 0x0100, 0x7015, 0x6100);                    // RunR8 tail
            Words(host.Ram, 0x0B96, 0x4E90, 0x13C0, 0x00FF, 0x0F00);                    // RunMMD return
            foreach (var branch in new[] { new[] { 0x0400, 0x0000, 0x0093 }, new[] { 0x0480, 0x007F, 0x0094 } })
                Words(host.Ram, branch[0], 0x13FC, branch[1], 0x00FF, 0x0F24, 0x303C, branch[2], 0x6100, 0x0B00,
                    0x4A39, 0x00FF, 0x0F00, 0x6BE8, 0x4E75);                            // GameDone branch, then rts
            host.Ram[0x1507] = 2;
            var discWork = new Dictionary<string, string>
            {
                { "ENDING", "sha256:" + new string('1', 64) }, { "BADEND.STM", "sha256:" + new string('2', 64) },
                { "GOODEND.STM", "sha256:" + new string('3', 64) }, { "TITLEM", "sha256:" + new string('4', 64) },
            };
            using (var tail = new ScdEndingRunTail(host, wordRam, discWork, 100))
            {
                host.FireExecuteCallback(0x202000);                                     // Amy Rose sets the exit
                tail.CloseRow(100);
                host.SetU16(0x1502, 1);
                host.Ram[0x152E] = 0x82;
                host.FireExecuteCallback(0x202100);                                     // InitStage in row 101
                if (offExitRow)
                {
                    AssertEx.Throws<InvalidDataException>(() => tail.SourceClosed(102), "without its native next-level exit");
                    return;
                }
                tail.SourceClosed(101);
                tail.CloseRow(101);
                host.FireExecuteCallback(0x20220A);                                     // act 3 return
                host.FireExecuteCallback(0xFF0B98);                                     // RunMMD return code
                host.Ram[0x1508] = 1;
                host.FireExecuteCallback(0xFF0314);                                     // RunR8 with lives
                host.SetU32(ScdVIntServiceObserver.Level6TargetRam, 0xFF0BE4);
                tail.CloseRow(102);
                host.FireExecuteCallback(0xFF0400);                                     // GameDone: bad ending
                host.SetU32(0x2000, 0x4EF900FF);
                host.SetU16(0x2004, 0x2020);
                host.SetU32(0x2010, 0x456E6469);
                host.SetU32(0x2020, 0x4278FA40);
                host.SetU32(0x20D2, 0x4278FA40);
                host.SetU32(ScdVIntServiceObserver.Level6TargetRam, 0xFF27F8);
                host.FireExecuteCallback(0xFF2020);                                     // ENDING.MMD Start
                tail.CloseRow(103);
                host.FireExecuteCallback(0xFF20D2);                                     // first whole bank
                tail.CloseRow(104);
                AssertEx.Equal(true, tail.Committed);
                AssertEx.Throws<InvalidDataException>(() =>
                {
                    int ordinal = 0;
                    tail.Finish(null, null, "2026-12-03", false, new JArray(), new JArray(), new List<string>(),
                        ref ordinal, 105);
                }, "must finish inside its naturally returning TITLEM");
            }
        }

        private static void StageLoadCount(int postClear, string fault)
        {
            const string fingerprint = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
            var wordRam = new FakeWordRam();
            byte[] clear = { 0x43, 0xF9, 0x00, 0xFF, 0x16, 0x00, 0x70, 0x00, 0x32, 0x3C,
                0x02, 0x7F, 0x22, 0xC0, 0x51, 0xC9, 0xFF, 0xFC };
            clear.CopyTo(wordRam.Bytes, 0x16F0);
            var program = new ScdStageLoadInterruptObserver.Program(wordRam.Bytes, fingerprint);
            var host = new FakeS1Host(null);
            InstallVector(host);

            using (var observer = new ScdStageLoadInterruptObserver(host, wordRam, new[] { program }))
            {
                observer.BeginRow(29);
                host.FireExecuteCallback(0x201000); // Before the clear, not owned by this clock lifetime.
                host.SetCpuRegister("M68K A1", 0xFF1908);
                host.FireExecuteCallback(0x2016FC); // First half of the clock clear.
                observer.EndRow();

                observer.BeginRow(30);
                host.SetCpuRegister("M68K A1", 0xFF190C);
                if (fault == "clear")
                {
                    host.SetU16(0x190A, 1);
                    AssertEx.Throws<InvalidDataException>(() => host.FireExecuteCallback(0x2016FC), "zero base");
                    return;
                }
                host.FireExecuteCallback(0x2016FC);
                if (postClear != 0) host.FireExecuteCallback(0x201000); // After the clear, on the same row.
                if (fault == "duplicate")
                {
                    AssertEx.Throws<InvalidDataException>(() => host.FireExecuteCallback(0x201000), "repeated");
                    return;
                }
                observer.EndRow();

                for (int row = 31; row <= 53; row++)
                {
                    observer.BeginRow(row);
                    host.Ram[ScdRam.VIntRoutine] = (byte)(row == 31 ? 0x0C : 0x12);
                    host.FireExecuteCallback(0x201000);
                    observer.EndRow();
                }
                observer.BeginRow(54);
                host.Ram[ScdRam.LevelStarted] = 1;
                host.Ram[ScdRam.VIntRoutine] = 8;
                host.FireExecuteCallback(0x201000);
                observer.EndRow();
                if (fault == "identity")
                {
                    AssertEx.Throws<InvalidDataException>(() => observer.Take(54, 0, fingerprint + "x"), "mismatched");
                    return;
                }
                var record = JObject.Parse(observer.Take(54, 0, fingerprint));
                AssertEx.Equal("stage_load_interrupt_count", (string)record["event"]);
                AssertEx.Equal(54, (int)record["raw_frame"]);
                AssertEx.Equal(0, (int)record["ordinal"]);
                AssertEx.Equal(fingerprint, (string)record["load_fingerprint"]);
                AssertEx.Equal(postClear, (int)record["routine_zero_count"]);
                observer.VerifyComplete();
                AssertEx.Throws<InvalidDataException>(() => observer.Take(54, 0, fingerprint), "Missing");
            }
        }

        private static void DiscWorkCodec()
        {
            const int extent = 952;
            const int length = 262144;
            string program = ScdDiscWork.Fingerprint(extent, length, ScdDiscWork.Role.RunMMD);
            AssertEx.Equal("sha256:2c343623c57398d1814695f3d953ee2648a23eeb4b727607e7b7f26604fba2e6", program);
            string stream = ScdDiscWork.Fingerprint(extent, length, ScdDiscWork.Role.StreamStart);
            string read = ScdDiscWork.Fingerprint(extent, length, ScdDiscWork.Role.FileRead);
            AssertEx.Equal(3, new[] { program, stream, read }.Distinct().Count());
            var first = JObject.Parse(ScdDiscWork.Format(12, 0, ScdDiscWork.Role.StreamStart, stream));
            var second = JObject.Parse(ScdDiscWork.Format(12, 1, ScdDiscWork.Role.RunMMD, program));
            AssertEx.Equal("disc_work", (string)first["kind"]);
            AssertEx.Equal("disc_data_ready", (string)first["boundary"]);
            AssertEx.Equal("disc_program_entry", (string)second["boundary"]);
            AssertEx.Equal(12, (int)first["raw_frame"]);
            AssertEx.Equal(12, (int)second["raw_frame"]);
            AssertEx.Equal(0, (int)first["ordinal"]);
            AssertEx.Equal(1, (int)second["ordinal"]);
            AssertEx.Equal(stream, (string)first["submission_fingerprint"]);
            AssertEx.Equal(program, (string)second["submission_fingerprint"]);
        }

        private static void RecordsTitleRun()
        {
            var wordRam = new FakeWordRam();
            var host = new FakeS1Host((h, frame) =>
            {
                if (frame <= 4)
                {
                    h.SetU32(ScdVIntServiceObserver.Level6TargetRam, 0xFF22AA);
                    h.SetU32(0x22AA, 0x48E7FFFE);
                    h.Ram[0x0F00] = (byte)(frame == 2 || frame == 4 ? 1 : 0);
                    h.SetU16(0xFA40, (ushort)(frame == 4 ? 5 : 0));
                    h.FireExecuteCallback(0xFF22AA);
                    h.SetU16(0xFA44, (ushort)(frame == 4 ? 2 : frame > 1 ? 1 : 0));
                    if (frame == 4)
                    {
                        h.Ram[0xFA0E] = 1;
                        h.SetU32(ScdVIntServiceObserver.Level6TargetRam, 0xFF0BE4);
                    }
                    return;
                }

                h.Ram[ScdRam.LevelStarted] = 1;
                h.Ram[ScdRam.PlayerBase] = 1;
                h.Ram[ScdRam.TimeZone] = 1;
                h.SetU16(ScdRam.LevelFrames, (ushort)(frame - 5));
                InstallVector(h);
                h.Ram[ScdRam.VIntRoutine] = 8;
                Enter(h, 1);
            });
            const string fingerprint = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
            string output = TestScratch.CreateRootPath("scd-title-run");
            Directory.CreateDirectory(output);
            try
            {
                WithMovie(7, movie =>
                    ScdRunCapture.Capture(movie, host, wordRam, Inputs(), "2026-12-01", output, "test", false,
                        new Dictionary<string, string> { ["R11A"] = fingerprint }, titleRun: true));
                var manifest = JObject.Parse(File.ReadAllText(Path.Combine(output, "run_manifest.json")));
                AssertEx.Equal("title_screen", (string)manifest["segments"][0]["kind"]);
                AssertEx.Equal(1, (int)manifest["segments"][0]["bk2_frame_offset"]);
                AssertEx.Equal(3, (int)manifest["segments"][0]["trace_frame_count"]);
                AssertEx.Equal("new_game", (string)manifest["transitions"][0]["entry_kind"]);
                AssertEx.Equal(4, (int)manifest["transitions"][0]["mode_change_bk2_frame"]);
                var edge = JObject.Parse(File.ReadAllText(Path.Combine(output, ScdDiscWork.FileName)));
                AssertEx.Equal(5, (int)edge["raw_frame"]);
                AssertEx.Equal(fingerprint, (string)edge["submission_fingerprint"]);
                AssertEx.Equal("{\"event\":\"title_lag\",\"raw_frame\":1,\"handler\":\"vint_lag\"}\n",
                    File.ReadAllText(Path.Combine(output, "000-title", "title_lag_timing.jsonl")));
                AssertEx.Equal("frame,vint_counter,vint_routine\n0,1,0\n1,1,-1\n2,2,5\n",
                    File.ReadAllText(Path.Combine(output, "000-title", "physics.csv")));
            }
            finally
            {
                Directory.Delete(output, true);
            }
        }

        private static void RecordsStageRun(bool nextRound, bool otherProgram = false)
        {
            string sourceStage = nextRound ? "R43D" : "R11A";
            string destinationStage = nextRound ? "R51A" : "R12A";
            var wordRam = new FakeWordRam();
            var host = new FakeS1Host((h, frame) =>
            {
                bool stage = frame <= 3 || frame >= 7;
                if (nextRound)
                    wordRam.Header[0] = (byte)(stage ? 0 : 0x14); // Save buffer changes the header, with no MMD entry.
                if (otherProgram)
                {
                    wordRam.Header[0x09] = (byte)(stage ? 0 : 0x20);
                    wordRam.Header[0x0A] = (byte)(stage ? 0 : 0x01); // mmdEntry = $200100 during the gap.
                }
                h.Ram[ScdRam.LevelStarted] = (byte)(stage ? 1 : 0);
                h.Ram[ScdRam.PlayerBase] = (byte)(stage ? 1 : 0);
                bool destination = frame >= 7;
                h.Ram[ScdRam.Zone] = (byte)(nextRound ? (destination ? 3 : 2) : 0);
                h.Ram[ScdRam.TimeZone] = (byte)(nextRound && !destination ? 2 : 1);
                h.Ram[ScdRam.Act] = (byte)(nextRound ? (destination ? 0 : 2) : (destination ? 1 : 0));
                h.Ram[ScdRam.LevelFrames + 1] = (byte)(frame >= 7 ? frame - 7 : Math.Min(frame - 1, 1));
                InstallVector(h);
                h.Ram[ScdRam.VIntRoutine] = 8;
                Enter(h, frame == 3 ? 0 : 1);
            });
            const string fingerprint = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
            string output = TestScratch.CreateRootPath("scd-run");
            Directory.CreateDirectory(output);
            try
            {
                Action capture = () => WithMovie(9, movie =>
                    ScdRunCapture.Capture(movie, host, wordRam, Inputs(), "2026-12-01", output, "test", false,
                        new Dictionary<string, string> { [destinationStage] = fingerprint }));
                if (otherProgram)
                {
                    AssertEx.Throws<InvalidDataException>(capture, "intervening MMD=True");
                    return;
                }
                capture();
                AssertEx.Equal(9, host.CompletedFrame);
                var edge = JObject.Parse(File.ReadAllText(Path.Combine(output, ScdDiscWork.FileName)));
                AssertEx.Equal(7, (int)edge["raw_frame"]);
                AssertEx.Equal(0, (int)edge["ordinal"]);
                AssertEx.Equal("disc_work", (string)edge["kind"]);
                AssertEx.Equal("disc_program_entry", (string)edge["boundary"]);
                AssertEx.Equal(fingerprint, (string)edge["submission_fingerprint"]);
                var manifest = JObject.Parse(File.ReadAllText(Path.Combine(output, "run_manifest.json")));
                var segments = (JArray)manifest["segments"];
                AssertEx.Equal(2, segments.Count);
                AssertEx.Equal(sourceStage, (string)segments[0]["stage_file"]);
                AssertEx.Equal(1, (int)segments[0]["bk2_frame_offset"]);
                AssertEx.Equal(2, (int)segments[0]["trace_frame_count"]);
                AssertEx.Equal(destinationStage, (string)segments[1]["stage_file"]);
                AssertEx.Equal(7, (int)segments[1]["bk2_frame_offset"]);
                AssertEx.Equal(2, (int)segments[1]["trace_frame_count"]);
                AssertEx.Equal("level_advance", (string)manifest["transitions"][0]["entry_kind"]);
                AssertEx.Equal(3, (int)manifest["transitions"][0]["mode_change_bk2_frame"]);
                AssertEx.Equal("{\"event\":\"vint_not_serviced\",\"raw_frame\":1}\n",
                    File.ReadAllText(Path.Combine(output, "000-" + sourceStage, ScdVIntServiceObserver.FileName)));
                AssertEx.Equal("", File.ReadAllText(Path.Combine(output, "001-" + destinationStage, ScdVIntServiceObserver.FileName)));
            }
            finally
            {
                Directory.Delete(output, true);
            }
        }

        private static void RecordsSpecialRun()
        {
            var wordRam = new FakeWordRam();
            var host = new FakeS1Host((h, frame) =>
            {
                bool level = frame <= 3 || frame >= 62;
                h.Ram[ScdRam.LevelStarted] = (byte)(level ? 1 : 0);
                h.Ram[ScdRam.PlayerBase] = (byte)(level ? 1 : 0);
                h.Ram[ScdRam.TimeZone] = 1;
                h.Ram[ScdRam.Act] = (byte)(frame >= 62 ? 1 : 0);
                h.SetU16(ScdRam.LevelFrames, (ushort)(frame >= 62 ? frame - 62 : frame - 1));
                h.Ram[ScdRam.SpecialStage] = (byte)(frame == 3 ? 1 : 0);
                h.Ram[0x0F20] = (byte)(frame >= 59 ? 1 : 0);
                if (level)
                {
                    InstallVector(h);
                    h.Ram[ScdRam.VIntRoutine] = 8;
                    Enter(h, 1);
                    return;
                }
                h.SetU32(ScdVIntServiceObserver.Level6TargetRam, 0xFF2A50);
                h.SetU32(0x2A50, 0x48E7FFFE);
                h.SetU32(0x2132, 0x61002004);
                h.SetU32(0x2310, 0x61001C0A);
                h.SetU32(0x233A, 0x700013C0);
                h.SetU32(0x23F0, 0x61001D46);
                h.SetU32(0x24A8, 0x61001A72);
                h.SetU32(0x2148, 0x61001E52);
                h.SetU32(0x214C, 0x11FC0001);
                h.SetU32(0x2C0C, 0x0CB8FFFF);
                h.Ram[0x0F00] = 1;
                if (frame == 5) h.FireExecuteCallback(0xFF2132);
                if (frame >= 5 && frame <= 31)
                {
                    h.SetU16(0xFA40, 0);
                    bool lag = frame == 6 || frame == 31; // After the fade, this hook has no authority.
                    if (lag) h.Ram[0x0F00] = 0;
                    h.FireExecuteCallback(0xFF2A50);
                    if (lag) h.FireExecuteCallback(0xFF2C0C);
                    if (frame == 30) h.FireExecuteCallback(0xFF214C);
                }
                if (frame == 32)
                {
                    h.SetU16(0xFA40, 6);
                    h.FireExecuteCallback(0xFF2310);
                }
                if (frame >= 33 && frame <= 56)
                {
                    h.FireExecuteCallback(0xFF2A50);
                    if (frame == 56) h.FireExecuteCallback(0xFF233A);
                }
                if (frame == 57 || frame == 58)
                {
                    if (frame == 58) h.SetU16(0xFA40, 5);
                    h.Ram[0x0F00] = 0;
                    h.FireExecuteCallback(0xFF2A50);
                    h.FireExecuteCallback(0xFF2C0C);
                    if (frame == 58) h.FireExecuteCallback(0xFF23F0);
                }
                if (frame == 59) h.FireExecuteCallback(0xFF2A50);
                if (frame == 60) h.FireExecuteCallback(0xFF24A8);
            });
            const string fingerprint = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
            string output = TestScratch.CreateRootPath("scd-special-run");
            Directory.CreateDirectory(output);
            try
            {
                WithMovie(64, movie =>
                    ScdRunCapture.Capture(movie, host, wordRam, Inputs(), "2026-12-01", output, "test", false,
                        new Dictionary<string, string> { ["SPMM"] = fingerprint, ["R12A"] = fingerprint },
                        residentResultsProgram: fingerprint));
                var manifest = JObject.Parse(File.ReadAllText(Path.Combine(output, "run_manifest.json")));
                var segments = (JArray)manifest["segments"];
                AssertEx.Equal("level,special_stage,special_stage_results,level",
                    string.Join(",", segments.Select(s => (string)s["kind"])));
                AssertEx.Equal("1,4,58,62", string.Join(",", segments.Select(s => (int)s["bk2_frame_offset"])));
                AssertEx.Equal("2,27,2,2", string.Join(",", segments.Select(s => (int)s["trace_frame_count"])));
                AssertEx.Equal("giant_ring,special_results,stage_exit",
                    string.Join(",", manifest["transitions"].Select(t => (string)t["entry_kind"])));
                var edges = File.ReadLines(Path.Combine(output, ScdDiscWork.FileName)).Select(JObject.Parse);
                AssertEx.Equal("4,62", string.Join(",", edges.Select(e => (int)e["raw_frame"])));
                var timing = File.ReadAllLines(Path.Combine(output, "001-special", "special_stage_fade_timing.jsonl"));
                AssertEx.Equal(2, timing.Length);
                AssertEx.Equal("{\"event\":\"special_stage_fade_lag\",\"raw_frame\":1,\"handler\":\"vint_lag\"}", timing[0]);
                AssertEx.Equal("{\"event\":\"special_stage_fade_end\",\"raw_frame\":25,\"handler\":\"vint_copy_stage1_1\"}", timing[1]);
                var setup = File.ReadAllLines(Path.Combine(output, "special_results_setup_timing.jsonl"))
                    .Select(JObject.Parse).ToArray();
                AssertEx.Equal("56,57,57", string.Join(",", setup.Select(e => (int)e["raw_frame"])));
                AssertEx.Equal("results_setup_lag,results_setup_lag,results_setup_end",
                    string.Join(",", setup.Select(e => (string)e["event"])));
                AssertEx.Equal("vint_lag,vint_lag,vint_results", string.Join(",", setup.Select(e => (string)e["handler"])));
                foreach (var row in setup)
                {
                    AssertEx.Equal(0, (int)row["setup_ordinal"]);
                    AssertEx.Equal("sha256:0ca32e9000e58412126e3748c6f21401676347185662546146905780d458e1a7",
                        (string)row["submission_fingerprint"]);
                }
                var returned = JObject.Parse(File.ReadAllText(Path.Combine(output, "003-R12A", "metadata.json")));
                AssertEx.Equal(1, (int)returned["time_stones"]);
            }
            finally
            {
                Directory.Delete(output, true);
            }
        }

        private static void CompressesEmptyTiming()
        {
            var compressor = new TracePayloadCompressor();
            AssertEx.Equal(true, compressor.ShouldCompress(ScdVIntServiceObserver.FileName, 0));
            AssertEx.Equal(false, compressor.ShouldCompress(ScdVIntServiceObserver.FileName + ".gz", 0));
        }

        private static void RowReadsCdGlobals()
        {
            var host = new RamBackedHost();
            host.SetWord(ScdRam.CameraX, 0x035C);
            host.SetWord(ScdRam.CameraY, 0x0710);
            host.SetWord(ScdRam.Rings, 0x0001);
            host.SetWord(ScdRam.LevelFrames, 0x0181);
            host.SetLong(ScdRam.LevelVIntCounter, 0x000101BE);
            int p = ScdRam.PlayerBase;
            host.SetWord(p + 0x08, 0x03BC);
            host.SetWord(p + 0x0A, 0x2D00);
            host.SetWord(p + 0x0C, 0x077D);
            host.SetWord(p + 0x10, 0x05C4);
            host.SetWord(p + 0x12, 0x025F);
            host.SetWord(p + 0x14, 0x0642);
            host.Ram[p + 0x1A] = 0x58;
            host.Ram[p + 0x1C] = 0x00;
            host.Ram[p + 0x22] = 0x06; // in air + rolling
            host.Ram[p + 0x24] = 0x02;
            host.Ram[p + 0x26] = 0x10;
            host.Ram[p + 0x3D] = 0x21;
            // S1's ring/frame/vblank addresses must not be the CD sources.
            host.SetWord(S1Ram.RingCount, 0xAAAA);
            host.SetWord(S1Ram.FrameCount, 0xBBBB);
            host.SetWord(S1Ram.VblankWord, 0xCCCC);
            AssertEx.Equal(
                "018E,0008,035C,0710,0001,0181,01BE,0000,1,03BC,077D,05C4,025F,0642,10,1,1,0,2D00,0000,02,06,21,00,58,"
                + "0,0000,0000,0000,0000,0000,00,0,0,0,0000,0000,00,00,00,00,00",
                ScdTraceCsvWriter.FormatRow(0x018E, 0x0008, host));
            AssertEx.Equal(42, ScdTraceCsvWriter.FormatRow(0, 0, host).Split(',').Length);
        }

        private static void NamesStageFiles()
        {
            AssertEx.Equal("R11A", ScdTraceMetadataWriter.StageFile(0, 0, 1, 0));
            AssertEx.Equal("R11B", ScdTraceMetadataWriter.StageFile(0, 0, 0, 0));
            AssertEx.Equal("R13C", ScdTraceMetadataWriter.StageFile(0, 2, 2, 1));
            AssertEx.Equal("R42D", ScdTraceMetadataWriter.StageFile(2, 1, 2, 0));
            AssertEx.Equal("R82A", ScdTraceMetadataWriter.StageFile(6, 1, 0x81, 0));
            AssertEx.Equal("present", ScdTraceMetadataWriter.TimeZoneName(0x81));
            AssertEx.Equal("ttz", ScdTraceMetadataWriter.ZoneName(2));
        }

        /// <summary>
        /// Scripted stage: frames 1-3 are a non-stage program whose stale
        /// levelStarted is 1 but the player slot is empty; frame 4 is in
        /// LevelStart (gameMode bit 7); frame 5 enters the main loop and is
        /// the unrecorded detection frame; frames 6-8 are rows 0-2; frame 9
        /// re-enters LevelStart (levelStarted 0) and ends the recording.
        /// </summary>
        private static void ArmsAndStops()
        {
            var host = new FakeS1Host((h, frame) =>
            {
                Array.Clear(h.Ram, 0, h.Ram.Length);
                h.Ram[ScdRam.LevelStarted] = (byte)(frame == 9 ? 0 : 1);
                h.Ram[ScdRam.GameMode] = (byte)(frame == 4 ? 0x80 : 0);
                h.Ram[ScdRam.PlayerBase] = (byte)(frame >= 4 ? 1 : 0);
                h.Ram[ScdRam.Zone] = 0;
                h.Ram[ScdRam.TimeZone] = 1;
                h.Ram[ScdRam.LevelFrames + 1] = (byte)(frame >= 5 ? frame - 4 : 0);
                h.Ram[ScdRam.PlayerBase + 0x09] = (byte)(0x40 + frame);
                h.IsLagged = frame == 7;
                h.LagCount = frame >= 7 ? 1 : 0;
                InstallVector(h);
                Enter(h, 1);
            });
            var wordRam = new FakeWordRam();
            WithMovie(12, movie =>
            {
                var physics = new StringWriter();
                var aux = new StringWriter();
                var metadata = new StringWriter();
                var vint = new StringWriter();
                ScdTraceCaptureResult result = ScdTraceCaptureRunner.Capture(movie, host, wordRam,
                    Inputs(), "2026-11-12", physics, aux, metadata, vint);
                AssertEx.Equal("", vint.ToString());
                AssertEx.Equal(5, result.Bk2FrameOffset);
                AssertEx.Equal(3, result.TraceFrameCount);
                string[] lines = physics.ToString().Split('\n');
                AssertEx.Equal(5, lines.Length); // header, three rows, trailing empty
                AssertEx.Equal("0000", lines[1].Split(',')[0]);
                AssertEx.Equal("0046", lines[1].Split(',')[9]); // frame 6 X
                AssertEx.Equal("0002", lines[1].Split(',')[5]); // levelFrames on frame 6
                AssertEx.Equal("0048", lines[3].Split(',')[9]);
                string[] lags = aux.ToString().Split('\n').Where(l => l.Contains("\"lag_state\"")).ToArray();
                AssertEx.Equal(3, lags.Length);
                AssertEx.Equal("{\"frame\":1,\"event\":\"lag_state\",\"lagged\":true,\"lagcount\":1}", lags[1]);
                string json = metadata.ToString();
                AssertEx.Equal(true, json.Contains("\"game\": \"scd\""));
                AssertEx.Equal(true, json.Contains("\"stage_file\": \"R11A\""));
                AssertEx.Equal(true, json.Contains("\"bk2_frame_offset\": 5,"));
                AssertEx.Equal(true, json.Contains("\"trace_frame_count\": 3,"));
                AssertEx.Equal(true, json.Contains("\"source_bk2\": \"route.bk2\""));
                AssertEx.Equal(true, json.Contains("\"start_x\": \"0x0045\""));
                AssertEx.Equal(9, host.CompletedFrame);
            });
        }

        private static void StopsOnProgramChange()
        {
            var wordRam = new FakeWordRam();
            var host = new FakeS1Host((h, frame) =>
            {
                h.Ram[ScdRam.LevelStarted] = 1;
                h.Ram[ScdRam.PlayerBase] = 1;
                InstallVector(h);
                Enter(h, 1);
                if (frame == 4) wordRam.Header[0x0A] ^= 0xFF; // a new MMD entry address
            });
            WithMovie(10, movie =>
            {
                ScdTraceCaptureResult result = ScdTraceCaptureRunner.Capture(movie, host, wordRam,
                    Inputs(), "2026-11-12", new StringWriter(), new StringWriter(), new StringWriter(),
                    new StringWriter());
                AssertEx.Equal(1, result.Bk2FrameOffset);
                AssertEx.Equal(2, result.TraceFrameCount);
            });
        }

        private static void AuxMapsSpawnerCursor()
        {
            var host = new RamBackedHost();
            host.SetWord(ScdRam.ObjPrevChunk, 0x0080);
            host.SetLong(ScdRam.ObjChunkRight, 0x0020796E);
            host.SetLong(ScdRam.ObjChunkLeft, 0x00207906);
            host.Ram[ScdRam.SavedObjFlags] = 11;
            host.Ram[ScdRam.SavedObjFlags + 1] = 1;
            host.SetWord(ScdRam.LevelFrames, 265);
            IList<string> lines = new ScdAuxEventEngine().ProcessFrame(278, host, false, 3);
            AssertEx.Equal(
                "{\"frame\":278,\"vfc\":265,\"event\":\"cursor_state\",\"opl_screen\":\"0x0080\","
                + "\"fwd_ptr\":\"0x0020796E\",\"bwd_ptr\":\"0x00207906\",\"fwd_ctr\":11,\"bwd_ctr\":1,\"dir\":\"R\"}",
                lines[lines.Count - 1]);
            AssertEx.Equal("{\"frame\":278,\"event\":\"lag_state\",\"lagged\":false,\"lagcount\":3}",
                lines[lines.Count - 2]);
        }

        // A stage program laid out as Initialization.asm's MMD header: mmdVInt = JmpTo_VInt
        // (jmp VInterrupt), VInterrupt beginning with bset #0,GAIRQ2 (Level/Main.asm:681-682).
        private const uint JmpToVInt = 0x200028;
        private const uint VInterrupt = 0x201000;

        private static void InstallVector(FakeS1Host h)
        {
            h.Ram[ScdVIntServiceObserver.Level6TargetRam] = 0x00;
            h.Ram[ScdVIntServiceObserver.Level6TargetRam + 1] = 0x20;
            h.Ram[ScdVIntServiceObserver.Level6TargetRam + 2] = 0x00;
            h.Ram[ScdVIntServiceObserver.Level6TargetRam + 3] = 0x28;
        }

        /// <summary>Fires the VInterrupt hook <paramref name="count"/> times once it is registered.</summary>
        private static void Enter(FakeS1Host h, int count)
        {
            if (h.ExecuteCallbackAddress != VInterrupt || h.ExecuteCallbackDisposed) return;
            for (int i = 0; i < count; i++) h.FireExecuteCallback(VInterrupt);
        }

        private static void ObserverResolvesVInterrupt()
        {
            var host = new FakeS1Host(null);
            InstallVector(host);
            using (ScdVIntServiceObserver observer = ScdVIntServiceObserver.Attach(host, new FakeWordRam()))
            {
                AssertEx.Equal(0x201000u, observer.VInterruptAddress);
                AssertEx.Equal((uint?)0x201000u, host.ExecuteCallbackAddress);
                host.FireExecuteCallback(VInterrupt);
                AssertEx.Equal(null, observer.CloseRow(0));
                AssertEx.Equal("{\"event\":\"vint_not_serviced\",\"raw_frame\":1}", observer.CloseRow(1));
            }
            AssertEx.Equal(true, host.ExecuteCallbackDisposed);
        }

        private static void ObserverRejectsForeignHandler()
        {
            var host = new FakeS1Host(null);
            AssertEx.Throws<InvalidDataException>(() => ScdVIntServiceObserver.Attach(host, new FakeWordRam()),
                "not the stage program's mmdVInt 0x200028");
            InstallVector(host);
            var noJump = new FakeWordRam();
            noJump.Bytes[0x28] = 0x4E; noJump.Bytes[0x29] = 0x75; // rts
            AssertEx.Throws<InvalidDataException>(() => ScdVIntServiceObserver.Attach(host, noJump),
                "is not jmp (xxx).l");
            var otherHandler = new FakeWordRam();
            otherHandler.Bytes[0x1000 + 7] = 0x01; // bset #0,($A12001).l
            AssertEx.Throws<InvalidDataException>(() => ScdVIntServiceObserver.Attach(host, otherHandler),
                "does not begin with VInterrupt's bset #0,GAIRQ2");
            AssertEx.Equal(null, host.ExecuteCallbackAddress);
        }

        /// <summary>
        /// Rows 0-4 (frames 2-6) observe 1, 1, 0, 1, 1 entries. The RAM counters say otherwise on
        /// purpose: on row 1 levelVIntCounter holds and the emulator flags lag (what a counter-derived
        /// or lag-derived recorder would mark), and on row 2 the counter advances with no lag flag.
        /// Only row 2, where no entry was observed, is marked.
        /// </summary>
        private static void StreamFollowsObservedEntriesOnly()
        {
            int[] entries = { 0, 0, 1, 1, 0, 1, 1, 1 };
            uint[] counter = { 0, 0, 10, 10, 11, 12, 13, 14 };
            var host = new FakeS1Host((h, frame) =>
            {
                h.Ram[ScdRam.LevelStarted] = 1;
                h.Ram[ScdRam.PlayerBase] = 1;
                InstallVector(h);
                int f = Math.Min(frame, entries.Length - 1);
                h.SetU16(ScdRam.LevelVIntCounterLow, (ushort)counter[f]);
                h.IsLagged = frame == 3;
                Enter(h, entries[f]);
            });
            WithMovie(7, movie =>
            {
                var vint = new StringWriter();
                ScdTraceCaptureResult result = ScdTraceCaptureRunner.Capture(movie, host, new FakeWordRam(),
                    Inputs(), "2026-11-13", new StringWriter(), new StringWriter(), new StringWriter(), vint);
                AssertEx.Equal(1, result.Bk2FrameOffset);
                AssertEx.Equal(5, result.TraceFrameCount);
                AssertEx.Equal("{\"event\":\"vint_not_serviced\",\"raw_frame\":2}\n", vint.ToString());
                AssertEx.Equal(true, host.ExecuteCallbackDisposed);
            });
        }

        private static void StreamIsEmptyWhenEveryRowServiced()
        {
            var host = new FakeS1Host((h, frame) =>
            {
                h.Ram[ScdRam.LevelStarted] = 1;
                h.Ram[ScdRam.PlayerBase] = 1;
                InstallVector(h);
                // The stop frame (frame 5: levelStarted 0) enters no V-INT; it is not a row.
                if (frame == 5) h.Ram[ScdRam.LevelStarted] = 0;
                else Enter(h, 1);
            });
            WithMovie(9, movie =>
            {
                var vint = new StringWriter();
                ScdTraceCaptureResult result = ScdTraceCaptureRunner.Capture(movie, host, new FakeWordRam(),
                    Inputs(), "2026-11-13", new StringWriter(), new StringWriter(), new StringWriter(), vint);
                AssertEx.Equal(3, result.TraceFrameCount);
                AssertEx.Equal("", vint.ToString());
            });
        }

        private static void RejectsTwoEntriesInOneFrame()
        {
            var host = new FakeS1Host((h, frame) =>
            {
                h.Ram[ScdRam.LevelStarted] = 1;
                h.Ram[ScdRam.PlayerBase] = 1;
                InstallVector(h);
                Enter(h, frame == 3 ? 2 : 1);
            });
            WithMovie(6, movie =>
            {
                AssertEx.Throws<InvalidDataException>(() =>
                    ScdTraceCaptureRunner.Capture(movie, host, new FakeWordRam(), Inputs(), "2026-11-13",
                        new StringWriter(), new StringWriter(), new StringWriter(), new StringWriter()),
                    "Trace row 1 observed 2 V-INT entries");
                AssertEx.Equal(true, host.ExecuteCallbackDisposed);
            });
        }

        private static void RejectsVectorChange()
        {
            var host = new FakeS1Host((h, frame) =>
            {
                h.Ram[ScdRam.LevelStarted] = 1;
                h.Ram[ScdRam.PlayerBase] = 1;
                InstallVector(h);
                if (frame == 4) h.Ram[ScdVIntServiceObserver.Level6TargetRam + 3] = 0x2E;
                Enter(h, 1);
            });
            WithMovie(6, movie =>
            {
                AssertEx.Throws<InvalidDataException>(() =>
                    ScdTraceCaptureRunner.Capture(movie, host, new FakeWordRam(), Inputs(), "2026-11-13",
                        new StringWriter(), new StringWriter(), new StringWriter(), new StringWriter()),
                    "during trace row 2");
            });
        }

        private static ScdTraceInputs Inputs()
        {
            return new ScdTraceInputs { CueSha256 = "c", DataTrackSha256 = "d", BiosSha1 = "b", MovieName = "route.bk2", MovieSha256 = "m" };
        }

        private static void WithMovie(int rows, Action<Bk2Movie> body)
        {
            string directory = TestScratch.CreateRootPath("scd-trace");
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, "synthetic.bk2");
            try
            {
                using (var stream = File.Create(path))
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, false))
                {
                    Write(archive, "Header.txt", "MovieVersion BizHawk v2.0.0\nCore Genplus-gx\nPlatform GEN\n");
                    Write(archive, "SyncSettings.json", Sync);
                    Write(archive, "Input Log.txt", "[Input]\n" + LogKey + "\n"
                        + string.Join("\n", Enumerable.Repeat("|..|...R....|........|", rows)) + "\n[/Input]\n");
                }
                body(Bk2Reader.Read(path));
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }

        private static void Write(ZipArchive archive, string name, string content)
        {
            using (var writer = new StreamWriter(archive.CreateEntry(name).Open(), new UTF8Encoding(false)))
                writer.Write(content);
        }

        /// <summary>2M Word RAM holding a stage program header, JmpTo_VInt and VInterrupt's prologue.</summary>
        private sealed class FakeWordRam : IScdWordRamReader, IScdProgramRamReader
        {
            internal readonly byte[] Bytes = new byte[ScdVIntServiceObserver.WordRam2MSize];

            internal FakeWordRam()
            {
                Bytes[0x10] = 0x00; Bytes[0x11] = 0x20; Bytes[0x12] = 0x00; Bytes[0x13] = 0x28; // mmdVInt
                byte[] jump = { 0x4E, 0xF9, 0x00, 0x20, 0x10, 0x00 };                           // jmp VInterrupt
                Array.Copy(jump, 0, Bytes, 0x28, jump.Length);
                Array.Copy(ScdVIntServiceObserver.VInterruptPrologue, 0, Bytes, 0x1000,
                    ScdVIntServiceObserver.VInterruptPrologue.Length);
            }

            /// <summary>The MMD header is the first 256 bytes.</summary>
            internal byte[] Header { get { return Bytes; } }

            public byte ReadProgramRamByte(int offset) => 0;

            public byte ReadWordRam2MByte(int offset)
            {
                return Bytes[offset];
            }
        }
    }
}
