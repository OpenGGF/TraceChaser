using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OpenGGF.BizHawk.Headless
{
    /// <summary>
    /// Level-load initialization timing for the verified KiS2 lock-on image
    /// (S2 code at +$300000). Every Level entry after the first (cold) one is a
    /// represented load: display_clear (Level start through the PLC queue clear,
    /// KiS2 s2.asm:4900-4960), level_data_decode (LoadZoneTiles' synchronous KosDec
    /// calls, s2.asm:6470-6499, including the HTZ and WFZ chunk patches),
    /// level_setup, initial_placement, initial_objects and initial_presentation
    /// (Level through Level_StartGame's VInt wait). Interrupts are admitted only
    /// at cuts whose native footprint the hooks verify; anything else fails
    /// closed. Exports no CPU state, progress or gameplay value.
    /// </summary>
    public sealed class Kis2InitializationTimingObserver : IDisposable
    {
        internal const int DisplayBegin = 0x3039C2;
        internal const int QueueClear = 0x303B00;
        const int TitleProgram = 0x312342;
        const int TitleOffsets = 0x3123D0;
        const int TitleLetters = 0x3123E2;
        internal const int Setup = 0x303C16;
        internal const int Placement = 0x303D0E;
        internal const int Objects = 0x303D20;
        internal const int Presentation = 0x303D26;
        internal const int Dispatch = 0x3128C6;
        internal const int ObjectReturn = 0x3128C8;
        internal const int PlayableArt = 0x317414;
        internal const int Vint = 0x300106;
        internal const int LeaveWait = 0x303DD6;
        const int PlatformBodyInterrupt = 0x30DF1E;
        const int ArtPaletteLoopInterrupt = 0x31751E;
        const int ArtPaletteUnrolledInterrupt = 0x317494;
        // Sonic_RecordPos (KiS2 s2.asm:36341-36354) copies x/y, Ctrl_1_Logical and
        // status into the record buffers; it reads no clock or RNG. An interrupt
        // anywhere in its body commutes to the prepared playable-art boundary.
        internal const int RecordPositionBegin = 0x31553C;
        internal const int RecordPositionEnd = 0x315564;
        // Touch_Rings (KiS2 s2.asm:33497-33581) runs from Obj01's TouchResponse before
        // LoadSonicDynPLC; it reads ring RAM and the player, never the clock or RNG.
        const int TouchRingsBegin = 0x31330C;
        const int TouchRingsEnd = 0x3133AA;
        const int RandomNumber = 0x302EEA;
        internal const int PrimaryTileDecodeCall = 0x304982;
        internal const int PrimaryTileDecodeReturn = 0x304986;
        const int KosDecEntry = 0x301646;
        const int KosDecEnd = 0x3016E0;
        // LoadZoneTiles' synchronous chunk patches after the primary KosDec
        // (KiS2 s2.asm:6487-6497): cmpi.b #zone,(Current_Zone).w / bne.s /
        // lea src,a0 / lea Chunk_Table+dest,a1 / bsr.w KosDec.
        internal const int HtzPatchLea = 0x304990, HtzPatchReturn = 0x3049A0;
        internal const int WfzPatchLea = 0x3049AC, WfzPatchReturn = 0x3049BC;
        internal const int HtzZone = 7, WfzZone = 6;
        // Vint_Lag tests the live water flag and selects a palette without touching
        // the sprite table or the command FIFO (KiS2 s2.asm:634-687).
        const int WetNormal = 0x300200;
        const int WetUnderwater = 0x300226;
        const int WetBeforeHint = 0x30024A;
        // VintRet advances the owned clock as part of the service itself.
        const int VintClockAdvance = 0x30015E;

        private readonly IGpgxHost host;
        private readonly ICpuRegisterReader cpu;
        private readonly byte[] rom;
        private readonly List<IDisposable> hooks = new List<IDisposable>();
        private readonly InitializationTimingEventEngine engine = new InitializationTimingEventEngine();
        private bool disposed;

        private bool coldLoadCompleted;
        private bool displayPending, displayCompleted;
        private int displayInterrupts;
        private bool tileDecodePending, tileDecodeCompleted;
        private int tileDecodeEnd = PrimaryTileDecodeReturn;
        private int tileDecodeInterrupts;
        private bool started, initialObjects, pendingAtDispatch;
        private int liveId;
        private Action proveDeferredCut;
        private byte[] deferredCutInputs;
        private int platformReads, platformSlot;
        private string heldRow;
        private int heldRowFrame;
        private TextWriter rowOutput;
        private bool edgeBetweenCallbacks, interruptSinceEdge;
        private byte[] platformInterruptInputs;
        private bool platformInterruptSeen;
        private bool artCutPrepared;
        private int artDependencyReads;
        private byte[] artInterruptInputs;
        private int wetPaletteBranch;
        private int bodyReads;
        private byte[] bodyInputs;
        private Action wetObjectCut;
        private int setupDependencyReads;
        private byte[] wetServiceInputs;

        /// <summary>Represented loads completed so far (the cold load is not represented).</summary>
        public int RepresentedLoads { get; private set; }

        public Kis2InitializationTimingObserver(IGpgxHost host, byte[] rom)
        {
            if (host == null || rom == null) throw new ArgumentNullException();
            if (RomIdentity.ComputeSha1(rom) != RomIdentity.Kis2LockOnSha1)
                throw new InvalidDataException("KiS2 initialization timing requires the verified lock-on ROM");
            cpu = host as ICpuRegisterReader;
            if (cpu == null) throw new ArgumentException("KiS2 initialization timing requires CPU register reads");
            this.host = host;
            this.rom = rom;
            ValidateRom(rom);
            try { RegisterHooks(); }
            catch { Dispose(); throw; }
        }

        internal static void ValidateRom(byte[] rom)
        {
            Validate(rom, DisplayBegin, "46FC27006100D53C4EB90031238246FC2300");
            Validate(rom, QueueClear, "4278DC0021FCFFFFDC00DCFC");
            Validate(rom, TitleProgram, "23FC7000000200C0000441F90027D22C");
            Validate(rom, 0x312376, "41F90027D58A");
            Validate(rom, 0x3123CA, "46FC23004E75");
            Validate(rom, Setup, "4EB90030BEEC");
            Validate(rom, Placement, "4EB900313BB4");
            Validate(rom, Objects, "4EB90031288A");
            Validate(rom, Presentation, "4EB900312E90");
            Validate(rom, Dispatch, "4E917000");
            Validate(rom, ObjectReturn, "700041E80040");
            Validate(rom, PlayableArt, "70001028001A");
            Validate(rom, PlatformBodyInterrupt, "7200122800197608381F4EB900315090");
            Validate(rom, ArtPaletteLoopInterrupt, "101916F4000051CCFF3E");
            Validate(rom, ArtPaletteUnrolledInterrupt, "101916F40000101916F40000");
            Validate(rom, Vint, "4E7148E7FFFE");
            Validate(rom, LeaveWait, "11FC000CF62A");
            Validate(rom, RecordPositionBegin,
                "3038EED243F8E50043F1000032E8000832E8000C5838EED343F8E40043F1000032F8F60232E800224E75");
            Validate(rom, TouchRingsBegin, "3278F7123478F714B5C9");
            Validate(rom, RandomNumber, "2238F636");
            Validate(rom, PrimaryTileDecodeCall, "6100CCC2");
            Validate(rom, PrimaryTileDecodeReturn, "36090C380007FE10661441F9");
            Validate(rom, HtzPatchLea + 6, "43F9FFFF");
            Validate(rom, HtzPatchReturn - 4, "6100CCA8363C");
            Validate(rom, WfzPatchLea - 8, "0C380006FE10661441F9");
            Validate(rom, WfzPatchLea + 6, "43F9FFFF");
            Validate(rom, WfzPatchReturn - 4, "6100CC8C363C");
            Validate(rom, WetNormal, "4BF900C000042ABC940093402ABC96FD9580");
            Validate(rom, WetUnderwater, "4BF900C000042ABC940093402ABC96F89540");
            Validate(rom, WetBeforeHint, "3AB8F62433FC8230");
            Validate(rom, 0x313432, "43F8E8007000323C017F22C051C9FFFC43F8EF80323C000F22C051C9FFFC");
        }

        private int W(int address) => (host.ReadMainRamByte(address & 0xFFFF) << 8)
            | host.ReadMainRamByte((address + 1) & 0xFFFF);
        private int B(int address) => host.ReadMainRamByte(address & 0xFFFF);
        private static int RomLong(byte[] rom, int address) => (rom[address] << 24) | (rom[address + 1] << 16)
            | (rom[address + 2] << 8) | rom[address + 3];
        private int A0() => (int)(cpu.ReadCpuRegister("M68K A0") & 0xFFFF);
        private int InterruptReturnPc()
        {
            int sp = (int)cpu.ReadCpuRegister("M68K A7");
            return (W(sp + 2) << 16) | W(sp + 4);
        }

        /// <summary>
        /// Vint_Lag / Vint0_noWater retain the command FIFO and publish the previous
        /// SAT and scroll; their native inputs are compared across a proposed cut.
        /// </summary>
        private byte[] DryInterruptInputs()
        {
            var inputs = new List<byte>();
            foreach (var region in new[] { (0xDC00, 0x100), (0xF800, 0x280), (0xF616, 4), (0xF61E, 4) })
                for (int i = 0; i < region.Item2; i++)
                    inputs.Add(host.ReadMainRamByte(region.Item1 + i));
            return inputs.ToArray();
        }

        private bool HintAndPlane2Clear() => W(0xFFE0) == 0 && W(0xFFE2) == 0 && B(0xFFE4) == 0;

        private void Phase(string name, int instruction)
        {
            engine.BeginPhase(name, InitializationTimingFingerprint.Compute(rom, name, new[] {
                new InitializationTimingFingerprint.RegionSelection(instruction, 6),
                new InitializationTimingFingerprint.RegionSelection(RomLong(rom, instruction + 2), 2),
            }, new int[0]));
            HoldAcrossCallbackEdge();
        }

        private void BeginObject(int id, InitializationTimingFingerprint.S2ObjectCut cut)
        {
            engine.BeginPhase("initial_objects", InitializationTimingFingerprint.ComputeS2ObjectCut(rom, Dispatch, id, cut));
            liveId = id;
            HoldAcrossCallbackEdge();
        }

        // A physical row can end after one initial-object callback returns and
        // before RunObjects dispatches the next (RunNextObject, s2.asm:29844-29846,
        // reads neither clock nor RNG). Replay rows end at the routine-zero
        // interrupt, so a phase that begins after such an edge and before that
        // row's interrupt was already pending on the earlier row: it holds there.
        private void HoldAcrossCallbackEdge()
        {
            if (!edgeBetweenCallbacks || interruptSinceEdge) return;
            edgeBetweenCallbacks = false;
            string[] lines = heldRow == null ? new string[0] : heldRow.TrimEnd('\n').Split('\n');
            string last = lines.Length == 0 ? "" : lines[lines.Length - 1];
            if (last.Length == 0 || !last.Contains("\"operation\":\"resume\"")
                    || engine.ActiveOrdinal != int.Parse(JsonField(last, "phase_ordinal")) + 1)
                throw new InvalidDataException("Callback-edge phase lacks a resumed predecessor on the held row");
            heldRow += "{\"event\":\"load_phase_timing\",\"raw_frame\":" + heldRowFrame
                + ",\"sequence\":" + lines.Length
                + ",\"load_ordinal\":" + JsonField(last, "load_ordinal")
                + ",\"phase_ordinal\":" + engine.ActiveOrdinal
                + ",\"phase\":\"" + engine.ActivePhase
                + "\",\"submission_fingerprint\":\"" + engine.ActiveFingerprint
                + "\",\"operation\":\"hold\"}\n";
        }

        private static string JsonField(string line, string name)
        {
            string key = "\"" + name + "\":";
            int at = line.IndexOf(key, StringComparison.Ordinal) + key.Length;
            return line.Substring(at, line.IndexOf(',', at) - at);
        }

        private void ReleaseHeldRow()
        {
            if (heldRow == null) return;
            rowOutput.Write(heldRow);
            heldRow = null;
        }

        private void RecordWet(bool fifoRetained)
        {
            if (wetPaletteBranch != 0 || B(0xF600) != 0x8C || (!fifoRetained && W(0xDC00) != 0)
                    || !HintAndPlane2Clear())
                throw new InvalidDataException("Wet initialization interrupt lacks a qualified native footprint");
            wetServiceInputs = DryInterruptInputs();
            wetPaletteBranch = B(0xF64E) == 0 ? 1 : 2;
        }

        private void Register(int pc, Action action)
        {
            var registration = host.RegisterExecuteCallback((uint)pc, action);
            if (registration == null) throw new InvalidOperationException("missing KiS2 initialization hook");
            hooks.Add(registration);
        }

        private void RegisterHooks()
        {
            Register(WetNormal, () => {
                if (wetPaletteBranch == 0) return;
                if (wetPaletteBranch != 1) throw new InvalidDataException("Wrong native normal palette branch");
                wetPaletteBranch = 3;
            });
            Register(WetUnderwater, () => {
                if (wetPaletteBranch == 0) return;
                if (wetPaletteBranch != 2) throw new InvalidDataException("Wrong native underwater palette branch");
                wetPaletteBranch = 4;
            });
            Register(WetBeforeHint, () => {
                if (wetPaletteBranch == 0) return;
                if (wetPaletteBranch < 3 || !wetServiceInputs.SequenceEqual(DryInterruptInputs()))
                    throw new InvalidDataException("Wet service changed the prior SAT, scroll or command FIFO");
                wetPaletteBranch = 0;
                wetServiceInputs = null;
                if (wetObjectCut != null) { wetObjectCut(); wetObjectCut = null; }
                else engine.ObserveZeroRoutineInterrupt();
            });
            Register(DisplayBegin, OnDisplayBegin);
            Register(QueueClear, () => {
                if (!displayPending) return;
                displayPending = false;
                displayCompleted = true;
                engine.ResumePhase();
            });
            Register(PrimaryTileDecodeCall, OnTileDecodeCall);
            foreach (int decodeReturn in new[] { PrimaryTileDecodeReturn, HtzPatchReturn, WfzPatchReturn })
            {
                int hook = decodeReturn;
                Register(hook, () => {
                    // The primary return precedes a zone patch decode that is part
                    // of the same synchronous LoadZoneTiles phase.
                    if (!tileDecodePending || hook != tileDecodeEnd) return;
                    tileDecodePending = false;
                    tileDecodeCompleted = true;
                    engine.ResumePhase();
                });
            }
            Register(Setup, () => {
                if (!coldLoadCompleted) return;
                if (started || !tileDecodeCompleted) throw new InvalidDataException("Unmatched pre-upload tile decode");
                tileDecodeCompleted = false;
                Phase("level_setup", Setup);
                setupDependencyReads = 0;
                started = true;
            });
            Register(Placement, () => {
                if (!started) return;
                if (wetPaletteBranch != 0) throw new InvalidDataException("Wet service did not finish");
                engine.ResumePhase(); Phase("initial_placement", Placement);
            });
            Register(Objects, () => {
                if (!started) return;
                engine.ResumePhase(); initialObjects = true;
            });
            Register(Dispatch, OnDispatch);
            Register(PlayableArt, OnPlayableArt);
            Register(ObjectReturn, () => {
                if (!initialObjects) return;
                if (liveId == 0x18 && platformInterruptSeen && !platformInterruptInputs.SequenceEqual(DryInterruptInputs()))
                    throw new InvalidDataException("Platform IRQ changed its FIFO, SAT, or scroll footprint");
                engine.ResumePhase(); liveId = 0;
            });
            Register(Presentation, () => {
                if (!initialObjects) return;
                liveId = 0; initialObjects = false;
                Phase("initial_presentation", Presentation);
            });
            Register(LeaveWait, () => {
                if (!coldLoadCompleted) { coldLoadCompleted = true; return; }
                if (!started) return;
                if (proveDeferredCut != null) throw new InvalidDataException("Player art boundary was never reached");
                engine.ResumePhase();
                started = false;
                RepresentedLoads++;
            });
            Register(Vint, OnVint);
            // The pinned KiS2 routines reference these clock/RNG addresses through
            // absolute short operands. Count their executed readers inside a load.
            var readWords = new HashSet<int> { 0xFE04, 0xFE0C, 0xFE0E, 0xFE0F, 0xF636 };
            var readSites = new SortedSet<int> { RandomNumber };
            for (int pc = 0x300000; pc + 5 < rom.Length; pc += 2)
            {
                int op = (rom[pc] << 8) | rom[pc + 1];
                int direct = (rom[pc + 2] << 8) | rom[pc + 3];
                int extended = (rom[pc + 4] << 8) | rom[pc + 5];
                if ((op & 0x3F) == 0x38 && readWords.Contains(direct)
                        || (op & 0xF03F) == 0x0038 && readWords.Contains(extended))
                    readSites.Add(pc);
            }
            readSites.Remove(VintClockAdvance);
            foreach (int pc in readSites) Register(pc, OnClockOrRandomRead);
        }

        private void OnDisplayBegin()
        {
            if (!coldLoadCompleted) return;
            if (displayPending || displayCompleted || tileDecodePending || started)
                throw new InvalidDataException("Display prefix overlaps a load");
            int zone = B(0xFE10);
            if (zone >= 17) throw new InvalidDataException("Unsupported display title zone");
            int selection = TitleOffsets + zone;
            int letters = TitleLetters + rom[selection];
            int end = letters;
            while (end < TitleLetters + 0x100 && rom[end] < 0x80) end += 2;
            if (end >= TitleLetters + 0x100) throw new InvalidDataException("Unterminated title letters");
            engine.BeginLoad();
            engine.BeginPhase("display_clear", InitializationTimingFingerprint.Compute(rom, "display_clear", new[] {
                new InitializationTimingFingerprint.RegionSelection(DisplayBegin, 18),
                new InitializationTimingFingerprint.RegionSelection(QueueClear, 12),
                new InitializationTimingFingerprint.RegionSelection(TitleProgram, TitleOffsets - TitleProgram),
                new InitializationTimingFingerprint.RegionSelection(selection, 1),
                new InitializationTimingFingerprint.RegionSelection(letters, end - letters + 1),
                new InitializationTimingFingerprint.RegionSelection(RomLong(rom, 0x31234E), 2),
                new InitializationTimingFingerprint.RegionSelection(RomLong(rom, 0x312378), 2),
            }, new int[0]));
            displayInterrupts = 0;
            displayPending = true;
        }

        private void OnTileDecodeCall()
        {
            if (!coldLoadCompleted) return;
            if (!displayCompleted || tileDecodePending || tileDecodeCompleted)
                throw new InvalidDataException("Native tile decode overlaps an existing load");
            int sourceAddress = (int)cpu.ReadCpuRegister("M68K A0");
            displayCompleted = false;
            int zone = B(0xFE10);
            int patchLea = zone == HtzZone ? HtzPatchLea : zone == WfzZone ? WfzPatchLea : -1;
            var regions = new List<InitializationTimingFingerprint.RegionSelection> {
                new InitializationTimingFingerprint.RegionSelection(PrimaryTileDecodeCall, 4),
                new InitializationTimingFingerprint.RegionSelection(KosDecEntry, 2),
                new InitializationTimingFingerprint.RegionSelection(sourceAddress, 2),
            };
            var destinations = new List<int> { 0 };
            tileDecodeEnd = PrimaryTileDecodeReturn;
            if (patchLea >= 0)
            {
                // lea src,a0 / lea (Chunk_Table+dest).l,a1 operands.
                regions.Add(new InitializationTimingFingerprint.RegionSelection(RomLong(rom, patchLea + 2) & 0xFFFFFF, 2));
                destinations.Add((rom[patchLea + 10] << 8) | rom[patchLea + 11]);
                tileDecodeEnd = zone == HtzZone ? HtzPatchReturn : WfzPatchReturn;
            }
            engine.BeginPhase("level_data_decode", InitializationTimingFingerprint.Compute(rom, "level_data_decode",
                regions.ToArray(), destinations.ToArray()));
            tileDecodePending = true;
            tileDecodeInterrupts = 0;
        }

        private void OnDispatch()
        {
            if (!initialObjects) return;
            int address = A0();
            int id = B(address);
            if (pendingAtDispatch)
            {
                if (id != liveId) throw new InvalidDataException("Native interrupt selected a different callback");
                pendingAtDispatch = false;
                return;
            }
            // RunObject dispatches each live SST slot separately (s2.asm:29833-29846),
            // so every Obj34 title-card slot is its own callback phase.
            BeginObject(id, InitializationTimingFingerprint.S2ObjectCut.Dispatch);
            bodyReads = 0;
            bodyInputs = DryInterruptInputs();
            if (id == 1) artCutPrepared = false;
            if (id == 0x18)
            {
                platformReads = 0;
                platformSlot = address;
                platformInterruptInputs = DryInterruptInputs();
                platformInterruptSeen = false;
            }
        }

        private void OnPlayableArt()
        {
            if (!initialObjects || liveId != 1) return;
            artCutPrepared = true;
            artDependencyReads = 0;
            artInterruptInputs = DryInterruptInputs();
            if (proveDeferredCut != null)
            {
                if (deferredCutInputs != null && !deferredCutInputs.SequenceEqual(artInterruptInputs))
                    throw new InvalidDataException("Deferred player IRQ inputs changed before the art boundary");
                deferredCutInputs = null;
                proveDeferredCut();
                proveDeferredCut = null;
                return;
            }
            engine.ResumePhase();
            BeginObject(liveId, InitializationTimingFingerprint.S2ObjectCut.PlayableArtPublication);
        }

        private void OnClockOrRandomRead()
        {
            if (displayPending || tileDecodePending)
                throw new InvalidDataException("Synchronous load prefix read the live clock or RNG");
            if (started && !initialObjects) setupDependencyReads++;
            if (initialObjects && liveId == 0x18) platformReads++;
            if (initialObjects && liveId != 0) bodyReads++;
            if (initialObjects && liveId == 1 && artCutPrepared) artDependencyReads++;
            if (proveDeferredCut != null) engine.ObserveInitialObjectDependencyRead();
        }

        private void OnVint()
        {
            try { OnRoutineZeroInterrupt(); }
            finally { interruptSinceEdge = true; }
        }

        private void OnRoutineZeroInterrupt()
        {
            if (wetPaletteBranch != 0) throw new InvalidDataException("Wet service never reached its branch");
            if (displayPending)
            {
                if (B(0xF62A) != 0) engine.ObserveOrdinaryInterrupt();
                int displayReturnPc = InterruptReturnPc();
                if (displayReturnPc != 0x3123CE && displayReturnPc != 0x3039D4)
                    throw new InvalidDataException("Unqualified display interrupt return $" + displayReturnPc.ToString("X6"));
                displayInterrupts++;
                engine.ObserveZeroRoutineInterrupt();
            }
            if (tileDecodePending)
            {
                if (B(0xF62A) != 0) throw new InvalidDataException("Ordinary V-int during synchronous tile decode");
                int resumePc = InterruptReturnPc();
                if (resumePc < KosDecEntry || resumePc > KosDecEnd)
                    throw new InvalidDataException("Tile decode interrupt outside KosDec $" + resumePc.ToString("X6"));
                tileDecodeInterrupts++;
                if (B(0xF730) != 0) { RecordWet(false); return; }
                if (W(0xDC00) != 0 || !HintAndPlane2Clear())
                    throw new InvalidDataException("Unsupported tile decode V-int, return $" + resumePc.ToString("X6")
                        + ", water $" + B(0xF730).ToString("X2") + ", FIFO head $" + W(0xDC00).ToString("X4"));
                engine.ObserveZeroRoutineInterrupt();
            }
            if (!started) return;
            if (B(0xF62A) != 0) { engine.ObserveOrdinaryInterrupt(); return; }
            if (!initialObjects)
            {
                if (B(0xF730) != 0)
                {
                    int setupReturnPc = InterruptReturnPc();
                    // KosDec, the map copy loop or its return from the first plane, and
                    // RingsManager_Setup $313432-$3134F6 (KiS2 s2.asm:33804-33890), which
                    // fills and sorts ring RAM without reading the clock or RNG.
                    if (setupDependencyReads != 0
                            || !(setupReturnPc >= KosDecEntry && setupReturnPc <= KosDecEnd
                                 || setupReturnPc >= 0x3134D6 && setupReturnPc <= 0x3134EA
                                 || setupReturnPc == 0x30BEAE
                                 || setupReturnPc >= 0x313432 && setupReturnPc <= 0x3134F6))
                        throw new InvalidDataException("Unqualified wet setup interrupt at $" + setupReturnPc.ToString("X6"));
                    RecordWet(false);
                    return;
                }
                engine.ObserveZeroRoutineInterrupt();
                return;
            }
            int returnPc = InterruptReturnPc();
            bool touchRingsCut = returnPc >= TouchRingsBegin && returnPc <= TouchRingsEnd;
            bool recordPositionCut = returnPc >= RecordPositionBegin && returnPc <= RecordPositionEnd;
            if ((recordPositionCut || touchRingsCut) && liveId == 1
                    && proveDeferredCut == null && !artCutPrepared)
            {
                if (W(0xDC00) != 0 || B(0xF730) != 0 || !HintAndPlane2Clear())
                    throw new InvalidDataException("Only an empty-bank, dry Vint0 cut is qualified");
                engine.ResumePhase();
                BeginObject(liveId, InitializationTimingFingerprint.S2ObjectCut.PlayableArtPublication);
                proveDeferredCut = engine.BeginInitialObjectInterruptCut();
                deferredCutInputs = touchRingsCut ? DryInterruptInputs() : null;
                return;
            }
            if ((returnPc == ArtPaletteLoopInterrupt || returnPc == ArtPaletteUnrolledInterrupt)
                    && liveId == 1 && artCutPrepared)
            {
                if (artDependencyReads != 0 || !artInterruptInputs.SequenceEqual(DryInterruptInputs())
                        || B(0xF730) != 0 || W(0xDC00) != 0 || !HintAndPlane2Clear())
                    throw new InvalidDataException("Palette conversion IRQ cannot commute to the prepared art boundary");
                engine.BeginInitialObjectInterruptCut()();
                artCutPrepared = false;
                return;
            }
            if (returnPc == PlatformBodyInterrupt && liveId == 0x18)
            {
                if (platformReads != 0 || platformInterruptSeen || A0() != platformSlot
                        || B(0xF600) != 0x8C
                        || !platformInterruptInputs.SequenceEqual(DryInterruptInputs())
                        || B(0xF730) != 0 || W(0xDC00) == 0 || !HintAndPlane2Clear())
                    throw new InvalidDataException("Platform IRQ cannot commute to its dispatch");
                engine.BeginInitialObjectInterruptCut()();
                platformInterruptSeen = true;
                return;
            }
            if (liveId != 0 && liveId != 1 && liveId != 0x18 && returnPc != Dispatch)
            {
                if (bodyReads != 0 || !bodyInputs.SequenceEqual(DryInterruptInputs()) || !HintAndPlane2Clear())
                    throw new InvalidDataException("Callback-body IRQ cannot commute to its dispatch: return $"
                        + returnPc.ToString("X6") + " live $" + liveId.ToString("X2"));
                if (B(0xF730) != 0)
                {
                    wetObjectCut = engine.BeginInitialObjectInterruptCut();
                    RecordWet(true);
                }
                else engine.BeginInitialObjectInterruptCut()();
                return;
            }
            if (returnPc != Dispatch || liveId != 0)
                throw new InvalidDataException("No qualified adjacent callback cut for the observed interrupt: return $"
                    + returnPc.ToString("X6") + " live $" + liveId.ToString("X2") + " a0 $" + A0().ToString("X4")
                    + " water $" + B(0xF730).ToString("X2") + " fifo $" + W(0xDC00).ToString("X4"));
            BeginObject(B(A0()), InitializationTimingFingerprint.S2ObjectCut.Dispatch);
            pendingAtDispatch = true;
            engine.BeginInitialObjectInterruptCut()();
        }

        /// <summary>Flush one physical row; rows before the cold load completes carry no represented input.</summary>
        public void FlushFrame(int rawFrame, TextWriter output)
        {
            if (!coldLoadCompleted) { engine.DiscardUnrepresentedFrame(); return; }
            ReleaseHeldRow();
            rowOutput = output;
            edgeBetweenCallbacks = started && initialObjects && engine.ActivePhase == null;
            interruptSinceEdge = false;
            if (!edgeBetweenCallbacks) { engine.FlushFrame(rawFrame, output); return; }
            // A row that ends between callbacks waits for the next so a callback-edge hold can join it.
            var row = new StringWriter();
            engine.FlushFrame(rawFrame, row);
            heldRow = row.ToString();
            heldRowFrame = rawFrame;
        }

        public void VerifyComplete()
        {
            ReleaseHeldRow();
            if (displayPending || displayCompleted || tileDecodePending || tileDecodeCompleted || started)
                throw new InvalidOperationException("incomplete KiS2 initialization load");
            engine.VerifyComplete();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            for (int i = hooks.Count - 1; i >= 0; i--) hooks[i].Dispose();
            hooks.Clear();
        }

        private static void Validate(byte[] rom, int pc, string bytes)
        {
            for (int i = 0; i < bytes.Length; i += 2)
                if (rom[pc + i / 2] != Convert.ToByte(bytes.Substring(i, 2), 16))
                    throw new InvalidDataException("Unverified KiS2 initialization instruction $" + pc.ToString("X6"));
        }
    }
}
