using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;

namespace OpenGGF.BizHawk.Headless
{
    /// <summary>
    /// Semantic hooks for the verified locked-on Level routine. Source:
    /// skdisasm 8b2cf3c4 Level/loc_6000, loc_62CC, loc_6310, loc_6468,
    /// loc_64DC and VInt/VInt_0_Main. CPU state is never exported.
    /// </summary>
    public sealed class S3kInitializationTimingObserver : IDisposable
    {
        private readonly List<IDisposable> hooks = new List<IDisposable>();
        private readonly InitializationTimingEventEngine events = new InitializationTimingEventEngine();
        private readonly Func<string, string> fingerprint;
        private bool disposed;
        private bool loading;
        private long? frameLoadOrdinal;
        private bool ambiguousFrameLoad;

        // Keep the release row until frame-end queue reconciliation has run.
        // loading alone is already false after loc_64DC on that same row.
        internal long? LoadOrdinalForCompletedFrame
        {
            get {
                if (ambiguousFrameLoad)
                    throw new InvalidOperationException("multiple initialization loads in one readiness row");
                return frameLoadOrdinal;
            }
        }
        private uint? clockReaderCreatingChildren;
        private bool presentationServiceCutOpen;
        private readonly byte[] normalPalette = new byte[0x80];
        private bool normalPaletteCaptured;
        private bool validateRemainingObjectCallbacks;
        private bool dryObjectTailCut;
        // A dry cut before a pending initial clock read stays in the current
        // initial_objects operation until the instruction that performs it.
        private bool validatePreClockReadCallbacks;
        private bool initialClockReadSplit;
        private uint? pendingClockReader;
        private string lastObjectTailDiagnostic = "no object-tail callback observed";

        public S3kInitializationTimingObserver(IGpgxHost host, byte[] rom, Func<string, string> fingerprint)
            : this(host, rom, fingerprint, () => true) { }

        internal static void RequireLockedOn(byte[] rom)
        {
            using (SHA1 sha = SHA1.Create())
            {
                string identity = BitConverter.ToString(sha.ComputeHash(rom)).Replace("-", "");
                if (identity != "CFBF98C36C776677290A872547AC47C53D2761D6")
                    throw new InvalidDataException("unsupported initialization hook ROM identity");
            }
        }

