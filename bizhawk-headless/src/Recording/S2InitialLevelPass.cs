using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Region = OpenGGF.BizHawk.Headless.InitializationTimingFingerprint.RegionSelection;
using Cut = OpenGGF.BizHawk.Headless.InitializationTimingFingerprint.S2ObjectCut;

namespace OpenGGF.BizHawk.Headless
{
    /// <summary>
    /// Read-only continuation of the verified REV01 Level observer. Titles and
    /// ordinary upload waits between these synchronous operations are untimed.
    /// The physical V-int hook is shared with the display prefix. No native
    /// counter, slot, address, object ID or decoder progress is serialized.
    /// </summary>
    internal sealed class S2InitialLevelPass : IDisposable
    {
        private enum Stage { Outside, Display, Title, Decode, Upload, Maps, Setup, Placement, Objects, Sprites, Animation }

        private const int KosDec = 0x193A, Primary = 0x4EC2, HtzPatch = 0x4ED0, WfzPatch = 0x4EEC;
        private const int Setup = 0x4140, Placement = 0x4234, Objects = 0x4246, Sprites = 0x424C;
        private const int Animation = 0x4252, LeaveWait = 0x42FA, Dispatch = 0x15FD8, EndPass = 0x15FE4;
        private const int SonicArt = 0x1B848, TailsArt = 0x1D1AC;
        private const int VintRet = 0x45E, WetNormal = 0x500, WetUnderwater = 0x526, WetAfter = 0x54A;
        private readonly IGpgxHost host;
        private readonly ICpuRegisterReader cpu;
        private readonly byte[] rom;
        private readonly InitializationTimingEventEngine events;
        private readonly List<(uint site, Action handler)> loadSites = new List<(uint, Action)>();
        private readonly List<IDisposable> activeHooks = new List<IDisposable>();
        private Stage stage;
        private int decodeEnd, slot, liveId;
        private bool art, dependencyRead, beforeDispatch, beforeSprites;
        private Action deferredArt;
        private byte[] dispatchInputs, deferredInputs, animationInputs, phaseInputs;
        private int wetBranch;
        private byte[] wetInputs;
        private TextWriter edgeWriter;
        private int edgeFrame;

        internal S2InitialLevelPass(IGpgxHost host, byte[] rom, InitializationTimingEventEngine events,
                Action<uint, Action> permanent)
        {
            this.host = host;
            cpu = host as ICpuRegisterReader ?? throw new InvalidDataException("S2 load observation requires CPU registers");
            this.rom = rom;
            this.events = events;
            // The owning observer has already verified the whole retail image.
            // Validate each selected boundary before installing the pass.
            Verify(Primary, "6100CA763609");
            Verify(HtzPatch, "41F900098AB443F9FFFF3F806100CA5C363C");
            Verify(WfzPatch, "41F9000C7EC443F9FFFF60E06100CA40363C");
            Verify(Setup, "61000E0A4EB9000402D4");
            Verify(0x4F4C, "4EF90000E3C6");
            Verify(Placement, "4EB900017AA4");
            Verify(Objects, "4EB900015F9C4EB90001660461000D04");
            Verify(Dispatch, "4E91700041E8004051CFFFEA4E75");
            Verify(SonicArt, "70001028001AB038F766");
            Verify(TailsArt, "70001028001AB038F7DE");
            Verify(LeaveWait, "11FC000CF62A");
            Verify(WetNormal, "4BF900C000042ABC940093402ABC96FD9580");
            Verify(WetUnderwater, "4BF900C000042ABC940093402ABC96F89540");
            Verify(WetAfter, "3AB8F62433FC8230");
            Verify(VintRet, "52B8FE0C");
            Verify(0x4EA8, "45F900042594");
            Verify(0x4F58, "4EF90003FCC4");
            Verify(0x3390, "2238F636");

            permanent(Primary, BeginDecode);
            // Never mutate the host's callback collection from an execute
            // callback. The display mask necessarily spans a physical row.
            // A shorter prefix is rejected before it can provide any timing.
            Action<uint, Action> hook = (site, handler) => loadSites.Add((site, handler));
            foreach (int end in new[] { Primary + 4, HtzPatch + 16, WfzPatch + 16 })
                hook((uint)end, () => {
                    if (stage != Stage.Decode || decodeEnd != end) return;
                    events.ResumePhase();
                    stage = Stage.Upload;
                });
            hook(Setup, () => {
                if (stage == Stage.Outside) return;
                Require(Stage.Upload);
                // loadZoneBlockMaps returns after PalLoad_Now (s2.asm:20107-20116).
                // A wet interrupt during DrawInitialBG already sees those colours.
                stage = Stage.Maps;
                phaseInputs = VisibleInputs();
                BeginTrampoline("level_setup", Setup);
            });
            hook(Setup + 4, () => {
                if (stage == Stage.Outside) return;
                Require(Stage.Maps);
                events.ResumePhase();
                BeginCall(Stage.Setup, "level_setup", Setup + 4);
            });
            hook(Placement, () => {
                if (stage == Stage.Outside) return;
                Require(Stage.Setup);
                events.ResumePhase();
                BeginCall(Stage.Placement, "initial_placement", Placement);
            });
            hook(Objects, () => {
                if (stage == Stage.Outside) return;
                Require(Stage.Placement);
                events.ResumePhase();
                stage = Stage.Objects;
            });
            hook(Dispatch, DispatchObject);
            hook(SonicArt, () => PublishArt(1));
            hook(TailsArt, () => PublishArt(2));
            hook(Dispatch + 2, ReturnFromObject);
            hook(Sprites, BeginSprites);
            hook(Animation, BeginAnimation);
            hook(LeaveWait, () => {
                if (stage == Stage.Outside) return;
                Require(Stage.Animation);
                events.ResumePhase();
                stage = Stage.Outside;
                animationInputs = null;
            });
            hook(WetNormal, () => SelectWetPalette(WetNormal));
            hook(WetUnderwater, () => SelectWetPalette(WetUnderwater));
            hook(WetAfter, CompleteWetService);
            WatchDependencies(hook);
        }

