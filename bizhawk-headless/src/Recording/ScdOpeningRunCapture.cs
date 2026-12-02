using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;

namespace OpenGGF.BizHawk.Headless
{
    /// <summary>Cold TITLEM, the first natural opening-film visit, then a bounded returning TITLEM.</summary>
    internal static class ScdOpeningRunCapture
    {
        private const uint OpeningStart = 0xFF2020;
        private const uint FirstBankAcquired = 0xFF20BA;
        private const uint OpeningReturn = 0xFF2100;
        private const uint OpeningVInterrupt = 0xFF25DC;

        internal static void Capture(Bk2Movie movie, IGpgxHost host, ScdTraceInputs inputs, string date,
            string output, string runId, bool compress, IReadOnlyDictionary<string, string> discWork,
            ScdAttractRunTail attract = null)
        {
            int row = 0, opened = -1, firstBank = -1, returned = -1;
            using (var cold = new ScdTitleRunCapture(host, 0xFF))
            using (host.RegisterExecuteCallback(OpeningStart, () =>
            {
                // OPEN_M Start clears vintRoutine before installing its vector (Main (Opening).asm:76-85).
                if (OwnsOpening(host, OpeningStart, 0x4278FA40))
                    Observe(ref opened, row, cold.End >= 0);
            }))
            using (host.RegisterExecuteCallback(FirstBankAcquired, () =>
            {
                // The return from Start's WaitWordRAMSwap, before MainLoop (Main (Opening).asm:119-126).
                if (OwnsOpening(host, FirstBankAcquired, 0x4278FA40)
                    && S1Ram.U32(host, ScdVIntServiceObserver.Level6TargetRam) == OpeningVInterrupt)
                    Observe(ref firstBank, row, opened >= 0);
            }))
            using (host.RegisterExecuteCallback(OpeningReturn, () =>
            {
                if (OwnsOpening(host, OpeningReturn, 0x4E7511FC)
                    && S1Ram.U32(host, ScdVIntServiceObserver.Level6TargetRam) == OpeningVInterrupt)
                    Observe(ref returned, row, firstBank >= 0);
            }))
            {
                ScdTitleRunCapture returning = null;
                try
                {
                    foreach (Bk2Frame input in movie.OpenFrameStream())
                    {
                        if (input.Reset || input.Power || (cold.End >= 0 && (returning == null || attract != null) && input.P1Start))
                            throw new InvalidDataException("Opening run must follow the natural power-on film visit.");
                        S1TraceCaptureRunner.ApplyFrame(input, host);
                        attract?.BeginRow(row);
                        host.Advance();
                        ScdTraceCaptureRunner.RequireCompleted(host, row + 1);
                        attract?.EndRow();
                        cold.CloseRow(host, row);
                        returning?.CloseRow(host, row);
                        if (returned == row) returning = new ScdTitleRunCapture(host, attract == null ? (int?)null : 0xFF);
                        if (returning?.End >= 0) attract?.CloseRow(input, row);
                        row++;
                    }
                    if (returning == null || returning.Offset <= returned || firstBank <= opened)
                        throw new InvalidDataException("Missing independently qualified opening and returning-title services.");
                    ScdTraceCaptureRunner.RequireCompleted(host, movie.FrameCount);

                    var segments = new JArray
                    {
                        cold.Finish(output, inputs, date, compress),
                        returning.Finish(output, inputs, date, compress, "001-title", row)
                    };
                    var transitions = new JArray();
                    ScdRunCapture.AddTransition(transitions, 1, "opening_return", cold.End);
                    var timing = new List<string>
                    {
                        ScdDiscWork.Format(opened, 0, ScdDiscWork.Role.RunMMD, discWork["OPEN_M"]),
                        ScdDiscWork.Format(firstBank, 1, ScdDiscWork.Role.StreamStart, discWork["OPN.STM"]),
                        ScdDiscWork.Format(returning.Offset, 2, ScdDiscWork.Role.RunMMD, discWork["TITLEM"])
                    };
                    attract?.Finish(segments, transitions, timing, returning.End, row);
                    ScdRunCapture.WriteTiming(output, ScdDiscWork.FileName, timing, compress);
                    ScdRunCapture.WriteManifest(output, runId, inputs, segments, transitions);
                }
                finally { returning?.Dispose(); }
            }
        }

        private static void Observe(ref int value, int row, bool qualified)
        {
            if (value >= 0 || !qualified)
                throw new InvalidDataException("Unqualified or repeated opening service at BK2 row " + row);
            value = row;
        }

        // MMD signature, relocated entry jump and opcode from the verified USA OPEN_M file.
        private static bool OwnsOpening(IGpgxHost host, uint address, uint opcode) =>
            S1Ram.U32(host, 0x2010) == 0x4F706E69 && S1Ram.U32(host, 0x2000) == 0x4EF900FF
            && S1Ram.U32(host, (int)(address & 0xFFFF)) == opcode;
    }
}