        public S3kInitializationTimingObserver(IGpgxHost host, byte[] rom, Func<string, string> fingerprint,
            Func<bool> representedRunStarted)
        {
            if (host == null || rom == null || fingerprint == null || representedRunStarted == null)
                throw new ArgumentNullException();
            RequireLockedOn(rom);
            this.fingerprint = fingerprint;
            try
            {
                Register(host, 0x6000, () => {
                    if (loading) throw new InvalidOperationException("nested native initialization load");
                    // VInt_0_NoWater ($6FA) tests Competition_mode at $FFE8;
                    // that branch publishes SAT and is outside this contract.
                    if (S3KRam.U16(host, 0xFFE8) != 0)
                        throw new InvalidOperationException("competition initialization timing is unsupported");
                    // The initial seeded bootstrap supplies no timing input.
                    // Arm only fresh loads after the run's first represented
                    // row; its cold entry can use other interrupt handlers.
                    if (!representedRunStarted()) return;
                    ambiguousFrameLoad |= frameLoadOrdinal.HasValue;
                    events.BeginLoad(); Begin("display_clear"); loading = true;
                    frameLoadOrdinal = events.CurrentRepresentedLoadOrdinal;
                });
                Action closeDisplayClear = () => {
                    if (loading && events.ActivePhase == "display_clear") events.ResumePhase();
                };
                Register(host, 0x62CC, closeDisplayClear);
                // The no-title branch reaches loc_62FE before LoadLevelLoadBlock's
                // regular VInt_C wait at loc_7870 (sonic3k.asm:7762-7789,9772-9780).
                Register(host, 0x62FE, closeDisplayClear);
                Register(host, 0x6326, () => { if (loading) Begin("level_data_decode"); });
                Register(host, 0x632C, () => Transition("level_data_decode", "level_setup"));
                Register(host, 0x6468, () => {
                    if (!loading) return;
                    clockReaderCreatingChildren = null;
                    validateRemainingObjectCallbacks = false;
                    dryObjectTailCut = false;
                    validatePreClockReadCallbacks = false;
                    initialClockReadSplit = false;
                    Transition("level_setup", "initial_placement");
                });
                // The real placement/ring-scan prefix precedes any object
                // clock/RNG reads. First Process_Sprites begins a distinct phase.
                Register(host, 0x647E, () => {
                    if (!loading) return;
                    Transition("initial_placement", "initial_objects");
                });
                // Obj_GumballMachine calls SetUp_ObjAttributes before its
                // clock read (sonic3k.asm:127458-127466). A dry interrupt in
                // that call still precedes the read. End the first operation
                // just before move.l (V_int_run_count).w,(RNG_seed).w.
                Register(host, 0x60C7A, () => {
                    if (events.ActivePhase != "initial_objects") return;
                    RequireClockReader(host, false);
                    Transition("initial_objects", "initial_objects");
                    initialClockReadSplit = true;
                    validatePreClockReadCallbacks = false;
                });
                Register(host, 0x60C80, () => {
                    if (events.ActivePhase != "initial_objects") return;
                    RequireClockReader(host, true);
                    clockReaderCreatingChildren = pendingClockReader;
                    pendingClockReader = null;
                });
                // sub_1AAFC's post-callback boundary precedes LEA/DBF.
                // If every remaining entry is empty, all object callbacks have
                // finished. Only the clock/RNG-free empty scan remains before
                // Render_Sprites, so its interrupts belong to presentation.
                Register(host, 0x1AB04, () => {
                    RequireReaderReturned(host);
                    clockReaderCreatingChildren = null;
                    if (events.ActivePhase == "initial_objects" && RemainingObjectTailIsEmpty(host)) {
                        RequireNoPendingClockRead(host);
                        Transition("initial_objects", "initial_presentation");
                        presentationServiceCutOpen = true;
                    }
                });
                // Reference execute hook immediately before JSR (a1). Validate
                // actual later dispatches, including newly allocated children.
                Register(host, 0x1AB02, () => {
                    RequireReaderReturned(host);
                    clockReaderCreatingChildren = null;
                    if (loading && events.ActivePhase == "initial_objects" && !initialClockReadSplit
                        && IsReviewedInitialClockReader(SampleObjectDispatch(host))) {
                        pendingClockReader = ((ICpuRegisterReader)host).ReadCpuRegister("M68K A0");
                        return;
                    }
                    if (validateRemainingObjectCallbacks || validatePreClockReadCallbacks)
                        ValidateIndependentObjectDispatch(host);
                });
                Register(host, 0x6484, () => {
                    if (!loading) return;
                    RequireNoPendingClockRead(host);
                    if (events.ActivePhase == "initial_objects")
                        Transition("initial_objects", "initial_presentation");
                    else if (events.ActivePhase != "initial_presentation")
                        throw new InvalidOperationException("initial rendering has wrong phase");
                    presentationServiceCutOpen = true;
                    validateRemainingObjectCallbacks = false;
                    normalPaletteCaptured = CanPublishNormalPalette(host);
                    if (normalPaletteCaptured)
                        for (int i = 0; i < normalPalette.Length; i++)
                            normalPalette[i] = host.ReadMainRamByte(0xFC00 + i);
                });
                Register(host, 0x648A, () => {
                    if (events.ActivePhase == "initial_presentation") presentationServiceCutOpen = false;
                });
                Register(host, 0x64DC, () => {
                    if (!loading) return;
                    if (events.ActivePhase != "initial_presentation")
                        throw new InvalidOperationException("native initialization release has wrong phase");
                    events.ResumePhase(); loading = false;
                });
                // Exact primary locked-on VInt prologue; vector $78 targets a RAM trampoline.
                Register(host, 0x584, () => {
                    if (events.ActivePhase != null && host.ReadMainRamByte(0xF62A) != 0)
                        events.ObserveOrdinaryInterrupt();
                });
                Register(host, 0x608, () => {
                    if (events.ActivePhase == "initial_objects") {
                        if (!IsReviewedObjectTailCut(host))
                            throw new InvalidOperationException("unsupported initial-object interrupt placement at BK2 row "
                                + host.CompletedFrame + "; " + lastObjectTailDiagnostic);
                        if (initialClockReadSplit) {
                            // Still inside the same reader's child creation. Keep
                            // the service in the second object operation and
                            // validate every later dispatch, including new children.
                            validateRemainingObjectCallbacks = true;
                        } else if (dryObjectTailCut && host.ReadMainRamByte(0xF730) == 0
                            && (pendingClockReader.HasValue || RemainingTailHasClockReader(host))) {
                            // This service stays before the pending read. Every
                            // callback dispatched before it must be reviewed
                            // clock/RNG-free under the dry VInt_0 (sonic3k.asm:633-670).
                            validatePreClockReadCallbacks = true;
                        } else if (validatePreClockReadCallbacks) {
                            throw new InvalidOperationException("initial-object service cannot pass a pending clock read at BK2 row "
                                + host.CompletedFrame + "; " + lastObjectTailDiagnostic);
                        } else {
                            // Commuting this service past the remaining callbacks is
                            // conditional on observing their actual reviewed targets.
                            // Any later unknown target aborts the no-replace staging
                            // transaction, including rows already written to it.
                            Transition("initial_objects", "initial_presentation");
                            presentationServiceCutOpen = true;
                            validateRemainingObjectCallbacks = true;
                        }
                    }
                    if (events.ActivePhase == "initial_presentation" && !presentationServiceCutOpen
                        && !IsReviewedPostAnimationCut(host))
                        throw new InvalidOperationException("unsupported initial-presentation interrupt after animation entry at BK2 row "
                            + host.CompletedFrame + "; " + lastObjectTailDiagnostic);
                    events.ObserveZeroRoutineInterrupt();
                });
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        /// <summary>ROM table selections made by the native fresh-Level routines,
        /// matching production NativeLevelLoadInputs. This reads source identity,
        /// never counters, decompressor progress, or decoded gameplay values.</summary>
        public static Func<string, string> CreateFingerprintResolver(IGpgxHost host, byte[] rom)
        {
            return phase => {
                int zone = host.ReadMainRamByte(S3KRam.Zone);
                int act = host.ReadMainRamByte(S3KRam.Act);
                int mode = S3KRam.U16(host, S3KRam.PlayerMode);
                if (act > 1 || mode > 3 || zone >= 0x20)
                    throw new InvalidDataException("unsupported native initialization table selection");
                int index = zone * 2 + act;
                var regions = new List<InitializationTimingFingerprint.RegionSelection>();
                var choices = new List<int>();
                if (phase == "display_clear") choices.Add(0);
                else if (phase == "level_data_decode") {
                    // LoadLevelLoadBlock2, loc_1C2C4 selects entry 26 for
                    // AIZ1 Tails/Knuckles or a retained starpost.
                    int blockIndex = index == 0 && (mode >= 2 || host.ReadMainRamByte(S3KRam.LastStarPostHit) != 0)
                        ? 26 : index;
                    int block = 0x91F0C + blockIndex * 24;
                    int layout = 0x9D5C0 + index * 4;
                    regions.Add(new InitializationTimingFingerprint.RegionSelection(block, 24));
                    regions.Add(new InitializationTimingFingerprint.RegionSelection(layout, 4));
                    for (int offset = 0; offset < 24; offset += 4) choices.Add(ReadPointer(rom, block + offset));
                    choices.Add(ReadPointer(rom, layout));
                } else if (phase == "level_setup") {
                    // LevelSetupArray interleaves setup and event pairs.
                    regions.Add(new InitializationTimingFingerprint.RegionSelection(0x4E458 + zone * 32 + act * 8, 8));
                    regions.Add(new InitializationTimingFingerprint.RegionSelection(0x1BCC6 + index * 8, 8));
                    choices.Add(mode);
                } else if (phase == "initial_placement" || phase == "initial_objects" || phase == "initial_presentation") {
                    regions.Add(new InitializationTimingFingerprint.RegionSelection(0x1E3D98 + index * 4, 4));
                    regions.Add(new InitializationTimingFingerprint.RegionSelection(0x1E3E58 + index * 4, 4));
                    regions.Add(new InitializationTimingFingerprint.RegionSelection((mode == 3 ? 0x1E3CD8 : 0x1E3C18) + index * 4, 4));
                    choices.Add(mode);
                } else throw new ArgumentException("unsupported initialization phase");
                return InitializationTimingFingerprint.Compute(rom, phase, regions, choices);
            };
        }

        private static int ReadPointer(byte[] rom, int address)
        {
            if (address < 0 || address + 4 > rom.Length) throw new InvalidDataException("ROM pointer outside source");
            return (rom[address + 1] << 16) | (rom[address + 2] << 8) | rom[address + 3];
        }

        private static uint RamLong(IGpgxHost host, int address)
        {
            uint value = 0;
            for (int i = 0; i < 4; i++) value = (value << 8) | host.ReadMainRamByte((address + i) & 0xFFFF);
            return value;
        }

        private bool IsReviewedObjectTailCut(IGpgxHost host)
        {
            var cpu = host as ICpuRegisterReader;
            if (cpu == null) return false;
            int stack = (int)(cpu.ReadCpuRegister("M68K A7") & 0xFFFF);
            uint pc = RamLong(host, stack + 62);
            uint pointer = RamLong(host, stack + 32);
            uint count = RamLong(host, stack + 28) & 0xFFFF;
            // Reusable rejection evidence replaces a separate CPU-state probe.
            // These observations never enter an accepted timing event.
            lastObjectTailDiagnostic = "IRQ PC=" + pc.ToString("X6")
                + " A0=" + pointer.ToString("X8") + " D7=" + count;
            const uint AddToDmaQueue = 0x1526;
            const uint SkimDmaReturn = 0x3852E;
            const uint SkimMain = 0x384B2;
            const uint SolidObjectFullCheckPlayerTwo = 0x1DC66;
            const uint AnimationFrameRead = 0x1AC12;
            const uint AnimationSetFacing = 0x1AC2E;
            const uint LightningShieldCheckBlank = 0x19740;
            const uint CallbackReturn = 0x1AB04;
            const uint ResetPlayerHistoryLoop = 0x10DF4;
            const uint DashDustInit = 0x18B54;
            const uint TriangleBumperSetUp = 0x60F32;
            const uint OnScreenTestStart = 0x1B588;
            const uint OnScreenTestEnd = 0x1B5B0;
            bool betweenCallbacks = pc == 0x1AAFC || pc == 0x1AAFE || pc == 0x1AB00
                || pc == 0x1AB02 || pc == CallbackReturn || pc == 0x1AB08;
            const uint DrawSpriteStart = 0x1ABC6;
            const uint DrawSpriteEnd = 0x1ABE8;
            bool onScreenTest = (pc >= OnScreenTestStart && pc < OnScreenTestEnd)
                || (pc >= DrawSpriteStart && pc < DrawSpriteEnd);
            const uint KnucklesInitAdvanced = 0x164AE;
            const uint KnucklesInitEnd = 0x1656C;
            bool knucklesInit = pc >= KnucklesInitAdvanced && pc < KnucklesInitEnd;
            // Only instruction boundaries in SetUp_ObjAttributes
            // (sonic3k.asm:176992-177009), including RTS.
            bool attributes = (pc >= 0x84038 && pc <= 0x84054 && (pc & 3) == 0)
                || pc == 0x8405A || pc == 0x8405E;
            if (!betweenCallbacks) {
                lastObjectTailDiagnostic += " return=" + RamLong(host, stack + 66).ToString("X6")
                    + " parent=" + RamLong(host, stack + 70).ToString("X6");
            }
            if (!initialClockReadSplit && !betweenCallbacks && pc != AddToDmaQueue
                && pc != ResetPlayerHistoryLoop && pc != DashDustInit
                && pc != TriangleBumperSetUp && !onScreenTest && !knucklesInit
                && !attributes && pc != SolidObjectFullCheckPlayerTwo
                && pc != AnimationFrameRead && pc != AnimationSetFacing
                && pc != LightningShieldCheckBlank) return false;
            if ((pointer & 0xFFFF0000) != 0xFFFF0000
                && (pointer & 0xFFFF0000) != 0x00FF0000) return false;
            int current = (int)(pointer & 0xFFFF);
            int end = S3KRam.PlayerBase + S3KRam.TotalObjectSlots * S3KRam.ObjectSlotSize;
            if (current < S3KRam.PlayerBase || current > end
                || (current - S3KRam.PlayerBase) % S3KRam.ObjectSlotSize != 0) return false;
            // At DBF the LEA has advanced A0 but D7 has not decremented.
            int remaining = (end - current) / S3KRam.ObjectSlotSize;
            if (pc != 0x1AB08) remaining--;
            if (remaining < 0 || count != (uint)remaining) return false;
            if (initialClockReadSplit) {
                // Obj_GumballMachine calls CreateChild1_Normal with the
                // seven-entry ChildObjDat_613F8 after seeding the RNG. Only
                // admit the reviewed allocation loop and child writes in that
                // invocation (sonic3k.asm:127466-127481,128208-128223,
                // 177015-177045,37957-37971). A dry VInt_0 touches none of
                // their inputs. No other saved PC inherits this proof.
                bool allocator = pc == 0x1BB0A || pc == 0x1BB0E || pc == 0x1BB10;
                int caller = stack + (allocator ? 70 : 66);
                uint child = RamLong(host, stack + 40);
                dryObjectTailCut = pointer == clockReaderCreatingChildren
                    && RamLong(host, current) == 0x60CB8
                    && (allocator ? RamLong(host, stack + 66) == 0x8406A : pc == 0x8406C || pc == 0x840A6)
                    && child >= 0x613FA && child <= 0x61424 && (child - 0x613FA) % 6 == 0
                    && RamLong(host, caller) == 0x60CB8 && RamLong(host, caller + 4) == CallbackReturn
                    && RamLong(host, caller + 8) == 0x6484
                    && host.ReadMainRamByte(0xF730) == 0 && S3KRam.U16(host, 0xFFE8) == 0;
                return dryObjectTailCut;
            }
            if (pendingClockReader.HasValue) {
                // Same live slot and nested returns as the observed dispatch.
                // Its setup prefix only installs ROM attributes and local
                // state. A dry VInt_0 cannot publish or consume those writes.
                dryObjectTailCut = !initialClockReadSplit && attributes
                    && pointer == pendingClockReader.Value
                    && IsReviewedInitialClockReader(RamLong(host, current))
                    && RamLong(host, stack + 66) == 0x60C60
                    && RamLong(host, stack + 70) == CallbackReturn
                    && RamLong(host, stack + 74) == 0x6484
                    && host.ReadMainRamByte(0xF730) == 0;
                return dryObjectTailCut;
            }
            if (betweenCallbacks) {
                // VInt_0_NoWater does not change the inputs to the reviewed dry
                // callbacks or drain their queued art (sonic3k.asm:633-670).
                dryObjectTailCut = host.ReadMainRamByte(0xF730) == 0;
                return true;
            }

            // HCZWaterSplash_QueueSkimDma (sonic3k.asm:75398-75403) calls
            // Add_To_DMA_Queue before tail-jumping to Sprite_OnScreen_Test.
            // Those two suffixes read neither clock nor RNG. VInt_0 only
            // publishes palette/water control here and cannot spend the DMA
            // submission (VInt_0_Level, sonic3k.asm:606-630). Verify both
            // saved return addresses and the live routine so another queue
            // caller cannot claim this cut. All later object dispatches
            // still need independent closure validation.
            uint returnPc = RamLong(host, stack + 66);
            uint callerReturnPc = RamLong(host, stack + 70);
            uint objectRoutine = RamLong(host, current);
            lastObjectTailDiagnostic += " object=" + objectRoutine.ToString("X6");
            if (pc == AnimationFrameRead || pc == AnimationSetFacing || pc == LightningShieldCheckBlank) {
                // Animate_Sprite (sonic3k.asm:36197-36226), during the first
                // dry shield or dust animation. The suffix updates the local
                // mapping and queues art before Draw_Sprite. Neither PLCLoad_Shields
                // nor DashDust_Load_DPLC reads the VInt or RNG clocks, and
                // VInt_0_NoWater cannot service their DMA requests outside
                // Competition mode (34980-35010,34180-34215,633-670).
                if (host.ReadMainRamByte(0xF730) != 0 || S3KRam.U16(host, 0xFFE8) != 0
                    || RamLong(host, stack + 40) != 0xFFFFB000
                    || S3KRam.U16(host, current + 0x42) != S3KRam.PlayerBase
                    || (host.ReadMainRamByte(S3KRam.PlayerBase + 0x2A) & 0x40) != 0
                    || host.ReadMainRamByte(current + 0x20) != 0
                    || host.ReadMainRamByte(current + 0x23) != 0) return false;
                if (pc == LightningShieldCheckBlank) {
                    // Obj_LightningShield_Main (sonic3k.asm:34773-34813)
                    // before cmpi.b #$1C,anim(a2). Require P1's normal,
                    // newly installed shield. The suffix follows P1, takes
                    // the normal animation and draws. Exclude destruction,
                    // palette flashes and spark creation.
                    dryObjectTailCut = objectRoutine == 0x19732
                        && returnPc == CallbackReturn && callerReturnPc == 0x6484
                        && (host.ReadMainRamByte(S3KRam.PlayerBase + 0x2B) & 0x73) == 0x21
                        && host.ReadMainRamByte(S3KRam.PlayerBase + 0x20) != 0x1C
                        && host.ReadMainRamByte(current + 0x21) == 1
                        && host.ReadMainRamByte(current + 0x24) == 0;
                    return dryObjectTailCut;
                }
                if (callerReturnPc != CallbackReturn || RamLong(host, stack + 74) != 0x6484) return false;
                // Obj_FireShield_Main's first normal script and loc_18C94's
                // first dust script (34718-34729,34104-34109). Check A1 after
                // Animate_Sprite has resolved the corresponding table offset.
                uint script = RamLong(host, stack + 36);
                dryObjectTailCut = pc == AnimationFrameRead
                    ? objectRoutine == 0x19602 && returnPc == 0x19672 && script == 0x19A06
                    : objectRoutine == 0x18B3E && returnPc == 0x18CA0 && script == 0x18DCA;
                return dryObjectTailCut;
            }
            if (pc == SolidObjectFullCheckPlayerTwo) {
                // SolidObjectFull (sonic3k.asm:41045-41054) has finished P1
                // and restored D1-D4. With P2 inactive, only the return and
                // HCZSnakeBlocks_Main's range check, draw or deletion remain
                // (50939-50964). These use neither the clock nor RNG and do
                // not touch the palette or H-int command. Keep checking each
                // later dispatch, including children allocated in this pass.
                dryObjectTailCut = false;
                return objectRoutine == 0x25724 && returnPc == 0x25744
                    && callerReturnPc == CallbackReturn && RamLong(host, stack + 74) == 0x6484
                    && RamLong(host, stack + 36) == 0xFFFFB000
                    && (host.ReadMainRamByte(S3KRam.PlayerBase + S3KRam.ObjectSlotSize + 4) & 0x80) == 0
                    && CanPublishNormalPalette(host);
            }
            if (onScreenTest) {
                // Sprite_OnScreen_Test (sonic3k.asm:37302-37319) reads x_pos and
                // Camera_X_pos_coarse_back, then tail-branches to Draw_Sprite or
                // to Delete_Current_Sprite after clearing the respawn bit.
                // Draw_Sprite (36171-36190) only appends the object to
                // Sprite_table_input, which VInt_0 never reads outside
                // Competition mode. Neither reads the clock or the RNG. VInt_0_Level only uploads
                // the palette and publishes H-int control when wet (606-631) and
                // does neither when dry (633-670), so no input changes. Admit
                // only the tail-jumped form: the saved return is the object
                // callback's and its caller is the initial object pass, so no
                // unreviewed object code resumes. A wet cut never takes the
                // pre-clock-read split, and later dispatches still need
                // independent closure validation.
                bool tailJumped = returnPc == CallbackReturn && callerReturnPc == 0x6484;
                dryObjectTailCut = tailJumped && host.ReadMainRamByte(0xF730) == 0;
                return tailJumped;
            }
            if (pc == ResetPlayerHistoryLoop) {
                // Sonic_Init -> Reset_Player_Position_Array (sonic3k.asm:
                // 21967-21977,22202-22218). The suffix fills RAM and returns.
                // Verify the callback's real slot, routine and returns before
                // admitting only the dry interrupt. Its observed later SST
                // dispatches still require independent closure validation.
                dryObjectTailCut = current == S3KRam.PlayerBase && objectRoutine == 0x10A94
                    && host.ReadMainRamByte(current + 5) == 2
                    && returnPc == 0x10BAC && callerReturnPc == CallbackReturn
                    && host.ReadMainRamByte(0xF730) == 0;
                return dryObjectTailCut;
            }
            if (pc == DashDustInit) {
                // The first DashDust routine initializes local sprite state,
                // then reads player state and queues DPLC (sonic3k.asm:
                // 33994-34113). A dry zero routine doesn't affect those inputs
                // or spend queued DMA. Verify both native returns.
                dryObjectTailCut = objectRoutine == 0x18B3E && host.ReadMainRamByte(current + 5) == 0
                    && returnPc == CallbackReturn && callerReturnPc == 0x6484
                    && host.ReadMainRamByte(0xF730) == 0;
                return dryObjectTailCut;
            }
            if (knucklesInit) {
                // Obj_Knuckles falls through Knuckles_Normal into Knuckles_Init
                // (sonic3k.asm:30389-30426), whose rts returns to the object
                // pass. After the routine advance, the suffix reads
                // Last_star_post_hit, Special_bonus_entry_flag and the player's
                // position and art, writes the saved-state words and fills the
                // position history (Reset_Player_Position_Array, 22202-22218).
                // It reads neither the clock nor the RNG. VInt_0_Level only
                // uploads the palette and publishes H-int control when wet
                // (606-631) and does neither when dry (633-670). Verify the
                // player slot, routine, advanced state and native returns.
                bool admitted = current == S3KRam.PlayerBase && objectRoutine == 0x16444
                    && host.ReadMainRamByte(current + 5) == 2
                    && returnPc == CallbackReturn && callerReturnPc == 0x6484;
                dryObjectTailCut = admitted && host.ReadMainRamByte(0xF730) == 0;
                return admitted;
            }
            if (attributes) {
                // Inside SetUp_ObjAttributes (sonic3k.asm:176992-177009), called
                // by Obj_GumballTriangleBumper's init (127693-127695) and
                // returning to $60F38. It copies ROM attributes, sets the
                // world-coordinates bit and advances the routine; the rest is
                // the reviewed bumper init below. Verify the bumper slot's
                // routine, the nested returns and the initial object pass.
                dryObjectTailCut = objectRoutine == 0x60F2E && returnPc == 0x60F38
                    && callerReturnPc == CallbackReturn && RamLong(host, stack + 74) == 0x6484
                    && host.ReadMainRamByte(0xF730) == 0;
                return dryObjectTailCut;
            }
            if (pc == TriangleBumperSetUp) {
                // Obj_GumballTriangleBumper's init, between its LEA and JSR
                // SetUp_ObjAttributes (sonic3k.asm:127693-127730). The suffix
                // copies ROM attributes, then reads $FF2020 and the players,
                // may queue a spring SFX, and draws (sub_60F94, 127735-127760).
                // Dry VInt_0 changes none of these inputs and reads neither
                // the clock nor the RNG (633-670). Verify the native returns.
                dryObjectTailCut = objectRoutine == 0x60F2E && returnPc == CallbackReturn
                    && callerReturnPc == 0x6484 && host.ReadMainRamByte(0xF730) == 0;
                return dryObjectTailCut;
            }
            return returnPc == SkimDmaReturn && callerReturnPc == CallbackReturn
                && objectRoutine == SkimMain;
        }

        // VInt_0_Level (sonic3k.asm:606-631) publishes the normal palette
        // only when water is present but does not cover the screen. Require
        // the disabled line counter and no deferred H-int work at both cuts.
        private static bool CanPublishNormalPalette(IGpgxHost host)
        {
            return (host.ReadMainRamByte(0xF600) & 0x7F) == 0x0C
                && host.ReadMainRamByte(0xF730) != 0
                && S3KRam.U16(host, 0xF64E) == 0
                && S3KRam.U16(host, 0xF624) == 0x8AFF
                && S3KRam.U16(host, 0xFFE8) == 0
                && host.ReadMainRamByte(0xF62A) == 0;
        }

        private bool IsReviewedWaterCopy(IGpgxHost host, int stack)
        {
            // LoadWaterPalette -> LoadPalette2 (sonic3k.asm:7888-7890,
            // 9889-9899,5383-5396). At DBF the postincremented A3 and
            // remaining D7 longs must finish exactly at Water_palette_end.
            // The animation and copy read neither clock nor RNG and VInt_0
            // never drains their art queue. Compare every byte it publishes
            // with presentation entry, without exporting palette or CPU data.
            if (!normalPaletteCaptured || !CanPublishNormalPalette(host)
                || RamLong(host, stack + 66) != 0x7A06
                || RamLong(host, stack + 70) != 0x649A) return false;
            uint cursor = RamLong(host, stack + 44);
            uint remaining = RamLong(host, stack + 28) & 0xFFFF;
            if (cursor < 0xFFFFF084 || cursor > 0xFFFFF100
                || 0xFFFFF100 - cursor != 4 * remaining) return false;
            for (int i = 0; i < normalPalette.Length; i++)
                if (host.ReadMainRamByte(0xFC00 + i) != normalPalette[i]) return false;
            return true;
        }

        private bool IsReviewedPostAnimationCut(IGpgxHost host)
        {
            var cpu = host as ICpuRegisterReader;
            if (cpu == null) return false;
            int stack = (int)(cpu.ReadCpuRegister("M68K A7") & 0xFFFF);
            uint pc = RamLong(host, stack + 62);
            uint returnPc = RamLong(host, stack + 66);
            int waterFlag = host.ReadMainRamByte(0xF730);
            lastObjectTailDiagnostic = "IRQ PC=" + pc.ToString("X6")
                + " return=" + returnPc.ToString("X6") + " Water_flag=" + waterFlag;

            if (pc == 0x3E08) return IsReviewedWaterCopy(host, stack);

            // PLCLoad_AnimalsAndExplosion tail-jumps to Load_PLC_Raw and
            // returns straight to loc_64DC (sonic3k.asm:7896-7907,
            // 180966-180974). Load_PLC_Raw ($172C-$1746, 2063-2083) only finds
            // a free Nem_decomp_queue slot and copies the PLC entries; the
            // suffix after loc_64DC fades the palette to black and writes the
            // controller, star-post and game-mode words (7906-7915). VInt_0
            // doesn't drain Nemesis or DMA or poll pads. When wet it also
            // uploads the current palette to CRAM and the H-int counter to the
            // VDP (606-631); those are hardware writes, and its RAM effects
            // match the dry path (633-670). None of these operations read the
            // interrupt or RNG counters. Retain the existing pre-animation
            // presentation cut for this independently proved tail.
            if (pc >= 0x172C && pc < 0x1746 && returnPc == 0x64DC) return true;

            // GetDemoPtr ($75D2-$75FA, 9489-9499), called just before the
            // zone checks that lead into the tail above (7893-7907). It sets
            // the demo pointer, controller words and Demo_start_button; VInt_0
            // polls no pads and reads none of them. Outside Competition mode
            // the suffix is the zone checks plus the reviewed
            // PLCLoad_AnimalsAndExplosion and loc_64DC tail. Competition mode
            // branches to loc_663A instead, which is not reviewed here.
            if (pc >= 0x75D2 && pc < 0x75FA && returnPc == 0x64BA
                && S3KRam.U16(host, 0xFFE8) == 0) return true;

            // The presentation body between LoadWaterPalette's return and the
            // GetDemoPtr call: clearing Water_palette_line_2, then unlocking
            // both controllers (7890-7893, $649A-$64BA). A dry VInt_0 reads
            // neither Water_palette nor the controller locks; a wet one can
            // upload Water_palette, so only the dry cut is admitted. The suffix
            // is the GetDemoPtr cut above, outside Competition mode.
            if (pc >= 0x649A && pc < 0x64BA && waterFlag == 0
                && S3KRam.U16(host, 0xFFE8) == 0) return true;

            // AnimateTiles_DoAniPLC ($286E4-$28750, 55536-55594) reached by a
            // tail jump from Animate_Tiles, returning to $6490 (7888). It ticks
            // the Anim_Counters scripts and queues art with Add_To_DMA_Queue;
            // a dry VInt_0 drains no DMA and reads no counters. The suffix sets
            // Demo_timer, runs LoadWaterPalette, which returns at once when
            // dry (9853-9919), then reaches the dry palette-clear cut above.
            // Only the dry cut outside Competition mode is admitted.
            bool dryNonCompetition = waterFlag == 0 && S3KRam.U16(host, 0xFFE8) == 0;
            // The same script's Add_To_DMA_Queue call ($2872E, 55579) runs
            // Add_To_DMA_Queue ($1526-$1588, 1695-1763) with no saved registers
            // between, so DoAniPLC's own return to $6490 follows $28734. It
            // writes only the DMA queue words and DMA_queue_slot, which a dry
            // VInt_0 never reads; the suffix is the dry DoAniPLC cut above.
            if (pc >= 0x1526 && pc < 0x1588 && returnPc == 0x28734
                && RamLong(host, stack + 70) == 0x6490 && dryNonCompetition) return true;

            return pc >= 0x286E4 && pc < 0x28750 && returnPc == 0x6490 && waterFlag == 0
                && S3KRam.U16(host, 0xFFE8) == 0;
        }

        private void ValidateIndependentObjectDispatch(IGpgxHost host)
        {
            uint target = SampleObjectDispatch(host);
            int address = (int)(((host as ICpuRegisterReader).ReadCpuRegister("M68K A0")) & 0xFFFF);
            // Reviewed closures in skdisasm 8b2cf3c4: StillSprite, TitleCard,
            // TitleCardElement/RedBanner, first SSEntryRing invocation,
            // HCZSnakeBlocks/SpinningColumn, DashDust and HCZWaveSplash.
            // These use local/level counters, never V_int_run_count/Lag_frame_count.
            // VInt_0 does not service their queued art. Unknown children fail closed.
            switch (target) {
                case 0x2B928: case 0x2D690: case 0x2D95C: case 0x2D8E2:
                case 0x6166A: case 0x256BE: case 0x32656: case 0x18B3E: case 0x1F202:
                // Obj_Tails_Tail: parent pose, local animation and queued DPLC
                // (sonic3k.asm:30057-30111,29652-29708).
                case 0x160A6:
                    return;
                // Obj_BubbleShield: local animation and queued DPLC plus
                // Player_ResetAirTimer. Admit only the pure air-reset path;
                // the music-restart branch has not been reviewed.
                // sonic3k.asm:34917-34965,33703-33729.
                case 0x198BE:
                    int parent = S3KRam.U16(host, address + 0x42);
                    if (parent == S3KRam.PlayerBase + S3KRam.ObjectSlotSize
                        || (parent == S3KRam.PlayerBase && host.ReadMainRamByte(parent + 0x2C) > 12))
                        return;
                    break;
            }
            if (dryObjectTailCut && host.ReadMainRamByte(0xF730) == 0) {
                switch (target) {
                    // Collision-response clear, path state, mushroom animation
                    // and insta-shield's local animation/DPLC.
                    // sonic3k.asm:8499-8501,39744-39999,82175-82358,34606-34661.
                    case 0x6C2C: case 0x1CCAE: case 0x3E018: case 0x194CE:
                        return;
                    // The pollen selects particles with Random_Number
                    // (81657-81753,3024-3042), which depends only on RNG_seed.
                    // Dry non-competition VInt_0 (633-670) neither reads nor
                    // writes RNG_seed, polls inputs, or spends queued work.
                    // This commutation applies only after the last clock read.
                    // A pending reader requires an RNG-free prefix. Any allocated
                    // child still needs its own checked dispatch.
                    case 0x3DA00:
                        if (!validatePreClockReadCallbacks) return;
                        break;
                    // Obj_FireShield and Obj_LightningShield use the dry
                    // player's state, local animation and queued art. Lightning's
                    // spark velocities are literal (sonic3k.asm:34670-34726,
                    // 34747-34813,34851-34883). Leave the underwater branches closed.
                    case 0x195A6: case 0x196C2:
                        int parent = S3KRam.U16(host, address + 0x42);
                        if ((parent == S3KRam.PlayerBase || parent == S3KRam.PlayerBase + S3KRam.ObjectSlotSize)
                            && (host.ReadMainRamByte(parent + 0x2A) & 0x40) == 0) return;
                        break;
                    // Obj_GumballTriangleBumper's init and loc_60F3E read only
                    // ROM attributes, $FF2020 and the players, then draw or
                    // queue a spring SFX (sonic3k.asm:127693-127760).
                    case 0x60F2E: case 0x60F3E:
                        return;
                    // The machine's platform, dispenser, catch plane, rollers,
                    // springs and sprite mask. First dispatches read player,
                    // parent and local state only (sonic3k.asm:127544-127631,
                    // 127764-127774,127791-127837,128208-128243). A dispense
                    // that creates the RNG-reading $60EBA remains unsupported.
                    case 0x60D58: case 0x60E4C: case 0x61044:
                    case 0x60FFE: case 0x60DAC: case 0x610B6:
                        if (initialClockReadSplit) return;
                        break;
                    // Obj_ICZTeleporter's init allocates its beam after itself,
                    // sets Knuckles' control state and Target_palette words, then
                    // falls into its swing, camera-gated palette restore, solid
                    // check and draw (sonic3k.asm:110529-110600, Gradual_SwingOffset
                    // 92530ff). Obj_TeleporterBeamExpand reads Level_frame_counter,
                    // Camera_Y_pos and Current_zone, sizes its sub-sprites and draws
                    // (91382-91448). Neither reads V_int_run_count or the RNG, and
                    // dry VInt_0 (633-670) uploads no palette and changes none of
                    // their inputs. Level_frame_counter is the main loop's.
                    case 0x53AD4: case 0x459B4:
                        return;
                    // Obj_ICZCrushingColumn's init sets attributes, may create its
                    // child, and selects its routine from the subtype; the wrapper
                    // then runs SolidObjectFull and Sprite_CheckDelete
                    // (sonic3k.asm:188022-188033,188051-188069). No clock or RNG
                    // read. Later routines are not qualified here.
                    case 0x8A44A:
                        if (host.ReadMainRamByte(address + 5) == 0) return;
                        break;
                    // Obj_LRZSolidMovingPlatforms ($2582E) sets attributes and its
                    // mover from the subtype, then falls into loc_2588C: the mover
                    // reads only Oscillating_table and its own fields, followed by
                    // SolidObjectFull and Sprite_OnScreen_Test2 (sonic3k.asm:
                    // 51052-51090, 51091-51223). Oscillating_table is the main
                    // loop's; no clock or RNG read. Only this init callback.
                    case 0x2582E:
                        return;
                    // The rest of the Knuckles run's LRZ initial pass (BK2 row 404494).
                    // Obj_Spring's init sets attributes from the subtype, Reverse_gravity_flag,
                    // Competition_mode and Current_zone, then returns (47545-47694).
                    // Obj_LRZButtonHorizontal and Obj_LRZDoor fall into their solid check,
                    // Level_trigger_array test, Play_SFX (a Z80 RAM write) or GetSineCosine
                    // and Sprite_OnScreen_Test (88267-88319, 88061-88110).
                    // Obj_LRZOrbitingSpikeBallHorizontal reads Level_frame_counter and the
                    // sine table and draws through loc_1B666 (89123-89193, 37412-37428).
                    // Obj_CollapsingBridge sets zone attributes and falls into loc_2095E
                    // with a clear collapse flag: SolidObjectTop and Sprite_OnScreen_Test
                    // (44931-45212). None reads V_int_run_count, Lag_frame_count or the RNG.
                    case 0x22D06: case 0x42CD6: case 0x4292A: case 0x43B3A: case 0x20630:
                        return;
                    // Obj_Toxomister enters Obj_WaitOffscreen, which while the slot is not
                    // yet on screen only draws or deletes it (196781-196782, 180362-180394).
                    // Once on screen it restores the init, which reads V_int_run_count in
                    // sub_8FF5A (196966-196972), so that case is not qualified.
                    case 0x8FD30:
                        if ((host.ReadMainRamByte(address + 4) & 0x80) == 0) return;
                        break;
                    // Tails_Init returns without consuming input or a clock
                    // (26141-26196). The same SST callback can enter Control
                    // instead, which has not been qualified at this cut.
                    case 0x1365C:
                        if (address == S3KRam.PlayerBase + S3KRam.ObjectSlotSize
                            && host.ReadMainRamByte(address + 5) == 0) return;
                        break;
                }
            }
            throw new InvalidOperationException("unreviewed remaining initialization callback "
                + target.ToString("X6") + " at BK2 row " + host.CompletedFrame);
        }

        /// <summary>Reference-only read of the callback about to be dispatched at $1AB02.</summary>
        private static uint SampleObjectDispatch(IGpgxHost host)
        {
            var cpu = host as ICpuRegisterReader;
            if (cpu == null) throw new InvalidOperationException("missing native object dispatch observation");
            uint pointer = cpu.ReadCpuRegister("M68K A0");
            uint target = cpu.ReadCpuRegister("M68K A1");
            int address = (int)(pointer & 0xFFFF);
            int end = S3KRam.PlayerBase + S3KRam.TotalObjectSlots * S3KRam.ObjectSlotSize;
            if (((pointer & 0xFFFF0000) != 0xFFFF0000 && (pointer & 0xFFFF0000) != 0x00FF0000)
                || address < S3KRam.PlayerBase || address >= end
                || (address - S3KRam.PlayerBase) % S3KRam.ObjectSlotSize != 0
                || RamLong(host, address) != target)
                throw new InvalidOperationException("native object dispatch sampling boundary mismatch");
            return target;
        }

        /// <summary>Initial-pass callbacks whose first invocation reads
        /// V_int_run_count or RNG_seed. Obj_GumballMachine copies
        /// V_int_run_count into RNG_seed at $60C7A (sonic3k.asm:127458-127466).
        /// The rule is keyed on that read, not on the zone or route.</summary>
        private static bool IsReviewedInitialClockReader(uint target)
        {
            return target == 0x60C56;
        }

        private static bool RemainingTailHasClockReader(IGpgxHost host)
        {
            var cpu = host as ICpuRegisterReader;
            int stack = (int)(cpu.ReadCpuRegister("M68K A7") & 0xFFFF);
            int current = (int)(RamLong(host, stack + 32) & 0xFFFF);
            int end = S3KRam.PlayerBase + S3KRam.TotalObjectSlots * S3KRam.ObjectSlotSize;
            for (int address = current + S3KRam.ObjectSlotSize; address < end; address += S3KRam.ObjectSlotSize)
                if (IsReviewedInitialClockReader(RamLong(host, address))) return true;
            return false;
        }

        private void RequireClockReader(IGpgxHost host, bool afterRead)
        {
            var cpu = (ICpuRegisterReader)host;
            int stack = (int)(cpu.ReadCpuRegister("M68K A7") & 0xFFFF);
            uint pointer = cpu.ReadCpuRegister("M68K A0");
            if (initialClockReadSplit != afterRead || pendingClockReader != pointer
                || RamLong(host, (int)(pointer & 0xFFFF)) != 0x60CB8
                || RamLong(host, stack) != 0x1AB04 || RamLong(host, stack + 4) != 0x6484)
                throw new InvalidOperationException("unmatched initial clock reader at BK2 row " + host.CompletedFrame);
        }

        private void RequireReaderReturned(IGpgxHost host)
        {
            if (pendingClockReader.HasValue)
                throw new InvalidOperationException("incomplete initial clock read at BK2 row " + host.CompletedFrame);
        }

        private void RequireNoPendingClockRead(IGpgxHost host)
        {
            RequireReaderReturned(host);
            // A service held before a clock read whose reader was never
            // dispatched (for example, deleted by an earlier callback) has no
            // matching production boundary.
            if (validatePreClockReadCallbacks && !initialClockReadSplit)
                throw new InvalidOperationException("pending initial clock read was never dispatched at BK2 row "
                    + host.CompletedFrame);
        }

        private bool RemainingObjectTailIsEmpty(IGpgxHost host)
        {
            // Reference-only native execution observation. No register, slot or
            // object value is exported; production must independently complete
            // its real object pass before matching the next semantic phase.
            var nativeCpu = host as ICpuRegisterReader;
            if (nativeCpu == null) return false;
            uint pointer = nativeCpu.ReadCpuRegister("M68K A0");
            uint loopCount = nativeCpu.ReadCpuRegister("M68K D7") & 0xFFFF;
            // Rejection diagnostics only: never serialized into timing input.
            lastObjectTailDiagnostic = "tail A0=" + pointer.ToString("X8") + " D7=" + loopCount;
            if ((pointer & 0xFFFF0000) != 0xFFFF0000
                && (pointer & 0xFFFF0000) != 0x00FF0000) return false;
            int current = (int)(pointer & 0xFFFF);
            int end = S3KRam.PlayerBase + S3KRam.TotalObjectSlots * S3KRam.ObjectSlotSize;
            if (current < S3KRam.PlayerBase || current >= end
                || (current - S3KRam.PlayerBase) % S3KRam.ObjectSlotSize != 0) return false;
            int next = current + S3KRam.ObjectSlotSize;
            // The actual DBF traversal, not merely the address, must end at
            // the verified SST boundary. Partial/damaged traversals fail closed.
            uint expected = (uint)((end - next) / S3KRam.ObjectSlotSize);
            if (loopCount != expected) {
                lastObjectTailDiagnostic += " expected D7=" + expected;
                return false;
            }
            for (int address = next; address < end; address += S3KRam.ObjectSlotSize) {
                for (int offset = 0; offset < 4; offset++)
                    if (host.ReadMainRamByte(address + offset) != 0) {
                        lastObjectTailDiagnostic += " remaining live head at " + address.ToString("X4");
                        return false;
                    }
            }
            return true;
        }

        private void Register(IGpgxHost host, uint address, Action callback)
        {
            IDisposable hook = host.RegisterExecuteCallback(address, callback);
            if (hook == null) throw new InvalidOperationException("missing initialization execute hook");
            hooks.Add(hook);
        }

        private void Begin(string phase) { events.BeginPhase(phase, fingerprint(phase)); }

        private void Transition(string expected, string next)
        {
            if (!loading) return;
            if (events.ActivePhase != expected)
                throw new InvalidOperationException("unexpected native initialization phase transition");
            events.ResumePhase(); Begin(next);
        }

        public void FlushFrame(int rawFrame, TextWriter output)
        {
            if (disposed) throw new ObjectDisposedException("S3kInitializationTimingObserver");
            events.FlushFrame(rawFrame, output);
            frameLoadOrdinal = loading ? (long?)events.CurrentRepresentedLoadOrdinal : null;
            ambiguousFrameLoad = false;
        }

        public void DiscardUnrepresentedFrame()
        {
            events.DiscardUnrepresentedFrame();
            frameLoadOrdinal = loading ? (long?)events.CurrentRepresentedLoadOrdinal : null;
            ambiguousFrameLoad = false;
        }

        /// <summary>Success-path publication gate; Dispose remains failure-safe cleanup.</summary>
        public void VerifyComplete()
        {
            if (disposed) throw new ObjectDisposedException("S3kInitializationTimingObserver");
            if (loading || validateRemainingObjectCallbacks)
                throw new InvalidOperationException("incomplete native initialization or provisional callback tail");
            events.VerifyComplete();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            for (int index = hooks.Count - 1; index >= 0; index--) hooks[index].Dispose();
            hooks.Clear();
        }
    }
}
