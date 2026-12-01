using System;
using System.Globalization;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;

namespace OpenGGF.BizHawk.Headless
{
    public interface IScdProgramRamReader
    {
        byte ReadProgramRamByte(int offset);
    }

    /// <summary>Read-only physical-row observations of the USA SPMM program.</summary>
    internal sealed class ScdSpecialRunObserver : IDisposable
    {
        // USA SPMM__.MMD relocates to $FF2000. The two bsr.w VSync sites follow
        // PrepFadeFromWhite in Start and Results (src/Special Stage/Main.asm:162-166, 348-352).
        private const uint StageFirstVSync = 0xFF2132;
        private const uint ResultsFirstVSync = 0xFF23F0;
        private const uint ResultsExitFade = 0xFF24A8;
        private const uint VInterrupt = 0xFF2A50;
        private const int VIntRoutine = 0xFA40;

        internal const int TimeStones = 0x0F20;
        internal const int CurrentSpecialStage = 0x0F21;

        private readonly IDisposable stageStart;
        private readonly IDisposable resultsStart;
        private readonly IDisposable resultsExit;
        private readonly IDisposable vint;
        private Program pending;
        private bool armed;
        private bool exit;
        private bool resultsSetup;
        private Program current;

        internal enum Program { None, Stage, Results }

        internal ScdSpecialRunObserver(IGpgxHost host)
        {
            bool IsSpecialProgram() => S1Ram.U32(host, ScdVIntServiceObserver.Level6TargetRam) == VInterrupt
                && S1Ram.U32(host, (int)(VInterrupt & 0xFFFF)) == 0x48E7FFFE;
            stageStart = host.RegisterExecuteCallback(StageFirstVSync, () =>
            {
                if (armed && IsSpecialProgram()
                    && S1Ram.U32(host, (int)(StageFirstVSync & 0xFFFF)) == 0x61002004)
                    pending = Program.Stage;
            });
            resultsStart = host.RegisterExecuteCallback(ResultsFirstVSync, () =>
            {
                if (current == Program.Stage && IsSpecialProgram()
                    && S1Ram.U32(host, (int)(ResultsFirstVSync & 0xFFFF)) == 0x61001D46)
                    pending = Program.Results;
            });
            resultsExit = host.RegisterExecuteCallback(ResultsExitFade, () =>
            {
                if (current == Program.Results && IsSpecialProgram()
                    && S1Ram.U32(host, (int)(ResultsExitFade & 0xFFFF)) == 0x61001A72)
                    exit = true;
            });
            vint = host.RegisterExecuteCallback(VInterrupt, () =>
            {
                if (pending == Program.None || !IsSpecialProgram() || (S1Ram.U8(host, 0x0F00) & 1) == 0)
                    return;
                int routine = S1Ram.U16(host, VIntRoutine);
                if (routine != (pending == Program.Stage ? 0 : 5))
                    throw new InvalidDataException("Unexpected special-stage entry V-INT routine " + routine);
                current = pending;
                pending = Program.None;
            });
        }

        internal void Arm() => armed = true;

        internal Program CloseRow(IGpgxHost host, out bool finished)
        {
            // Results sets routine 6 before the whiteout. This is an intra-program
            // gap, while the later level return is a distinct disc load.
            Program sampled = current;
            if (sampled == Program.Stage && S1Ram.U16(host, VIntRoutine) == 6)
                resultsSetup = true;
            if (sampled == Program.Stage && resultsSetup) sampled = Program.None;
            finished = exit;
            if (exit)
            {
                current = Program.None;
                exit = false;
                armed = false;
                resultsSetup = false;
            }
            return sampled;
        }

        public void Dispose()
        {
            vint.Dispose();
            resultsExit.Dispose();
            resultsStart.Dispose();
            stageStart.Dispose();
        }
    }

    internal sealed class ScdSpecialRunCapture : IDisposable
    {
        private const string StageProfile = "scd_special_stage";
        private const string ResultsProfile = "scd_special_results";
        private readonly string directory;
        private readonly int offset;
        private readonly int stageIndex;
        private readonly bool results;
        private readonly StreamWriter physics;
        private int rows;