        internal void BeginDisplay()
        {
            Require(Stage.Outside);
            if (W(0xFFD8) != 0) throw new InvalidDataException("Two-player competition has a different title pass");
            stage = Stage.Display;
        }

        internal void DisplayCleared()
        {
            Require(Stage.Display);
            if (activeHooks.Count == 0) throw new InvalidDataException("Unobserved S2 display prefix");
            stage = Stage.Title;
        }

        private void Require(Stage expected)
        {
            if (stage != expected || wetBranch != 0)
                throw new InvalidDataException("S2 load expected " + expected + " but encountered " + stage
                    + (wetBranch == 0 ? "" : " inside wet interrupt service"));
        }

        // LoadZoneTiles (s2.asm:6471-6499) decodes one or two chunks, then
        // runs the ordinary upload loop. The patch belongs to the same phase.
        private void BeginDecode()
        {
            if (stage == Stage.Outside) return;
            Require(Stage.Title);
            int zone = B(S2Ram.Zone);
            int source = Register("M68K A0") & 0xFFFFFF;
            int pointer = RomLong(0x4EAA) + zone * 12;
            if (zone >= 17 || (RomLong(pointer) & 0xFFFFFF) != source || (Register("M68K A1") & 0xFFFF) != 0)
                throw new InvalidDataException("Unverified LevelArtPointers selection or decode destination");
            var regions = new List<Region> { new Region(Primary, 4), new Region(KosDec, 2), new Region(source, 2) };
            var destinations = new List<int> { 0 };
            decodeEnd = Primary + 4;
            int patch = zone == 7 ? HtzPatch : zone == 6 ? WfzPatch : 0;
            if (patch != 0)
            {
                regions.Add(new Region(RomLong(patch + 2) & 0xFFFFFF, 2));
                destinations.Add(RomLong(patch + 8) & 0xFFFF);
                decodeEnd = patch + 16;
            }
            stage = Stage.Decode;
            phaseInputs = VisibleInputs();
            events.BeginPhase("level_data_decode",
                InitializationTimingFingerprint.Compute(rom, "level_data_decode", regions, destinations));
        }

        private void BeginCall(Stage next, string phase, int call)
        {
            stage = next;
            phaseInputs = VisibleInputs();
            events.BeginPhase(phase, InitializationTimingFingerprint.Compute(rom, phase, new[] {
                new Region(call, 6), new Region(RomLong(call + 2), 2)
            }, Array.Empty<int>()));
            ResolveEdge();
        }

