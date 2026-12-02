using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;

namespace OpenGGF.BizHawk.Headless
{
    /// <summary>The first ordinary USA demo and the naturally returning title.</summary>
    internal sealed class ScdAttractRunTail : IDisposable
    {
        private const string DemoProgram = "DEMO11A";
        private readonly IGpgxHost host;
        private readonly IScdWordRamReader wordRam;
        private readonly ScdTraceInputs inputs;
        private readonly string date, output;
        private readonly bool compress;
        private readonly IReadOnlyDictionary<string, string> discWork;
        private readonly ScdStageLoadInterruptObserver load;
        private ScdRunCapture.SegmentCapture demo;
        private ScdTitleRunCapture returning;
        private int entry = -1, end = -1;
        private string count;

        internal ScdAttractRunTail(IGpgxHost host, IScdWordRamReader wordRam, ScdTraceInputs inputs,
            string date, string output, bool compress, IReadOnlyDictionary<string, string> discWork,
            List<ScdStageLoadInterruptObserver.Program> initializationPrograms)
        {
            this.host = host;
            this.wordRam = wordRam;
            this.inputs = inputs;
            this.date = date;
            this.output = output;
            this.compress = compress;
            this.discWork = discWork;
            load = new ScdStageLoadInterruptObserver(host, wordRam, initializationPrograms);
        }

        internal void BeginRow(int row) => load.BeginRow(row);
        internal void EndRow() => load.EndRow();

        internal void CloseRow(Bk2Frame input, int row)
        {
            if (returning != null)
            {
                returning.CloseRow(host, row);
                return;
            }
            bool playing = ScdTraceCaptureRunner.InStageMainLoop(host)
                && S1Ram.U16(host, ScdRam.DemoMode) != 0;
            if (demo == null)
            {
                if (!playing) return;
                if (S1Ram.U16(host, ScdRam.LevelFrames) != 0
                    || S1Ram.U16(host, ScdRam.DebugMode) != 0)
                    throw new InvalidDataException("Attract demo started without a qualified entry.");
                entry = row + 1;
                demo = new ScdRunCapture.SegmentCapture(output, 2, entry,
                    ScdTraceCaptureRunner.ObserveStart(host, wordRam), host, wordRam, DemoProgram);
                return;
            }
            bool first = demo.IsFirstRow;
            // The final $08 still runs the object pass before LevelStart clears levelStarted
            // and demoMode (Level/Main.asm:397-406,19-35). This row belongs to the demo.
            bool main = demo.Sample(input, host);
            if (first)
            {
                if (!main || !playing) throw new InvalidDataException("Missing first demo gameplay service.");
                count = load.Take(entry, 0, discWork[DemoProgram]);
            }
            if (!playing)
            {
                if (!main || S1Ram.U8(host, ScdRam.LevelStarted) != 0
                    || S1Ram.U16(host, ScdRam.DemoMode) != 0)
                    throw new InvalidDataException("The demo did not retire on a qualified level iteration.");
                end = row + 1;
                returning = new ScdTitleRunCapture(host, null);
            }
        }

        internal void Finish(JArray segments, JArray transitions, List<string> timing, int secondTitleEnd, int movieEnd)
        {
            load.VerifyComplete();
            if (count == null || returning == null || returning.Offset < end)
                throw new InvalidDataException("The attract run must finish inside its naturally returning TITLEM.");
            segments.Add(demo.Finish(inputs, date, compress));
            segments.Add(returning.Finish(output, inputs, date, compress, "003-title", movieEnd));
            ScdRunCapture.AddTransition(transitions, 2, "demo_entry", secondTitleEnd);
            ScdRunCapture.AddTransition(transitions, 3, "demo_return", end);
            timing.Add(ScdDiscWork.Format(entry, 3, ScdDiscWork.Role.RunMMD, discWork[DemoProgram]));
            timing.Add(count);
            timing.Add(ScdDiscWork.Format(returning.Offset, 4, ScdDiscWork.Role.RunMMD, discWork["TITLEM"]));
        }

        public void Dispose()
        {
            returning?.Dispose();
            demo?.Dispose();
            load.Dispose();
        }
    }
}
