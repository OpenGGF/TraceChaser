using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace OpenGGF.BizHawk.Headless
{
    /// <summary>Records the first armed USA TITLEM VSync through its return to IPX.</summary>
    internal sealed class ScdTitleRunCapture : IDisposable
    {
        // TITLEM relocates to $FF2000 and installs this vector itself in Start
        // (src/Title Screen/Main.asm:132-137,354-359,436-465).
        private const uint VInterrupt = 0xFF22AA;
        private const int IpxVSync = 0x0F00;
        private const int VIntRoutine = 0xFA40;
        private const int VIntCounter = 0xFA44;
        private const int ExitFlag = 0xFA0E;
        private readonly IDisposable interrupt;
        private int entries;
        private int armedRoutine = -1;
        private readonly List<string> observations = new List<string> { "frame,vint_counter,vint_routine" };
        private readonly List<string> lagEvents = new List<string>();

        internal int Offset { get; private set; } = -1;
        internal int End { get; private set; } = -1;

        internal ScdTitleRunCapture(IGpgxHost host)
        {
            interrupt = host.RegisterExecuteCallback(VInterrupt, () =>
            {
                if (!OwnsInterrupt(host)) return;
                entries++;
                if ((S1Ram.U8(host, IpxVSync) & 1) != 0)
                    armedRoutine = S1Ram.U16(host, VIntRoutine);
            });
        }

        private static bool OwnsInterrupt(IGpgxHost host) =>
            S1Ram.U32(host, ScdVIntServiceObserver.Level6TargetRam) == VInterrupt
            && S1Ram.U32(host, (int)(VInterrupt & 0xFFFF)) == 0x48E7FFFE;

        internal void CloseRow(IGpgxHost host, int movieRow)
        {
            int rowEntries = entries;
            int routine = armedRoutine;
            entries = 0;
            armedRoutine = -1;
            if (End >= 0 || (Offset < 0 && routine < 0)) return;
            if (rowEntries != 1 || routine > 5)
                throw new InvalidDataException("Unqualified TITLEM service at BK2 row " + movieRow);
            if (Offset < 0) Offset = movieRow;
            int row = movieRow - Offset;
            observations.Add(string.Format(CultureInfo.InvariantCulture, "{0},{1},{2}",
                row, S1Ram.U16(host, VIntCounter), routine));
            if (routine < 0)
            {
                lagEvents.Add(new JObject
                {
                    ["event"] = "title_lag",
                    ["raw_frame"] = row,
                    ["handler"] = "vint_lag"
                }.ToString(Formatting.None));
            }
            if (!OwnsInterrupt(host))
            {
                if (routine < 0 || S1Ram.U8(host, ExitFlag) != 1)
                    throw new InvalidDataException("Expected TITLEM to return New Game on an ordinary service.");
                End = movieRow + 1;
            }
        }

        internal JObject Finish(string output, ScdTraceInputs inputs, string date, bool compress)
        {
            if (End < 0) throw new InvalidDataException("Missing qualified TITLEM New Game exit.");
            string directory = Path.Combine(output, "000-title");
            Directory.CreateDirectory(directory);
            ScdRunCapture.WriteTiming(directory, "physics.csv", observations, compress);
            ScdRunCapture.WriteTiming(directory, "title_lag_timing.jsonl", lagEvents, compress);
            int count = End - Offset;
            var metadata = new JObject
            {
                ["trace_schema"] = TraceContract.Schema,
                ["recorder"] = TraceContract.NativeRecorder,
                ["recorder_version"] = TraceContract.RecorderVersion,
                ["game"] = ScdTraceMetadataWriter.Game,
                ["trace_profile"] = "scd_title",
                ["recording_date"] = date,
                ["source_bk2"] = inputs.MovieName,
                ["source_bk2_sha256"] = inputs.MovieSha256,
                ["bk2_frame_offset"] = Offset,
                ["trace_frame_count"] = count
            };
            File.WriteAllText(Path.Combine(directory, "metadata.json"), metadata.ToString() + "\n");
            return new JObject
            {
                ["kind"] = "title_screen",
                ["trace_profile"] = "scd_title",
                ["dir"] = "000-title",
                ["bk2_frame_offset"] = Offset,
                ["trace_frame_count"] = count
            };
        }

        public void Dispose() => interrupt.Dispose();
    }
}
