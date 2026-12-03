using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;

namespace OpenGGF.BizHawk.Headless
{
    /// <summary>
    /// The natural ending after a Metallic Madness act 3 exit: GameDone's selection, ENDING.MMD's Start and first
    /// whole bank, natural retirement to IPX and the returning TITLEM's first armed service.
    /// </summary>
    internal sealed class ScdEndingRunTail : IDisposable
    {
        // IPX resident V-INT (RunMMD resets _LEVEL6 to VInterrupt after a program returns, IPX.asm:1372-1387).
        private const uint IpxVInterrupt = 0xFF0BE4;
        // ENDING.MMD relocates to $FF2000 (WORKRAMFILE): Start jumps to Ending_StartupInitialize, which installs
        // Ending_VBlankInterrupt (FMV/Main (Ending).asm:11-35).
        private const uint EndingStartup = 0xFF2020;
        private const uint EndingVInterrupt = 0xFF27F8;
        // The return from Start's Ending_WaitWordRamSwap, before Ending_MainStateLoop (FMV/Main (Ending).asm:52-64).
        private const uint FirstBankAcquired = 0xFF20D2;
        // Ending_ImageStartupInitialize installs the resident image program's V-INT (FMV/Main (Ending).asm:65-97).
        private const uint ImageVInterrupt = 0xFFC1BA;
        private const int EndingId = 0x0F24;
        private const int IpxStart = 0x0000, IpxEnd = 0x1000;   // IPX's MMD image: WORKRAM, $1000 bytes (IPX.asm:16-18)
        private const int ScmdBadEnd = 0x93, ScmdGoodEnd = 0x94;

        private readonly IGpgxHost host;
        private readonly IReadOnlyDictionary<string, string> discWork;
        private readonly List<IDisposable> hooks = new List<IDisposable>();
        private ScdTitleRunCapture returning;
        private int row = -1;
        private int restored = -1, selected = -1, started = -1, firstBank = -1, image = -1, returned = -1;
        private bool good;

        internal int SourceEnd { get; }
        internal bool Committed => restored >= 0 || selected >= 0;