        internal ScdSpecialRunCapture(string output, int segmentIndex, int offset, int stageIndex, bool results)
        {
            this.offset = offset;
            this.stageIndex = stageIndex;
            this.results = results;
            string name = segmentIndex.ToString("D3", CultureInfo.InvariantCulture) + (results ? "-results" : "-special");
            directory = Path.Combine(output, name);
            Directory.CreateDirectory(directory);
            physics = new StreamWriter(Path.Combine(directory, "physics.csv"), false, new UTF8Encoding(false)) { NewLine = "\n" };
            physics.WriteLine(results
                ? "frame,input,score,lives,ring_bonus,time_bonus,extra_lives,time_stones,next_special_stage,complete"
                : "frame,input,x,y,z,x_speed,y_speed,routine,flags,animation,mapping_frame,timer_fraction");
        }

        internal void Sample(Bk2Frame input, IGpgxHost host, IScdProgramRamReader sub, bool finished)
        {
            int ReadSubWord(int at) => (sub.ReadProgramRamByte(at) << 8) | sub.ReadProgramRamByte(at + 1);
            uint ReadSubLong(int at) => ((uint)ReadSubWord(at) << 16) | (uint)ReadSubWord(at + 2);
            uint[] observation = results
                // SPMM Results and AddScore (Main.asm:279-414, 433-452).
                ? new[] { S1Ram.U32(host, 0x1518), (uint)S1Ram.U8(host, 0x1508), S1Ram.U32(host, 0x24B2),
                    S1Ram.U32(host, 0x24AE), (uint)S1Ram.U16(host, 0xFA48),
                    (uint)S1Ram.U8(host, ScdSpecialRunObserver.TimeStones),
                    (uint)S1Ram.U8(host, ScdSpecialRunObserver.CurrentSpecialStage), finished ? 1u : 0u }
                // SPSS sonicObject and timerFrames (src/Special Stage/Sub.asm:30-55, 87-192).
                : new[] { ReadSubLong(0x3C01C), ReadSubLong(0x3C020), ReadSubLong(0x3C024),
                    ReadSubLong(0x3C030), ReadSubLong(0x3C034), (uint)sub.ReadProgramRamByte(0x3C003),
                    (uint)sub.ReadProgramRamByte(0x3C002), (uint)sub.ReadProgramRamByte(0x3C00A),
                    (uint)sub.ReadProgramRamByte(0x3C00B), (uint)sub.ReadProgramRamByte(0x3E317) };
            physics.Write(rows++.ToString("X", CultureInfo.InvariantCulture));
            physics.Write(',');
            int pad = (input.P1Up ? 1 : 0) | (input.P1Down ? 2 : 0)
                | (input.P1Left ? 4 : 0) | (input.P1Right ? 8 : 0)
                | (input.P1B ? 0x10 : 0) | (input.P1C ? 0x20 : 0)
                | (input.P1A ? 0x40 : 0) | (input.P1Start ? 0x80 : 0);
            physics.Write(pad.ToString("X", CultureInfo.InvariantCulture));
            foreach (uint value in observation)
            {
                physics.Write(',');
                physics.Write(value.ToString("X", CultureInfo.InvariantCulture));
            }
            physics.WriteLine();
        }

        internal JObject Finish(ScdTraceInputs inputs, string date, bool compress)
        {
            Dispose();
            if (rows == 0) throw new InvalidDataException("Empty Sonic CD special program segment.");
            string file = Path.Combine(directory, "physics.csv");
            if (compress)
            {
                new TracePayloadCompressor(0).CompressAndVerify(file, file + TracePayloadCompressor.GzipExtension);
                File.Delete(file);
            }
            var segment = new JObject
            {
                ["dir"] = Path.GetFileName(directory),
                ["kind"] = results ? "special_stage_results" : "special_stage",
                ["trace_profile"] = results ? ResultsProfile : StageProfile,
                ["special_stage_index"] = stageIndex,
                ["bk2_frame_offset"] = offset,
                ["trace_frame_count"] = rows
            };
            var metadata = (JObject)segment.DeepClone();
            metadata.Remove("dir");
            metadata.Remove("kind");
            metadata["trace_schema"] = TraceContract.Schema;
            metadata["recorder"] = TraceContract.NativeRecorder;
            metadata["recorder_version"] = TraceContract.RecorderVersion;
            metadata["game"] = ScdTraceMetadataWriter.Game;
            metadata["source_bk2"] = inputs.MovieName;
            metadata["source_bk2_sha256"] = inputs.MovieSha256;
            metadata["recording_date"] = date;
            File.WriteAllText(Path.Combine(directory, "metadata.json"), metadata + "\n", new UTF8Encoding(false));
            return segment;
        }

        public void Dispose() => physics.Dispose();
    }
}
