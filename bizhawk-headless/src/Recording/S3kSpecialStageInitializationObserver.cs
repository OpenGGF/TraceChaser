using System;
using System.Collections.Generic;
using System.IO;

namespace OpenGGF.BizHawk.Headless
{
    /// <summary>
    /// Observe SpecialStage on the verified locked-on cartridge. The last
    /// white-out service owns the mask row. The initial Wait_VSync can take
    /// an interrupt on one row and reach VInt_Done on the next. Only completed
    /// services count. No elapsed duration or clock value is an input.
    /// </summary>
    internal sealed class S3kSpecialStageInitializationObserver : IDisposable
    {
        internal const string FileName = "special_stage_initialization_timing.jsonl";
        private const string Setup = "special_stage_setup";
        private const string Tail = "special_stage_entry_tail";
        private enum Step
        {
            Outside, WhiteOut, Masked, Selected, Placed, Requested, Waiting,
            FirstEntry, FirstHandler, FirstDone, ZeroEntry, ZeroHandler, ZeroDone,
            Returned, ReturnedAfterZero, Playing
        }

        private readonly List<IDisposable> hooks = new List<IDisposable>();
        private readonly InitializationTimingEventEngine events = new InitializationTimingEventEngine();
        private readonly List<int> setupRows = new List<int>();
        private readonly IGpgxHost host;
        private readonly byte[] rom;
        private Step step;
        private int fadeRoutine = -1;
        private bool fadeCompleted;
        private bool maskRow;
        private bool firstWaitRow;
        private int[] selection;

        internal S3kSpecialStageInitializationObserver(IGpgxHost host, byte[] rom)
        {
            this.host = host ?? throw new ArgumentNullException("host");
            this.rom = rom ?? throw new ArgumentNullException("rom");
            S3kInitializationTimingObserver.RequireLockedOn(rom);
            try {
                // SpecialStage to loc_8454 (sonic3k.asm:10621-10761).
                Hook(0x81E8, () => {
                    Require(step == Step.WhiteOut && fadeCompleted, "mask without the final white-out service");
                    maskRow = true;
                    step = Step.Masked;
                });
                Hook(0x8652, SelectBoard);
                Hook(0x8454, () => Move(Step.Selected, Step.Placed));
                Hook(0x848C, () => {
                    Require(Routine == 0x1C, "initial wait has the wrong routine");
                    Move(Step.Placed, Step.Requested);
                });
                Hook(0x1D18, () => {
                    if (step == Step.WhiteOut || step == Step.Returned || step == Step.ReturnedAfterZero) return;
                    Require(Routine == 0x1C, "unexpected wait during setup");
                    Move(Step.Requested, Step.Waiting);
                    firstWaitRow = true;
                });
                // VInt after its NOP, VInt_1C, VInt_0_Main after the lag
                // increment, and VInt_Done (sonic3k.asm:532-561,591-603,926-935).
                Hook(0x586, Enter);
                Hook(0xC20, () => Move(Step.FirstEntry, Step.FirstHandler));
                Hook(0x60C, () => Move(Step.ZeroEntry, Step.ZeroHandler));
                Hook(0x5DC, Complete);
                Hook(0x8490, () => {
                    Require(step == Step.FirstDone || step == Step.ZeroDone, "incomplete first wait");
                    step = step == Step.ZeroDone ? Step.ReturnedAfterZero : Step.Returned;
                });
            }
            catch { Dispose(); throw; }
        }

        private int Routine { get { return host.ReadMainRamByte(0xF62A); } }

        private void Hook(uint pc, Action action)
        {
            var hook = host.RegisterExecuteCallback(pc, () => {
                if (step != Step.Outside && step != Step.Playing) action();
            });
            if (hook == null) throw new InvalidOperationException("missing SpecialStage execute hook");
            hooks.Add(hook);
        }