        // RunObject / RunNextObject (s2.asm:29833-29848) dispatch each live
        // object, including every title piece, from the ROM index. An IRQ
        // exactly at the call has already named that same pending operation.
        private void DispatchObject()
        {
            if (stage != Stage.Objects) return;
            int address = Register("M68K A0") & 0xFFFF;
            int id = B(address);
            // The title bit selects the 128-slot walk (s2.asm:29810-29817).
            if (address < 0xB000 || address >= 0xD000 || (address & 63) != 0 || id == 0
                    || RomLong(Dispatch - 2 + (sbyte)rom[Dispatch - 1] + id * 4) != Register("M68K A1"))
                throw new InvalidDataException("Unverified native RunObject dispatch");
            if (beforeDispatch)
            {
                if (id != liveId || address != slot) throw new InvalidDataException("Interrupted dispatch changed");
                beforeDispatch = false;
                return;
            }
            if (liveId != 0 || beforeSprites) throw new InvalidDataException("Overlapping initial object callbacks");
            slot = address;
            liveId = id;
            art = false;
            dispatchInputs = id == 0x18 || id == 0xA7 ? ServiceInputs() : null;
            BeginObject(Cut.Dispatch);
        }

        private void BeginObject(Cut cut)
        {
            dependencyRead = false;
            events.BeginPhase("initial_objects", InitializationTimingFingerprint.ComputeS2ObjectCut(rom, Dispatch, liveId, cut));
            ResolveEdge();
        }

        private void PublishArt(int player)
        {
            if (stage != Stage.Objects) return;
            if (liveId != player || art || slot != (Register("M68K A0") & 0xFFFF))
                throw new InvalidDataException("Unmatched player art commitment");
            art = true;
            if (deferredArt == null)
            {
                events.ResumePhase();
                BeginObject(Cut.PlayableArtPublication);
                return;
            }
            if (!deferredInputs.SequenceEqual(ServiceInputs()))
                throw new InvalidDataException("Player interrupt changed service inputs before DPLC publication");
            deferredArt();
            deferredArt = null;
            deferredInputs = null;
        }

        private void ReturnFromObject()
        {
            if (stage != Stage.Objects) return;
            if (liveId == 0 || beforeDispatch || deferredArt != null || ((liveId == 1 || liveId == 2) && !art))
                throw new InvalidDataException("Initial callback did not reach its prepared return");
            events.ResumePhase();
            liveId = 0;
            dispatchInputs = null;
        }

        private void BeginSprites()
        {
            if (stage == Stage.Outside) return;
            if (beforeSprites) { Require(Stage.Sprites); beforeSprites = false; return; }
            Require(Stage.Objects);
            if (liveId != 0) throw new InvalidDataException("RunObjects did not return");
            BeginCall(Stage.Sprites, "initial_presentation", Sprites);
        }

        private void BeginAnimation()
        {
            if (stage == Stage.Outside) return;
            Require(Stage.Sprites);
            if (beforeSprites) throw new InvalidDataException("BuildSprites was not reached");
            // Level_FromCheckpoint (s2.asm:5007-5009). Shipped Vint0_noWater
            // can publish this newly built SAT during AniArt_Load. It cannot
            // be moved to the far side of BuildSprites.
            events.ResumePhase();
            stage = Stage.Animation;
            dependencyRead = false;
            animationInputs = VisibleInputs();
            BeginTrampoline("initial_presentation", Animation);
        }

        private void BeginTrampoline(string phase, int call)
        {
            int jump = call + 2 + (short)((rom[call + 2] << 8) | rom[call + 3]);
            events.BeginPhase(phase, InitializationTimingFingerprint.Compute(rom,
                phase, new[] { new Region(call, 4), new Region(jump, 6),
                    new Region(RomLong(jump + 2), 2) }, Array.Empty<int>()));
        }

        internal bool BetweenCallbacks { get { return stage == Stage.Objects && liveId == 0; } }

