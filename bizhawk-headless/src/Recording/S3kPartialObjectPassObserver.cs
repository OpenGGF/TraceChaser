using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;

namespace OpenGGF.BizHawk.Headless
{
    /// <summary>Observes completed LevelLoop samples after a VInt_0 interruption
    /// in the audited sprite scaler. The event is comparison evidence only.</summary>
    internal sealed class S3kPartialObjectPassObserver : IDisposable
    {
        private const uint ScalerStart = 0x246DA; // sub_246DA
        private const uint ScalerEnd = 0x249BA;   // first unaudited scaler branch
        private readonly IGpgxHost host;
        private readonly List<IDisposable> hooks = new List<IDisposable>();
        private int objectPassStartedAt = -1;
        private int interruptedAt = -1;
        private int finishedAt = -1;
        private uint returnPc;
        private int previousRow = -1;
        private int previousPhysicalFrame = -1;
        private int previousLevelCounter;
        private int previousLag;

        internal static S3kPartialObjectPassObserver TryOpen(IGpgxHost host, byte[] rom)
        {
            var registers = host as ICpuRegisterReader;
            if (registers == null) return null;
            using (SHA1 sha = SHA1.Create())
            {
                string identity = BitConverter.ToString(sha.ComputeHash(rom)).Replace("-", "");
                if (identity != "CFBF98C36C776677290A872547AC47C53D2761D6") return null;
            }
            return new S3kPartialObjectPassObserver(host, registers);
        }

        internal S3kPartialObjectPassObserver(IGpgxHost host, ICpuRegisterReader registers)
        {
            this.host = host;
            try
            {
                // LevelLoop (sonic3k.asm:7916-7953), before and after
                // Process_Sprites, and its next ordinary entry.
                hooks.Add(host.RegisterExecuteCallback(0x653A, () =>
                    objectPassStartedAt = host.CompletedFrame));
                hooks.Add(host.RegisterExecuteCallback(0x6540, () =>
                    objectPassStartedAt = -1));
                hooks.Add(host.RegisterExecuteCallback(0x650C, () =>
                {
                    if (interruptedAt == host.CompletedFrame && returnPc != 0)
                        finishedAt = interruptedAt;
                }));
                // VInt (sonic3k.asm:532-536), before its register save.
                hooks.Add(host.RegisterExecuteCallback(0x584, () =>
                {
                    int frame = host.CompletedFrame;
                    if (objectPassStartedAt < 0 || frame != objectPassStartedAt + 1
                        || host.ReadMainRamByte(0xF62A) != 0) return;
                    int sp = (int)(registers.ReadCpuRegister("M68K A7") & 0xFFFF);
                    uint pc = S3KRam.U32(host, (sp + 2) & 0xFFFF);
                    if (pc < ScalerStart || pc >= ScalerEnd) return;
                    // Repeated services within one advance cannot certify a single slice.
                    returnPc = interruptedAt == frame ? 0 : pc;
                    interruptedAt = frame;
                }));
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal void BeginSegment()
        {
            previousRow = -1;
        }

        internal string ObserveLevelRow(int row)
        {
            int physicalFrame = host.CompletedFrame;
            int levelCounter = S3KRam.U16(host, S3KRam.LevelFrameCounter);
            int lag = S3KRam.U16(host, S3KRam.LagFrameCount);
            bool finishedHere = returnPc != 0
                && finishedAt == physicalFrame - 1 && interruptedAt == finishedAt;
            bool adjacentHeldRow = previousRow >= 0 && row == previousRow + 1
                && physicalFrame == previousPhysicalFrame + 1
                && levelCounter == previousLevelCounter
                && ((lag - previousLag) & 0xFFFF) == 1;
            string observation = finishedHere && adjacentHeldRow
                ? string.Format(CultureInfo.InvariantCulture,
                    "{{\"frame\":{0},\"event\":\"partial_object_pass\","
                    + "\"partial_frame\":{1},\"vint_return_pc\":{2}}}",
                    row, previousRow, returnPc)
                : null;
            previousRow = row;
            previousPhysicalFrame = physicalFrame;
            previousLevelCounter = levelCounter;
            previousLag = lag;
            return observation;
        }

        public void Dispose()
        {
            foreach (IDisposable hook in hooks) hook.Dispose();
            hooks.Clear();
        }
    }
}
