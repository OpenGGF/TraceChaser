using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;

namespace OpenGGF.BizHawk.Headless
{
    /// <summary>Shares the native VInt_0 saved-PC observation between the
    /// comparison-only sprite scaler pair and the ordinary KosM tail cut.</summary>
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
        private int moduleStepPendingSince = -1;
        private int moduleStepAt = -1;
        private int moduleInterruptAt = -1;
        private uint moduleReturnPc;
        private int previousRow = -1;
        private int previousPhysicalFrame = -1;
        private int previousLevelCounter;
        private int previousLag;
        private int previousVint;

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
                // LevelLoop after Wait_VSync, through the JSR of
                // Process_Kos_Module_Queue (sonic3k.asm:7921-7940).
                hooks.Add(host.RegisterExecuteCallback(0x6520, () =>
                    moduleStepPendingSince = host.CompletedFrame));
                hooks.Add(host.RegisterExecuteCallback(0x6576, () =>
                    moduleStepPendingSince = -1));
                hooks.Add(host.RegisterExecuteCallback(0x657C, () =>
                    moduleStepAt = host.CompletedFrame));
                // VInt (sonic3k.asm:532-536), before its register save.
                hooks.Add(host.RegisterExecuteCallback(0x584, () =>
                {
                    int frame = host.CompletedFrame;
                    bool insideObjectPass = objectPassStartedAt >= 0 && frame == objectPassStartedAt + 1;
                    bool beforeModuleStep = moduleStepPendingSince >= 0 && frame == moduleStepPendingSince + 1;
                    if ((!insideObjectPass && !beforeModuleStep) || host.ReadMainRamByte(0xF62A) != 0) return;
                    int sp = (int)(registers.ReadCpuRegister("M68K A7") & 0xFFFF);
                    uint pc = S3KRam.U32(host, (sp + 2) & 0xFFFF);
                    if (insideObjectPass && pc >= ScalerStart && pc < ScalerEnd)
                    {
                        returnPc = interruptedAt == frame ? 0 : pc;
                        interruptedAt = frame;
                    }
                    if (beforeModuleStep && IsAuditedModuleCut(pc, insideObjectPass))
                    {
                        moduleReturnPc = moduleInterruptAt == frame ? 0 : pc;
                        moduleInterruptAt = frame;
                    }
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

        private static bool IsAuditedModuleCut(uint pc, bool insideObjectPass)
        {
            // sub_1AAFC can resume inside its dispatched Obj_DashDust,
            // at the next slot or on the final RTS (sonic3k.asm:33994-33998,
            // 36024-36035). Require LevelLoop's active Process_Sprites
            // call before the module step (sonic3k.asm:7926-7940).
            if (pc == 0x18B3E || pc == 0x1AB04 || pc == 0x1AB0C) return insideObjectPass;

            // Screen-event palette search and block mapping read
            // (sonic3k.asm:112726-112748,102784-102796).
            return pc == 0x5502C || pc == 0x4EA5E;
        }

        internal string ObserveLevelRow(int row, out string moduleHold)
        {
            int physicalFrame = host.CompletedFrame;
            int levelCounter = S3KRam.U16(host, S3KRam.LevelFrameCounter);
            int lag = S3KRam.U16(host, S3KRam.LagFrameCount);
            int vint = S3KRam.U16(host, S3KRam.VblankWord);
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
            moduleHold = row >= 2 && adjacentHeldRow && ((vint - previousVint) & 0xFFFF) == 1
                && moduleReturnPc != 0
                && moduleInterruptAt == physicalFrame - 1 && moduleStepAt == moduleInterruptAt
                ? string.Format(CultureInfo.InvariantCulture,
                    "{{\"event\":\"s3k_level_loop_module_hold\",\"raw_frame\":{0},\"vint_return_pc\":{1}}}",
                    row, moduleReturnPc)
                : null;
            previousRow = row;
            previousPhysicalFrame = physicalFrame;
            previousLevelCounter = levelCounter;
            previousLag = lag;
            previousVint = vint;
            return observation;
        }

        public void Dispose()
        {
            foreach (IDisposable hook in hooks) hook.Dispose();
            hooks.Clear();
        }
    }
}