        internal void OnInterrupt()
        {
            // An outstanding H-int update can drain the FIFO (s2.asm:1255-1264).
            // Reject it, competition, and any pending sndDriverInput request.
            if (activeHooks.Count == 0 || wetBranch != 0 || deferredArt != null || B(0xF600) != 0x8C
                    || W(0xFFD8) != 0 || B(0xF64F) != 0
                    || W(0xFFE0) != 0 || W(0xFFE2) != 0 || B(0xFFE4) != 0)
                throw new InvalidDataException("Unsupported S2 routine-zero service");
            int sp = Register("M68K A7");
            int pc = W(sp + 2) << 16 | W(sp + 4);
            bool wet = B(0xF730) != 0;
            switch (stage)
            {
                case Stage.Display:
                    if (pc != 0x1581E && pc != 0x3EF8) throw BadCut(pc);
                    break;
                case Stage.Decode:
                    if (pc < KosDec || pc > 0x19D8 || W(0xDC00) != 0
                            || !phaseInputs.SequenceEqual(VisibleInputs())) throw BadCut(pc);
                    break;
                case Stage.Maps:
                case Stage.Setup:
                case Stage.Placement:
                    // Compare at the operation's actual boundary. In particular,
                    // WaterEffects (s2.asm:5273-5296) can change the palette
                    // selector and the next H-int position inside setup.
                    if (W(0xDC00) != 0 || !phaseInputs.SequenceEqual(VisibleInputs())) throw BadCut(pc);
                    break;
                case Stage.Objects:
                    if (pc == EndPass && liveId == 0)
                    {
                        // The terminating RTS cannot run another callback. Require
                        // the actual BuildSprites call after the interrupt returns.
                        BeginSprites();
                        beforeSprites = true;
                    }
                    else if (pc == Dispatch && liveId == 0)
                    {
                        DispatchObject();
                        beforeDispatch = true;
                    }
                    else if (!wet && liveId == 1 && !art && W(0xDC00) == 0
                            && ((pc >= 0x1A15C && pc <= 0x1A18C) || pc == 0x3F598))
                    {
                        // Sonic_RecordPos / Sonic_Water (s2.asm:36341-36371)
                        // or TouchResponse's object scan. Hold proof until the
                        // actual DPLC boundary, checking every intervening read.
                        events.ResumePhase();
                        BeginObject(Cut.PlayableArtPublication);
                        deferredInputs = ServiceInputs();
                        deferredArt = events.BeginInitialObjectInterruptCut();
                        return;
                    }
                    else if (!((liveId == 0x18 && pc == 0x10632 && !wet)
                                 || (liveId == 0xA7 && pc == 0x18010 && wet))
                            || slot != (Register("M68K A0") & 0xFFFF)
                            || dependencyRead || !dispatchInputs.SequenceEqual(ServiceInputs()))
                        throw BadCut(pc);
                    break;
                case Stage.Animation:
                    // QueueDMATransfer (s2.asm:1713-1750) is appending a
                    // descriptor. Lag service never drains the FIFO. Validate
                    // the completed SAT and scroll inputs independently of it.
                    if (pc < 0x144E || pc >= 0x14AC || dependencyRead || !animationInputs.SequenceEqual(VisibleInputs()))
                        throw BadCut(pc);
                    break;
                default: throw BadCut(pc);
            }
            if (wet)
            {
                // A submerged checkpoint needs a separately qualified
                // WaterEffects pass before the first placement.
                if (B(0xF64E) != 0) throw BadCut(pc);
                wetBranch = WetNormal;
                wetInputs = ServiceInputs();
            }
            else events.ObserveZeroRoutineInterrupt();
        }

        private InvalidDataException BadCut(int pc)
        {
            return new InvalidDataException("Unqualified S2 " + stage + " interrupt at $" + pc.ToString("X6"));
        }

        // Vint_Lag (s2.asm:529-584) selects exactly one palette branch.
        // Both preserve the previous sprite table and pending command queue.
        private void SelectWetPalette(int branch)
        {
            if (wetBranch == 0) return;
            if (wetBranch != branch) throw new InvalidDataException("Wrong wet palette branch");
            wetBranch = WetAfter;
        }

        private void CompleteWetService()
        {
            if (wetBranch == 0) return;
            if (wetBranch != WetAfter || !wetInputs.SequenceEqual(ServiceInputs()))
                throw new InvalidDataException("Wet service changed palette, sprite, scroll or DMA state");
            wetBranch = 0;
            wetInputs = null;
            events.ObserveZeroRoutineInterrupt();
        }

        private byte[] VisibleInputs()
        {
            // Wet Vint_Lag publishes one palette. Dry Vint0_noWater uses
            // scroll and the last CPU SAT even in single-player (fixBugs=0,
            // s2.asm:547-642). Neither path consumes the transfer queue.
            var bytes = new List<byte> { (byte)B(0xF730), (byte)B(0xF624), (byte)B(0xF625) };
            if (B(0xF730) != 0)
            {
                bytes.Add((byte)B(0xF64E));
                int palette = B(0xF64E) == 0 ? 0xFB00 : 0xF080;
                for (int i = 0; i < 0x80; i++) bytes.Add(host.ReadMainRamByte(palette + i));
            }
            else AppendSpriteAndScroll(bytes);
            return bytes.ToArray();
        }