        internal ScdEndingRunTail(IGpgxHost host, IReadOnlyDictionary<string, string> discWork, int sourceEnd)
        {
            this.host = host;
            this.discWork = discWork;
            SourceEnd = sourceEnd;
            try
            {
                // GameDone's two ending branches (IPX.asm:311-326): move.b #0/$7F,endingID; move.w #SCMD,d0; bsr.w RunMMD.
                hooks.Add(host.RegisterExecuteCallback(FindBranch(0x00, ScmdBadEnd), () => Select(false)));
                hooks.Add(host.RegisterExecuteCallback(FindBranch(0x7F, ScmdGoodEnd), () => Select(true)));
                hooks.Add(host.RegisterExecuteCallback(EndingStartup, () =>
                {
                    if (!OwnsEnding(EndingStartup)) return;
                    if (selected < 0 || S1Ram.U8(host, EndingId) != (good ? 0x7F : 0x00))
                        throw new InvalidDataException("ENDING.MMD started without GameDone's selection at BK2 row " + row);
                    Observe(ref started, restored >= 0 && selected >= restored);
                }));
                hooks.Add(host.RegisterExecuteCallback(FirstBankAcquired, () =>
                {
                    if (OwnsEnding(FirstBankAcquired) && Vector() == EndingVInterrupt)
                        Observe(ref firstBank, started >= 0);
                }));
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        /// <summary>Called for every physical row after the act 3 source member closed.</summary>
        internal void CloseRow(int movieRow)
        {
            row = movieRow + 1;
            if (returning != null)
            {
                returning.CloseRow(host, movieRow);
                return;
            }
            uint vector = Vector();
            if (restored < 0)
            {
                if (vector == IpxVInterrupt) restored = movieRow;
                return;
            }
            if (started == movieRow && vector != EndingVInterrupt)
                throw new InvalidDataException("ENDING.MMD Start did not install its V-INT at BK2 row " + movieRow);
            if (firstBank >= 0 && image < 0 && vector == ImageVInterrupt) image = movieRow;
            if (image >= 0 && vector == IpxVInterrupt)
            {
                returned = movieRow;
                returning = new ScdTitleRunCapture(host, null);
            }
        }

        internal void Finish(string output, ScdTraceInputs inputs, string date, bool compress, JArray segments,
            JArray transitions, List<string> timing, ref int discOrdinal, int movieEnd)
        {
            if (returning == null || returning.Offset < 0 || returning.Offset <= returned)
                throw new InvalidDataException("The ending run must finish inside its naturally returning TITLEM.");
            int destination = segments.Count;
            segments.Add(returning.Finish(output, inputs, date, compress, destination.ToString("D3") + "-title", movieEnd));
            ScdRunCapture.AddTransition(transitions, destination, "ending_return", SourceEnd);
            timing.Add(ScdDiscWork.Format(started, discOrdinal++, ScdDiscWork.Role.RunMMD, discWork["ENDING"]));
            timing.Add(ScdDiscWork.Format(firstBank, discOrdinal++, ScdDiscWork.Role.StreamStart,
                discWork[good ? "GOODEND.STM" : "BADEND.STM"]));
            timing.Add(ScdDiscWork.Format(returning.Offset, discOrdinal++, ScdDiscWork.Role.RunMMD, discWork["TITLEM"]));
        }

        /// <summary>Provenance rows for the capture report; never written to the fixture.</summary>
        internal string Witness() => "ending witness: ipx_restored=" + restored + " game_done=" + selected
            + " ending=" + (good ? "good" : "bad") + " start=" + started + " first_bank=" + firstBank
            + " image=" + image + " returned=" + returned + " title=" + (returning?.Offset ?? -1);

        private void Select(bool goodEnding)
        {
            // RunMMD's vector reset and GameDone can share one frame; Start checks the order at row granularity.
            if (selected >= 0)
                throw new InvalidDataException("Unqualified or repeated GameDone selection at BK2 row " + row);
            selected = row;
            good = goodEnding;
        }

        private void Observe(ref int value, bool qualified)
        {
            if (value >= 0 || !qualified)
                throw new InvalidDataException("Unqualified or repeated ending service at BK2 row " + row);
            value = row;
        }

        private uint Vector() => S1Ram.U32(host, ScdVIntServiceObserver.Level6TargetRam);

        // MMD entry jump to the relocated startup, "Endi" from the USA ENDING.MMD title, and the opcode at the site.
        private bool OwnsEnding(uint address) =>
            S1Ram.U32(host, 0x2000) == 0x4EF900FF && S1Ram.U16(host, 0x2004) == (int)(EndingStartup & 0xFFFF)
            && S1Ram.U32(host, 0x2010) == 0x456E6469 && S1Ram.U32(host, (int)(address & 0xFFFF)) == 0x4278FA40;

        private uint FindBranch(int id, int command)
        {
            uint found = 0;
            for (int at = IpxStart; at + 18 <= IpxEnd; at += 2)
            {
                if (S1Ram.U16(host, at) != 0x13FC || S1Ram.U16(host, at + 2) != id
                    || (S1Ram.U16(host, at + 4) != 0x00FF && S1Ram.U16(host, at + 4) != 0xFFFF)
                    || S1Ram.U16(host, at + 6) != EndingId || S1Ram.U16(host, at + 8) != 0x303C
                    || S1Ram.U16(host, at + 10) != command || S1Ram.U16(host, at + 12) != 0x6100
                    || !ReturnsAfterReplayTest(at))
                    continue;
                if (found != 0) throw new InvalidDataException("Ambiguous resident GameDone ending branch.");
                found = 0xFF0000u + (uint)at;
            }
            if (found == 0) throw new InvalidDataException("Missing resident GameDone ending branch " + command.ToString("X2"));
            return found;
        }

        // GameDone's branches end tst.b mmdReturnCode; bmi.s <branch>; rts (IPX.asm:311-326). Visual Mode's copies of
        // the same three instructions continue to its menu instead (IPX.asm:1176-1199).
        private bool ReturnsAfterReplayTest(int at)
        {
            foreach (int bmi in new[] { at + 20, at + 22 })
            {
                int word = S1Ram.U16(host, bmi);
                if (word >> 8 == 0x6B && bmi + 2 + (sbyte)(word & 0xFF) == at && S1Ram.U16(host, bmi + 2) == 0x4E75)
                    return true;
            }
            return false;
        }

        public void Dispose()
        {
            returning?.Dispose();
            foreach (var hook in hooks) hook.Dispose();
            hooks.Clear();
        }
    }
}