        private void SelectBoard()
        {
            // loc_8630 stores the resolved index, then selects the bank
            // before loc_8652 (sonic3k.asm:10893-10908).
            Move(Step.Masked, Step.Selected);
            int board = host.ReadMainRamByte(S3KRam.CurrentSpecialStage);
            int player = S3KRam.U16(host, S3KRam.PlayerMode);
            Require(board < 8 && player < 4 && S3KRam.U16(host, 0xFFAE) == 0, "unsupported board selection");
            selection = new[] { board, host.ReadMainRamByte(0xFFBB) == 0 ? 0 : 1, player };
        }

        private void Enter()
        {
            if (step == Step.WhiteOut) {
                fadeRoutine = Routine;
                return;
            }
            if (step == Step.Waiting && Routine == 0x1C) step = Step.FirstEntry;
            else if (step == Step.FirstDone && Routine == 0) step = Step.ZeroEntry;
            else Require(false, "unexpected interrupt entry");
        }

        private void Complete()
        {
            if (step == Step.WhiteOut) {
                fadeCompleted = fadeRoutine == 0x12;
                fadeRoutine = -1;
            } else if (step == Step.FirstHandler) step = Step.FirstDone;
            else Move(Step.ZeroHandler, Step.ZeroDone);
        }

        // Observe every physical boundary, including the entry and exit rows
        // omitted from a segment. Do not open an output for a run with no visits.
        internal void FlushFrame(int row, bool inStage, TextWriter output)
        {
            if (!inStage) {
                VerifyComplete();
                step = Step.Outside;
                return;
            }
            if (step == Step.Outside) step = Step.WhiteOut;
            fadeCompleted = false;
            if (step == Step.WhiteOut || step == Step.Playing) return;
            Require(host.ReadMainRamByte(S3KRam.GameMode) == S3KRam.GameModeSpecialStage,
                "startup left special-stage mode");
            if (maskRow) {
                Require(step == Step.Masked || step == Step.Selected, "mask overlaps the first wait");
                maskRow = false;
                return;
            }
            if (firstWaitRow) {
                Require(step == Step.Waiting || step == Step.FirstEntry || step == Step.FirstHandler,
                    "first service completed on the submission row");
                firstWaitRow = false;
                events.BeginLoad();
                Begin(Setup);
                // Earlier unserviced rows were observed before the native
                // board selection could be fingerprinted.
                foreach (int held in setupRows) events.FlushFrame(held, output);
                setupRows.Clear();
                events.ResumePhase();
                events.FlushFrame(row, output);
                Begin(Tail);
            } else if (events.ActivePhase == Tail) {
                Require(step == Step.Returned || step == Step.ReturnedAfterZero, "first wait did not close on the next row");
                if (step == Step.ReturnedAfterZero) events.ObserveZeroRoutineInterrupt();
                events.ResumePhase();
                events.FlushFrame(row, output);
                step = Step.Playing;
                selection = null;
            } else {
                // The routine-$1C request and Wait_VSync entry must share
                // the submission row. A split here cannot become a setup hold.
                Require(Routine == 0 && (step == Step.Masked || step == Step.Selected || step == Step.Placed),
                    "unexpected setup boundary");
                setupRows.Add(row);
            }
        }

        private void Begin(string phase)
        {
            events.BeginPhase(phase, InitializationTimingFingerprint.Compute(rom, phase,
                new[] { new InitializationTimingFingerprint.RegionSelection(0x81E8, 0x8490 - 0x81E8) }, selection));
        }

        private void Move(Step from, Step to)
        {
            Require(step == from, "unexpected transition to " + to);
            step = to;
        }

        private void Require(bool valid, string reason)
        {
            if (!valid) throw new InvalidOperationException("SpecialStage " + reason
                + " at BK2 row " + host.CompletedFrame + " during " + step);
        }

        internal void VerifyComplete()
        {
            Require(step == Step.Outside || step == Step.Playing, "incomplete startup");
            events.VerifyComplete();
        }

        public void Dispose()
        {
            foreach (var hook in hooks) hook.Dispose();
            hooks.Clear();
        }
    }
}