        private void AppendSpriteAndScroll(List<byte> bytes)
        {
            foreach (var region in new[] { (0xF800, 0x280), (0xF616, 4), (0xF61E, 4) })
                for (int i = 0; i < region.Item2; ++i)
                    bytes.Add(host.ReadMainRamByte(region.Item1 + i));
        }

        private byte[] ServiceInputs()
        {
            var bytes = new List<byte>(VisibleInputs());
            if (B(0xF730) != 0) AppendSpriteAndScroll(bytes);
            for (int i = 0; i < 0x100; ++i) bytes.Add(host.ReadMainRamByte(0xDC00 + i));
            return bytes.ToArray();
        }

        private void WatchDependencies(Action<uint, Action> hook)
        {
            // RandomNumber and the absolute-short readers in the reviewed
            // stock routines, as in the lock-on observer. The service's own
            // VintRet increment is not a gameplay clock dependency.
            var operands = new HashSet<int> { 0xFE04, 0xFE05, 0xFE0C, 0xFE0D, 0xFE0E, 0xFE0F,
                0xF636, 0xF637, 0xF638, 0xF639 };
            var sites = new SortedSet<int> { 0x3390 };
            for (int pc = 0; pc + 5 < rom.Length; pc += 2)
            {
                int op = rom[pc] << 8 | rom[pc + 1];
                if (((op & 63) == 0x38 && operands.Contains(rom[pc + 2] << 8 | rom[pc + 3]))
                    || ((op & 0xF03F) == 0x0038 && operands.Contains(rom[pc + 4] << 8 | rom[pc + 5])))
                    sites.Add(pc);
            }
            sites.Remove(VintRet);
            foreach (int pc in sites)
                hook((uint)pc, () => {
                    if (deferredArt != null) events.ObserveInitialObjectDependencyRead();
                    if (stage == Stage.Objects || stage == Stage.Animation) dependencyRead = true;
                    else if (events.ActivePhase != null)
                        throw new InvalidDataException("Clock/RNG read inside S2 " + stage + " at $" + pc.ToString("X6"));
                });
        }

        // If a row ends during the empty-slot walk, wait for the next
        // dispatch or the terminal RTS to identify the pending operation.
        // Flush its HOLD on the earlier row before observing any new service.
        internal void FlushFrame(int frame, TextWriter writer)
        {
            if (stage == Stage.Display && activeHooks.Count == 0)
            {
                foreach (var site in loadSites)
                    activeHooks.Add(host.RegisterExecuteCallback(site.site, site.handler)
                        ?? throw new InvalidOperationException("Missing S2 initialization hook"));
            }
            if (stage == Stage.Outside && activeHooks.Count != 0) ReleaseHooks();
            if (edgeWriter != null || deferredArt != null || wetBranch != 0)
                throw new InvalidDataException("Incomplete S2 interrupt or callback boundary");
            if (!BetweenCallbacks) { events.FlushFrame(frame, writer); return; }
            edgeFrame = frame;
            edgeWriter = writer;
        }

        private void ResolveEdge()
        {
            if (edgeWriter == null) return;
            events.FlushFrame(edgeFrame, edgeWriter);
            edgeWriter = null;
        }

        internal void VerifyComplete()
        {
            Require(Stage.Outside);
            if (edgeWriter != null || deferredArt != null || beforeDispatch || beforeSprites)
                throw new InvalidDataException("Incomplete S2 initial callback");
        }

        private void ReleaseHooks()
        {
            for (int i = activeHooks.Count - 1; i >= 0; --i) activeHooks[i].Dispose();
            activeHooks.Clear();
        }

        public void Dispose() { ReleaseHooks(); }

        private int Register(string name) => unchecked((int)cpu.ReadCpuRegister(name));
        private int B(int address) => host.ReadMainRamByte(address & 0xFFFF);
        private int W(int address) => B(address) << 8 | B(address + 1);
        private int RomLong(int address) => rom[address] << 24 | rom[address + 1] << 16
            | rom[address + 2] << 8 | rom[address + 3];

        private void Verify(int address, string expected)
        {
            for (int i = 0; i < expected.Length; i += 2)
                if (rom[address + i / 2] != Convert.ToByte(expected.Substring(i, 2), 16))
                    throw new InvalidDataException("Invalid S2 initialization site $" + address.ToString("X6"));
        }
    }
}
