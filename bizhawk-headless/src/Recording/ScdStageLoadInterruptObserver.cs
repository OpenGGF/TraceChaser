using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace OpenGGF.BizHawk.Headless
{
    /// <summary>Observes the stage clock's clear and actual V-INT entries before the first $08.</summary>
    internal sealed class ScdStageLoadInterruptObserver : IDisposable
    {
        internal const string EventName = "stage_load_interrupt_count";
        internal const int CodeOffset = 0x1400;
        internal const int CodeBytes = 0xC00;

        // LevelStart .ClearFlowers (Level/Main.asm:178-184), r5/main.asm:159-165,
        // r4/main.asm:146-152 and common/main.asm:184-190: clear $A00 bytes at $FF1600.
        private static readonly byte[] ClockClearCode = {
            0x43, 0xF9, 0x00, 0xFF, 0x16, 0x00, 0x70, 0x00, 0x32, 0x3C, 0x02, 0x7F,
            0x22, 0xC0, 0x51, 0xC9, 0xFF, 0xFC
        };
        private const int ClearInstructionOffset = 12;
        // The clock begins at $FF190A, across two successive aligned stores.
        // The $FF190C store clears its low word and finishes the clear.
        private const int ClockHighWord = 0x190A;
        private const uint LastClockStore = 0xFF190C;

        internal sealed class Program
        {
            internal readonly string Fingerprint;
            internal readonly string CodeDigest;
            internal readonly uint Clear;
            internal readonly uint Vector;
            internal readonly uint Handler;

            internal Program(byte[] image, string fingerprint)
            {
                Fingerprint = fingerprint;
                CodeDigest = Digest(image, CodeOffset);
                int clear = -1;
                for (int i = CodeOffset; i <= CodeOffset + CodeBytes - ClockClearCode.Length; i += 2)
                {
                    if (!Matches(image, i, ClockClearCode)) continue;
                    if (clear != -1) throw new InvalidDataException("Ambiguous Sonic CD stage clock clear.");
                    clear = i + ClearInstructionOffset;
                }
                if (clear == -1) throw new InvalidDataException("Unqualified Sonic CD stage clock clear.");
                Clear = ScdVIntServiceObserver.WordRam2MBase + (uint)clear;
                Vector = BigEndianLong(image, ScdVIntServiceObserver.MmdVIntOffset);
                int jump = ImageOffset(Vector, 6, image.Length);
                if (image[jump] != 0x4E || image[jump + 1] != 0xF9)
                    throw new InvalidDataException("Unqualified Sonic CD stage V-INT vector.");
                Handler = BigEndianLong(image, jump + 2);
                if (!Matches(image, ImageOffset(Handler, 8, image.Length), ScdVIntServiceObserver.VInterruptPrologue))
                    throw new InvalidDataException("Unqualified Sonic CD stage V-INT handler.");
            }

            private static int ImageOffset(uint address, int size, int imageSize)
            {
                uint start = ScdVIntServiceObserver.WordRam2MBase;
                if (address < start || address - start > imageSize - size)
                    throw new InvalidDataException("Stage code pointer is outside the verified program.");
                return (int)(address - start);
            }

            private static uint BigEndianLong(byte[] bytes, int offset)
            {
                return (uint)bytes[offset] << 24 | (uint)bytes[offset + 1] << 16
                    | (uint)bytes[offset + 2] << 8 | bytes[offset + 3];
            }
        }

        private readonly IGpgxHost host;
        private readonly ICpuRegisterReader cpu;
        private readonly IScdWordRamReader wordRam;
        private readonly Dictionary<string, Program> programs;
        private readonly List<IDisposable> hooks = new List<IDisposable>();
        private Program active;
        private int row;
        private int clearRow;
        private int count;
        private int graphicsWaits;
        private int fadeWaits;
        private int lastInterruptRow;
        private int firstServiceRow;

        internal ScdStageLoadInterruptObserver(IGpgxHost host, IScdWordRamReader wordRam,
            IEnumerable<Program> stagePrograms)
        {
            this.host = host;
            this.wordRam = wordRam;
            cpu = host as ICpuRegisterReader
                ?? throw new InvalidDataException("Sonic CD stage clock clear needs the reviewed A1 observation.");
            programs = stagePrograms.ToDictionary(program => program.CodeDigest);
            try
            {
                foreach (uint address in programs.Values.Select(program => program.Clear).Distinct())
                    hooks.Add(host.RegisterExecuteCallback(address, () => ClearClock(address)));
                foreach (uint address in programs.Values.Select(program => program.Handler).Distinct())
                    hooks.Add(host.RegisterExecuteCallback(address, () => EnterInterrupt(address)));
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private void ClearClock(uint address)
        {
            // Different stage programs can execute unrelated code at these same addresses.
            int offset = (int)(address - ScdVIntServiceObserver.WordRam2MBase) - ClearInstructionOffset;
            for (int i = 0; i < ClockClearCode.Length; i++)
                if (wordRam.ReadWordRam2MByte(offset + i) != ClockClearCode[i]) return;
            if ((cpu.ReadCpuRegister("M68K A1") & 0xFFFFFF) != LastClockStore) return;
            var bytes = new byte[CodeOffset + CodeBytes];
            for (int i = CodeOffset; i < bytes.Length; i++) bytes[i] = wordRam.ReadWordRam2MByte(i);
            if (!programs.TryGetValue(Digest(bytes, CodeOffset), out var installed))
                throw new InvalidDataException("Sonic CD clock clear reached unqualified stage code.");
            if (active != null || installed.Clear != address || S1Ram.U8(host, ScdRam.LevelStarted) != 0)
                throw new InvalidDataException("Unexpected Sonic CD stage clock clear.");
            VerifyInstalledHandler(installed);
            if (S1Ram.U16(host, ClockHighWord) != 0 || cpu.ReadCpuRegister("M68K D0") != 0)
                throw new InvalidDataException("Sonic CD clock stores do not establish a zero base.");
            active = installed;
            clearRow = row;
            count = 0;
            graphicsWaits = 0;
            fadeWaits = 0;
            lastInterruptRow = -1;
            firstServiceRow = -1;
        }

        private void EnterInterrupt(uint address)
        {
            if (active == null || active.Handler != address) return;
            VerifyInstalledHandler(active);
            if (row == lastInterruptRow || firstServiceRow != -1)
                throw new InvalidDataException("Unexpected or repeated Sonic CD initialization V-INT.");
            lastInterruptRow = row;
            int routine = S1Ram.U8(host, ScdRam.VIntRoutine);
            int started = S1Ram.U8(host, ScdRam.LevelStarted);
            if (routine == 0 && started == 0)
                count++;
            else if (routine == 0x0C && started == 0 && fadeWaits == 0)
                graphicsWaits++;
            else if (routine == 0x12 && started == 0 && graphicsWaits > 0)
                fadeWaits++;
            // FadeFromBlack and FadeFromWhite: d4 = 7*3, VSync before DBF
            // (Level/Palette Fade.asm:23-30,192-199 and common/palette_fade.asm:15-22,204-211).
            else if (routine == 8 && started == 1 && graphicsWaits > 0 && fadeWaits == 22)
                firstServiceRow = row;
            else
                throw new InvalidDataException("Unqualified Sonic CD initialization V-INT routine "
                    + routine.ToString("X2") + " at physical row " + row + ".");
        }

        internal void BeginRow(int physicalMovieRow) => row = physicalMovieRow;

        internal void EndRow()
        {
            if (active == null) return;
            VerifyInstalledHandler(active);
            if (firstServiceRow != -1 && firstServiceRow < row)
                throw new InvalidDataException("Unused Sonic CD stage initialization at physical row " + firstServiceRow + ".");
        }

        internal string Take(int row, int ordinal, string programFingerprint)
        {
            if (active == null || firstServiceRow != row || active.Fingerprint != programFingerprint
                || count > row - clearRow)
                throw new InvalidDataException("Missing or mismatched qualified Sonic CD stage initialization at row " + row + ".");
            active = null;
            return new JObject
            {
                ["event"] = EventName,
                ["raw_frame"] = row,
                ["ordinal"] = ordinal,
                ["load_fingerprint"] = programFingerprint,
                ["routine_zero_count"] = count
            }.ToString(Formatting.None);
        }

        internal void VerifyComplete()
        {
            if (active != null) throw new InvalidDataException("Unfinished or unused Sonic CD stage initialization.");
        }

        private void VerifyInstalledHandler(Program program)
        {
            var check = ScdVIntServiceObserver.ResolveInstalled(host, wordRam);
            if (check.Vector != program.Vector || check.Handler != program.Handler)
                throw new InvalidDataException("Sonic CD stage initialization V-INT handler changed.");
        }

        private static bool Matches(byte[] buffer, int offset, byte[] pattern)
        {
            for (int i = 0; i < pattern.Length; i++)
                if (buffer[offset + i] != pattern[i]) return false;
            return true;
        }

        private static string Digest(byte[] buffer, int offset)
        {
            using (var sha = SHA256.Create())
                return Convert.ToBase64String(sha.ComputeHash(buffer, offset, CodeBytes));
        }

        public void Dispose()
        {
            foreach (var hook in hooks) hook.Dispose();
            hooks.Clear();
        }
    }
}
