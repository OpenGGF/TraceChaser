using System;
using System.Collections.Generic;
using System.IO;

namespace OpenGGF.BizHawk.Headless
{
    /// <summary>Stock REV01 Level startup, from display masking to the first locked leave wait.</summary>
    internal sealed class S2LevelLoadInitializationTimingObserver : IDisposable
    {
        internal const uint DisplayBeginPc = 0x003EE6;
        internal const uint QueueClearPc = 0x004030;
        internal const uint VintEntryPc = 0x000408;
        private const int VintRoutine = 0xF62A;
        private const string Phase = "display_clear";
        private readonly List<IDisposable> hooks = new List<IDisposable>();
        private readonly InitializationTimingEventEngine events = new InitializationTimingEventEngine();
        private readonly S2InitialLevelPass pass;

        internal S2LevelLoadInitializationTimingObserver(IGpgxHost host, byte[] rom,
                Func<bool> representedRunStarted)
            : this(host, CreateFingerprintResolver(host, rom), representedRunStarted)
        {
            try { pass = new S2InitialLevelPass(host, rom, events, (pc, action) => Register(host, pc, action)); }
            catch { Dispose(); throw; }
        }

        internal S2LevelLoadInitializationTimingObserver(IGpgxHost host, Func<string> fingerprint,
                Func<bool> representedRunStarted)
        {
            try
            {
                // Level (s2.asm:4766-4771) does ClearScreen and LoadTitleCard under the
                // mask. Its next ordinary wait is after the native queue reset.
                Register(host, DisplayBeginPc, () => {
                    if (!representedRunStarted()) return;
                    pass?.BeginDisplay();
                    events.BeginLoad();
                    events.BeginPhase(Phase, fingerprint());
                });
                Register(host, VintEntryPc, () => {
                    if (events.ActivePhase == null && (pass == null || !pass.BetweenCallbacks)) return;
                    if (host.ReadMainRamByte(VintRoutine) != 0)
                        throw new InvalidOperationException("ordinary interrupt inside a synchronous initialization phase");
                    if (pass != null) pass.OnInterrupt();
                    else events.ObserveZeroRoutineInterrupt();
                });
                // Level (s2.asm:4857-4858) clears the DMA command head and resets its writer.
                Register(host, QueueClearPc, () => {
                    if (events.ActivePhase == null) return;
                    pass?.DisplayCleared();
                    events.ResumePhase();
                });
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private static Func<string> CreateFingerprintResolver(IGpgxHost host, byte[] rom)
        {
            RomIdentity.ValidateSonic2Rev01(rom);
            return () => DisplayFingerprint(rom, host.ReadMainRamByte(S2Ram.Zone));
        }

        internal static string DisplayFingerprint(byte[] rom, int zone)
        {
            const int zoneOffsets = 0x15820, descriptors = 0x15832, zoneCount = 17;
            if (zone < 0 || zone >= zoneCount)
                throw new InvalidDataException("S2 display prefix has no ROM title selection");
            var selection = zoneOffsets + zone;
            var letters = descriptors + rom[selection];
            int end = letters;
            while (end < descriptors + 0x100 && rom[end] < 0x80) end += 2;
            if (end >= descriptors + 0x100)
                throw new InvalidDataException("unterminated S2 title letter list");
            return InitializationTimingFingerprint.Compute(rom, Phase, new[] {
                new InitializationTimingFingerprint.RegionSelection((int)DisplayBeginPc, 18),
                new InitializationTimingFingerprint.RegionSelection((int)QueueClearPc, 12),
                new InitializationTimingFingerprint.RegionSelection(0x157B0, 0x70),
                new InitializationTimingFingerprint.RegionSelection(selection, 1),
                new InitializationTimingFingerprint.RegionSelection(letters, end - letters + 1),
                new InitializationTimingFingerprint.RegionSelection(0x7D22C, 2),
                new InitializationTimingFingerprint.RegionSelection(0x7D58A, 2)
            }, Array.Empty<int>());
        }

        private void Register(IGpgxHost host, uint pc, Action callback)
        {
            var hook = host.RegisterExecuteCallback(pc, callback);
            if (hook == null) throw new InvalidOperationException("missing S2 initialization hook");
            hooks.Add(hook);
        }

        internal void FlushFrame(int rawFrame, TextWriter output)
        {
            if (pass == null) events.FlushFrame(rawFrame, output);
            else pass.FlushFrame(rawFrame, output);
        }
        internal void VerifyComplete()
        {
            pass?.VerifyComplete();
            events.VerifyComplete();
        }

        public void Dispose()
        {
            pass?.Dispose();
            for (int i = hooks.Count - 1; i >= 0; i--) hooks[i].Dispose();
            hooks.Clear();
        }
    }
}
