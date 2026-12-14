using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace OpenGGF.BizHawk.Headless.Tests
{
    internal static class InitializationTimingEventEngineTests
    {
        private const string Fp = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

        public static void Register(ICollection<TestMain.TestCase> tests)
        {
            tests.Add(new TestMain.TestCase("InitializationTiming native same-row service and phase ordering", SameRowOrder));
            tests.Add(new TestMain.TestCase("InitializationTiming S2 object cut preserves RNG read order", S2ObjectCutPreservesReads));
            tests.Add(new TestMain.TestCase("InitializationTiming S2 object cut fingerprints the selected callback", S2ObjectCutFingerprint));
            tests.Add(new TestMain.TestCase("InitializationTiming readiness excludes bootstrap and structural owners", ReadinessScope));
            tests.Add(new TestMain.TestCase("InitializationTiming readiness retains the final load row only until reconciliation", ReadinessFinalRow, game: "s3k"));
            tests.Add(new TestMain.TestCase("InitializationTiming no-service row is explicit hold", NoService));
            tests.Add(new TestMain.TestCase("InitializationTiming unrepresented prefix retains live identity", UnrepresentedPrefix));
            tests.Add(new TestMain.TestCase("InitializationTiming ordinary handler cannot masquerade as zero service", OrdinaryHandlerRejected));
            tests.Add(new TestMain.TestCase("InitializationTiming bounded row overflow fails capture", Overflow));
            tests.Add(new TestMain.TestCase("InitializationTiming invalid identity and overlapping phase rejected", InvalidIdentity));
            tests.Add(new TestMain.TestCase("InitializationTiming operation fingerprint matches independent Java vector", FingerprintVector));
            tests.Add(new TestMain.TestCase("InitializationTiming initial-object service requires proven semantic cut", InitialObjectCuts, game: "s3k"));
            tests.Add(new TestMain.TestCase("InitializationTiming actual remaining callbacks validate relocated service", ReviewedRemainingCallbacks, game: "s3k"));
            tests.Add(new TestMain.TestCase("InitializationTiming water skim DMA tail checks both native return addresses", ReviewedSkimDmaTail, game: "s3k"));
            tests.Add(new TestMain.TestCase("InitializationTiming snake block tail checks inactive second player and native callers", SnakeBlockCut, game: "s3k"));
            tests.Add(new TestMain.TestCase("InitializationTiming dry animation tails require the matching script, parent and return", DryAnimationCut, game: "s3k"));
            tests.Add(new TestMain.TestCase("InitializationTiming post-animation PLC cut checks native PC and return", ReviewedPostAnimationPlcCut, game: "s3k"));
            tests.Add(new TestMain.TestCase("InitializationTiming water palette copy requires unchanged VInt publication", WaterPaletteCopyCut, game: "s3k"));
            tests.Add(new TestMain.TestCase("InitializationTiming post-animation AniPLC, palette-clear and GetDemoPtr cuts check return, water and Competition mode", ReviewedPostAnimationDemoPtrCut, game: "s3k"));
            tests.Add(new TestMain.TestCase("InitializationTiming dry Sonic history cut checks the live stack and later Tails routine", ReviewedDrySonicHistoryCut, game: "s3k"));
            tests.Add(new TestMain.TestCase("InitializationTiming dry DashDust cut checks the following lightning shield", ReviewedDryDashDustCut, game: "s3k"));
            tests.Add(new TestMain.TestCase("InitializationTiming inter-callback dry cut checks all three shield initializers", ReviewedDryInterCallbackShieldCut, game: "s3k"));
            tests.Add(new TestMain.TestCase("InitializationTiming dry cut stays before the actual initial clock read", DryCutBeforeInitialClockRead, game: "s3k"));
            tests.Add(new TestMain.TestCase("InitializationTiming clock reader setup requires the same dispatch, read and native returns", ClockReaderSetupCut, game: "s3k"));
            tests.Add(new TestMain.TestCase("InitializationTiming clock reader child allocation keeps a checked suffix", ClockReaderAllocationCut, game: "s3k"));
            tests.Add(new TestMain.TestCase("InitializationTiming admits a cut inside a tail-jumped Sprite_OnScreen_Test or Draw_Sprite", OnScreenTestTailCut, game: "s3k"));
            tests.Add(new TestMain.TestCase("InitializationTiming admits a cut inside Knuckles_Init after its routine advance", KnucklesInitTailCut, game: "s3k"));
            tests.Add(new TestMain.TestCase("InitializationTiming capped phases and provisional tails roll back publication", CappedInitializationRollsBack, game: "s3k"));
            tests.Add(new TestMain.TestCase("InitializationTiming empty SST tail can resume objects without skipping live work", EmptyObjectTail, game: "s3k"));
            tests.Add(new TestMain.TestCase("InitializationTiming verified native hook service and phase ordering", NativeHooks, game: "s3k"));
            tests.Add(new TestMain.TestCase("InitializationTiming titleless display closes before the terrain VInt", TitlelessDisplayClear, game: "s3k"));
            tests.Add(new TestMain.TestCase("InitializationTiming excludes cold bootstrap but rejects represented ordinary interrupts", BootstrapBoundary, game: "s3k"));
        }

        private static void TitlelessDisplayClear()
        {
            string path = Environment.GetEnvironmentVariable("S3K_ROM_PATH");
            if (string.IsNullOrEmpty(path)) throw new TestMain.SkipTestException("S3K_ROM_PATH is not set");
            byte[] rom = File.ReadAllBytes(path);
            foreach (bool titleSelected in new[] { false, true }) {
                var host = new FakeS1Host(null);
                using (var observer = new S3kInitializationTimingObserver(host, rom, phase => Fp)) {
                    var output = new StringWriter();
                    host.FireExecuteCallback(0x6000);
                    observer.FlushFrame(0, output);
                    host.FireExecuteCallback(0x608);
                    host.Ram[0xF62A] = 0x0C;
                    AssertEx.Throws<InvalidOperationException>(
                        () => host.FireExecuteCallback(0x584), "ordinary interrupt");
                    if (titleSelected) host.FireExecuteCallback(0x62CC);
                    host.FireExecuteCallback(0x62FE);
                    host.FireExecuteCallback(0x584);
                    observer.FlushFrame(1, output);
                    using (var captured = new StringReader(output.ToString())) {
                        AssertEx.Equal(true, captured.ReadLine().Contains("hold"));
                        AssertEx.Equal(true, captured.ReadLine().Contains("vint_0"));
                        string release = captured.ReadLine();
                        AssertEx.Equal(true, release.Contains("display_clear"));
                        AssertEx.Equal(true, release.Contains("resume"));
                        AssertEx.Equal<string>(null, captured.ReadLine());
                    }

                    host.FireExecuteCallback(0x6326);
                    host.FireExecuteCallback(0x632C);
                    host.FireExecuteCallback(0x6468);
                    host.FireExecuteCallback(0x647E);
                    host.FireExecuteCallback(0x6484);
                    host.FireExecuteCallback(0x648A);
                    host.FireExecuteCallback(0x64DC);
                    observer.FlushFrame(2, output);
                    observer.VerifyComplete();
                }
            }
        }

        private static void ReadinessScope()
        {
            var output = new StringWriter();
            var writer = new InitializationHardwareTimingWriter(output);
            writer.ObserveCompletion(10, null, false, "post_objects", "kos_module_queue", 0, Fp);
            writer.ObserveCompletion(11, 1, true, "post_objects", "kos_module_queue", 0, Fp);
            AssertEx.Equal("", output.ToString());
            writer.ObserveCompletion(12, 2, false, "post_objects", "kos_module_queue", 7, Fp);
            AssertEx.Equal("{\"event\":\"hardware_work_completed\",\"raw_frame\":12,\"boundary\":\"post_objects\",\"kind\":\"kos_module_queue\",\"ordinal\":7,\"submission_fingerprint\":\"" + Fp + "\",\"load_ordinal\":2}\n", output.ToString());
            AssertEx.Throws<ArgumentOutOfRangeException>(() => writer.ObserveCompletion(-1, 1, false,
                "post_objects", "kos_module_queue", 0, Fp), "identity");
            AssertEx.Throws<ArgumentException>(() => writer.ObserveCompletion(13, 1, false,
                "unknown", "kos_module_queue", 0, Fp), "boundary");
            AssertEx.Throws<ArgumentException>(() => writer.ObserveCompletion(13, 1, false,
                "post_objects", "unknown", 0, Fp), "kind");
        }

        private static void S2ObjectCutPreservesReads()
        {
            var observer = new InitializationTimingEventEngine();
            observer.BeginLoad();
            observer.BeginPhase("initial_objects", Fp);

            // KiS2 ARZ2 restart: Vint_Lag ran before ten RandomNumber
            // calls. A proposed cut after those calls cannot own the service.
            Action tooLate = observer.BeginInitialObjectInterruptCut();
            for (int read = 0; read < 10; read++) observer.ObserveInitialObjectDependencyRead();
            AssertEx.Throws<InvalidOperationException>(tooLate, "clock/RNG");

            Action correct = observer.BeginInitialObjectInterruptCut();
            correct();
            AssertEx.Throws<InvalidOperationException>(correct, "already recorded");
            Action skippedRow = observer.BeginInitialObjectInterruptCut();
            var output = new StringWriter();
            observer.FlushFrame(13, output);
            AssertEx.Throws<InvalidOperationException>(skippedRow, "recording boundary");
            observer.ResumePhase();
            observer.FlushFrame(14, output);
            observer.VerifyComplete();
            AssertEx.Equal(1, output.ToString().Split(new[] { "\"operation\":\"vint_0\"" },
                StringSplitOptions.None).Length - 1);
        }

        private static void S2ObjectCutFingerprint()
        {
            var rom = new byte[64];
            byte[] dispatch = { 0x22, 0x7B, 0, 8, 0x4E, 0x91 };
            Array.Copy(dispatch, 0, rom, 12, dispatch.Length);
            rom[29] = 36;
            AssertEx.Equal(InitializationTimingFingerprint.Compute(rom, "initial_objects", new[] {
                new InitializationTimingFingerprint.RegionSelection(16, 2),
                new InitializationTimingFingerprint.RegionSelection(26, 4)
            }, new[] { 0 }), InitializationTimingFingerprint.ComputeS2ObjectCut(
                rom, 16, 1, InitializationTimingFingerprint.S2ObjectCut.Dispatch));
            AssertEx.Equal(InitializationTimingFingerprint.Compute(rom, "initial_objects", new[] {
                new InitializationTimingFingerprint.RegionSelection(16, 2),
                new InitializationTimingFingerprint.RegionSelection(26, 4)
            }, new[] { 1 }), InitializationTimingFingerprint.ComputeS2ObjectCut(
                rom, 16, 1, InitializationTimingFingerprint.S2ObjectCut.PlayableArtPublication));
            AssertEx.Throws<InvalidDataException>(() => InitializationTimingFingerprint.ComputeS2ObjectCut(
                rom, 16, 2, InitializationTimingFingerprint.S2ObjectCut.Dispatch), "does not address ROM code");
            rom[17] = 0x75;
            AssertEx.Throws<InvalidDataException>(() => InitializationTimingFingerprint.ComputeS2ObjectCut(
                rom, 16, 1, InitializationTimingFingerprint.S2ObjectCut.Dispatch), "unverified");
        }

        private static void ReadinessFinalRow()
        {
            string path = Environment.GetEnvironmentVariable("S3K_ROM_PATH");
            if (string.IsNullOrEmpty(path)) throw new TestMain.SkipTestException("S3K_ROM_PATH is not set");
            bool represented = false;
            var host = new FakeS1Host(null);
            var phases = new StringWriter();
            var output = new StringWriter();
            var readiness = new InitializationHardwareTimingWriter(output);
            using (var observer = new S3kInitializationTimingObserver(host, File.ReadAllBytes(path),
                phase => Fp, () => represented)) {
                host.FireExecuteCallback(0x6000);
                AssertEx.Equal(false, observer.LoadOrdinalForCompletedFrame.HasValue);
                observer.FlushFrame(0, phases);
                represented = true;
                host.FireExecuteCallback(0x6000);
                observer.FlushFrame(1, phases);
                host.FireExecuteCallback(0x62CC);
                AssertEx.Equal(1L, observer.LoadOrdinalForCompletedFrame.Value);
                host.FireExecuteCallback(0x6326); host.FireExecuteCallback(0x632C);
                host.FireExecuteCallback(0x6468); host.FireExecuteCallback(0x647E);
                host.FireExecuteCallback(0x6484); host.FireExecuteCallback(0x648A);
                host.FireExecuteCallback(0x64DC);
                readiness.ObserveCompletion(2, observer.LoadOrdinalForCompletedFrame, false,
                    "pre_main_loop", "kos_decompression_queue", 9, Fp);
                AssertEx.Equal(true, output.ToString().Contains("\"raw_frame\":2"));
                AssertEx.Equal(true, output.ToString().Contains("\"load_ordinal\":1"));
                observer.FlushFrame(2, phases);
                AssertEx.Equal(false, observer.LoadOrdinalForCompletedFrame.HasValue);
                string finalRow = output.ToString();
                readiness.ObserveCompletion(3, observer.LoadOrdinalForCompletedFrame, false,
                    "pre_main_loop", "kos_decompression_queue", 10, Fp);
                AssertEx.Equal(finalRow, output.ToString());
                observer.VerifyComplete();
                host.FireExecuteCallback(0x6000);
                AssertEx.Equal(2L, observer.LoadOrdinalForCompletedFrame.Value);
                host.FireExecuteCallback(0x62CC); host.FireExecuteCallback(0x6326);
                host.FireExecuteCallback(0x632C); host.FireExecuteCallback(0x6468);
                host.FireExecuteCallback(0x647E); host.FireExecuteCallback(0x6484);
                host.FireExecuteCallback(0x648A); host.FireExecuteCallback(0x64DC);
                host.FireExecuteCallback(0x6000);
                AssertEx.Throws<InvalidOperationException>(
                    () => GC.KeepAlive(observer.LoadOrdinalForCompletedFrame), "one readiness row");
                // Phase capture still supports ordered same-row operations;
                // only ambiguous queue attribution is forbidden.
                observer.FlushFrame(3, phases);
                AssertEx.Equal(3L, observer.LoadOrdinalForCompletedFrame.Value);
            }
        }

        private static InitializationTimingEventEngine Started()
        {
            var observer = new InitializationTimingEventEngine();
            observer.BeginLoad();
            observer.BeginPhase("level_setup", Fp);
            return observer;
        }

        private static void SameRowOrder()
        {
            var observer = Started();
            observer.ObserveZeroRoutineInterrupt();
            observer.ObserveZeroRoutineInterrupt();
            observer.ResumePhase();
            observer.BeginPhase("initial_objects", Fp);
            observer.ResumePhase();
            var writer = new StringWriter();
            observer.FlushFrame(42, writer);
            string[] rows = writer.ToString().Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            AssertEx.Equal(4, rows.Length);
            string[] operations = { "vint_0", "vint_0", "resume", "resume" };
            for (int i = 0; i < rows.Length; i++)
            {
                AssertEx.Equal(true, rows[i].Contains("\"sequence\":" + i));
                AssertEx.Equal(true, rows[i].Contains("\"operation\":\"" + operations[i] + "\""));
            }
            AssertEx.Equal(true, rows[2].Contains("\"phase_ordinal\":1"));
            AssertEx.Equal(true, rows[3].Contains("\"phase_ordinal\":2"));
            observer.FlushFrame(43, writer);
            AssertEx.Equal(string.Join("\n", rows) + "\n", writer.ToString());
        }

        private static void NoService()
        {
            var observer = Started();
            var writer = new StringWriter();
            observer.FlushFrame(3, writer);
            AssertEx.Equal("{\"event\":\"load_phase_timing\",\"raw_frame\":3,\"sequence\":0,\"load_ordinal\":1,\"phase_ordinal\":1,\"phase\":\"level_setup\",\"submission_fingerprint\":\"sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"operation\":\"hold\"}\n", writer.ToString());
        }

        private static void UnrepresentedPrefix()
        {
            var observer = Started();
            observer.ObserveZeroRoutineInterrupt();
            observer.DiscardUnrepresentedFrame();
            observer.ResumePhase();
            var writer = new StringWriter();
            observer.FlushFrame(0, writer);
            AssertEx.Equal(false, writer.ToString().Contains("vint_0"));
            AssertEx.Equal(true, writer.ToString().Contains("\"phase_ordinal\":1"));
            observer.BeginLoad();
            observer.BeginPhase("display_clear", Fp);
            writer.GetStringBuilder().Clear();
            observer.FlushFrame(1, writer);
            AssertEx.Equal(true, writer.ToString().Contains("\"load_ordinal\":2"));
            AssertEx.Equal(true, writer.ToString().Contains("\"phase_ordinal\":1"));
        }

        private static void OrdinaryHandlerRejected()
        {
            var observer = Started();
            AssertEx.Throws<InvalidOperationException>(observer.ObserveOrdinaryInterrupt, "ordinary interrupt");
            observer.ResumePhase();
            observer.ObserveOrdinaryInterrupt();
        }

        private static void Overflow()
        {
            var observer = Started();
            for (int i = 0; i < 64; i++) observer.ObserveZeroRoutineInterrupt();
            var writer = new StringWriter();
            AssertEx.Throws<InvalidOperationException>(() => observer.FlushFrame(0, writer), "overflow");
            AssertEx.Equal(string.Empty, writer.ToString());
        }

        private static void InvalidIdentity()
        {
            var observer = new InitializationTimingEventEngine();
            AssertEx.Throws<InvalidOperationException>(() => observer.BeginPhase("display_clear", Fp), "no load");
            observer.BeginLoad();
            AssertEx.Throws<ArgumentException>(() => observer.BeginPhase("other", Fp), "unsupported");
            AssertEx.Throws<ArgumentException>(() => observer.BeginPhase("display_clear", "bad"), "fingerprint");
            observer.BeginPhase("display_clear", Fp);
            AssertEx.Throws<InvalidOperationException>(() => observer.BeginPhase("level_setup", Fp), "overlaps");
            AssertEx.Throws<InvalidOperationException>(observer.BeginLoad, "before");
        }

        private static void FingerprintVector()
        {
            byte[] rom = new byte[16];
            for (int i = 0; i < rom.Length; i++) rom[i] = (byte)i;
            var regions = new[] { new InitializationTimingFingerprint.RegionSelection(2, 3),
                new InitializationTimingFingerprint.RegionSelection(12, 2) };
            AssertEx.Equal("sha256:0af7440ad54b63621f8f2792ec056bc43c6d3dafeee757187a30dbe2bc789b74",
                InitializationTimingFingerprint.Compute(rom, "level_data_decode", regions, new[] { 2, 0 }));
            AssertEx.Equal(false,
                InitializationTimingFingerprint.Compute(rom, "level_data_decode", regions, new[] { 2, 0 })
                    == InitializationTimingFingerprint.Compute(rom, "level_setup", regions, new[] { 2, 0 }));
        }

        private static void InitialObjectCuts()
        {
            string path = Environment.GetEnvironmentVariable("S3K_ROM_PATH");
            if (string.IsNullOrEmpty(path)) throw new TestMain.SkipTestException("S3K_ROM_PATH is not set");
            byte[] rom = File.ReadAllBytes(path);
            var host = new FakeS1Host(null);
            using (var observer = new S3kInitializationTimingObserver(host, rom, phase => Fp)) {
                host.Ram[0xFFE9] = 1;
                AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x6000), "competition initialization");
                host.Ram[0xFFE9] = 0;
                host.FireExecuteCallback(0x6000); host.FireExecuteCallback(0x62CC);
                host.FireExecuteCallback(0x6326); host.FireExecuteCallback(0x632C);
                host.FireExecuteCallback(0x6468);
                host.FireExecuteCallback(0x608); // Real placement/ring work, before object execution.
                host.FireExecuteCallback(0x647E);
                AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x608), "unsupported initial-object");
                AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x60C80), "unmatched initial clock");
                DispatchClockReader(host);
                CompleteClockRead(host);
                SetAllocationFrame(host, 0x1BB0E);
                host.FireExecuteCallback(0x608);
                host.FireExecuteCallback(0x6484); host.FireExecuteCallback(0x608);
                host.FireExecuteCallback(0x648A);
                AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x608), "after animation entry");
                host.FireExecuteCallback(0x64DC);
                host.FireExecuteCallback(0x6000); host.FireExecuteCallback(0x62CC);
                host.FireExecuteCallback(0x6326); host.FireExecuteCallback(0x632C);
                host.FireExecuteCallback(0x6468);
                host.FireExecuteCallback(0x647E);
                AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x608), "unsupported initial-object");
            }
        }

        private static void WriteLong(FakeS1Host host, int address, uint value)
        {
            for (int i = 0; i < 4; i++) host.Ram[(address + i) & 0xFFFF] = (byte)(value >> (24 - 8 * i));
        }

        private static void ReviewedSkimDmaTail()
        {
            string path = Environment.GetEnvironmentVariable("S3K_ROM_PATH");
            if (string.IsNullOrEmpty(path)) throw new TestMain.SkipTestException("S3K_ROM_PATH is not set");
            byte[] rom = File.ReadAllBytes(path);
            foreach (int broken in new[] { -1, 0, 1, 2, 3, 4 }) {
                var host = new FakeS1Host(null);
                using (var observer = new S3kInitializationTimingObserver(host, rom, phase => Fp)) {
                    host.FireExecuteCallback(0x6000); host.FireExecuteCallback(0x62CC);
                    host.FireExecuteCallback(0x6326); host.FireExecuteCallback(0x632C);
                    host.FireExecuteCallback(0x6468); host.FireExecuteCallback(0x647E);
                    host.SetCpuRegister("M68K A7", 0xFFFF8000);
                    WriteLong(host, 0x8000 + 32, 0xFFFFB172);
                    WriteLong(host, 0x8000 + 28, broken == 0 ? 103U : 104U);
                    WriteLong(host, 0x8000 + 62, broken == 1 ? 0x152AU : 0x1526U);
                    WriteLong(host, 0x8000 + 66, broken == 2 ? 0x384ACU : 0x3852EU);
                    WriteLong(host, 0x8000 + 70, broken == 3 ? 0x1AB08U : 0x1AB04U);
                    WriteLong(host, 0xB172, broken == 4 ? 0x383BCU : 0x384B2U);
                    if (broken >= 0) {
                        AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x608), "unsupported initial-object");
                        continue;
                    }
                    host.FireExecuteCallback(0x608);
                    WriteLong(host, 0xB1BC, 0x123456);
                    host.SetCpuRegister("M68K A0", 0xFFFFB1BC);
                    host.SetCpuRegister("M68K A1", 0x123456);
                    AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x1AB02), "unreviewed remaining");
                    WriteLong(host, 0xB1BC, 0x160A6);
                    host.SetCpuRegister("M68K A1", 0x160A6);
                    host.FireExecuteCallback(0x1AB02);
                    WriteLong(host, 0xB206, 0x198BE);
                    host.Ram[0xB248] = 0xB0; // Bubble shield's parent = Player_1.
                    host.SetCpuRegister("M68K A0", 0xFFFFB206);
                    host.SetCpuRegister("M68K A1", 0x198BE);
                    host.Ram[0xB02C] = 12;
                    AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x1AB02), "unreviewed remaining");
                    host.Ram[0xB02C] = 30;
                    host.FireExecuteCallback(0x1AB02);
                    var output = new StringWriter();
                    observer.FlushFrame(0, output);
                    AssertEx.Equal(true, output.ToString().Contains("\"phase\":\"initial_presentation\""));
                    host.FireExecuteCallback(0x6484); host.FireExecuteCallback(0x648A); host.FireExecuteCallback(0x64DC);
                    observer.FlushFrame(1, output);
                    observer.VerifyComplete();
                }
            }
        }

        private enum AnimationCut { Admitted, Wet, Underwater, OtherScript, OtherCaller, OtherSlot,
            OtherPass, OtherParent, MovedParent, LaterFrame, OtherAnimation, OtherPc, Competition,
            MissingShield, Invincible, Blank, ActiveTimer }

        private static void DryAnimationCut()
        {
            string path = Environment.GetEnvironmentVariable("S3K_ROM_PATH");
            if (string.IsNullOrEmpty(path)) throw new TestMain.SkipTestException("S3K_ROM_PATH is not set");
            byte[] rom = File.ReadAllBytes(path);
            foreach (var site in new[] {
                new { Pc = 0x1AC12U, Target = 0x19602U, Script = 0x19A06U, Caller = 0x19672U, Slot = 0xCCE8 },
                new { Pc = 0x1AC2EU, Target = 0x18B3EU, Script = 0x18DCAU, Caller = 0x18CA0U, Slot = 0xCC9E },
                new { Pc = 0x19740U, Target = 0x19732U, Script = 0U, Caller = 0x1AB04U, Slot = 0xCCE8 }
            })
            foreach (AnimationCut cut in Enum.GetValues(typeof(AnimationCut))) {
                bool lightning = site.Pc == 0x19740;
                if (!lightning && cut >= AnimationCut.MissingShield) continue;
                var host = new FakeS1Host(null);
                using (var observer = new S3kInitializationTimingObserver(host, rom, phase => Fp)) {
                    host.FireExecuteCallback(0x6000); host.FireExecuteCallback(0x62CC);
                    host.FireExecuteCallback(0x6326); host.FireExecuteCallback(0x632C);
                    host.FireExecuteCallback(0x6468); host.FireExecuteCallback(0x647E);
                    int slot = site.Slot;
                    host.SetCpuRegister("M68K A7", 0xFFFF8000);
                    WriteLong(host, 0x8000 + 28, slot == 0xCCE8 ? 9U : 10U);
                    WriteLong(host, 0x8000 + 32, 0xFFFF0000 | (uint)slot);
                    WriteLong(host, 0x8000 + 36, cut == AnimationCut.OtherScript ? 0U : site.Script);
                    WriteLong(host, 0x8000 + 40, cut == AnimationCut.MovedParent ? 0xFFFFB04AU : 0xFFFFB000U);
                    WriteLong(host, 0x8000 + 62, cut == AnimationCut.OtherPc ? 0x1AC00U : site.Pc);
                    WriteLong(host, 0x8000 + 66, cut == AnimationCut.OtherCaller ? 0U : site.Caller);
                    if (!lightning) WriteLong(host, 0x8000 + 70, 0x1AB04);
                    WriteLong(host, 0x8000 + (lightning ? 70 : 74), cut == AnimationCut.OtherPass ? 0x648AU : 0x6484U);
                    WriteLong(host, slot, cut == AnimationCut.OtherSlot ? 0U : site.Target);
                    if (lightning) {
                        if (cut != AnimationCut.OtherScript) host.Ram[slot + 0x21] = 1;
                        if (cut != AnimationCut.MissingShield) host.Ram[0xB02B] = 0x21;
                        if (cut == AnimationCut.Invincible) host.Ram[0xB02B] |= 2;
                        if (cut == AnimationCut.Blank) host.Ram[0xB020] = 0x1C;
                        if (cut == AnimationCut.ActiveTimer) host.Ram[slot + 0x24] = 1;
                    }
                    if (cut != AnimationCut.OtherParent) host.Ram[slot + 0x42] = 0xB0;
                    if (cut == AnimationCut.Wet) host.Ram[0xF730] = 1;
                    if (cut == AnimationCut.Underwater) host.Ram[0xB02A] = 0x40;
                    if (cut == AnimationCut.LaterFrame) host.Ram[slot + 0x23] = 1;
                    if (cut == AnimationCut.OtherAnimation) host.Ram[slot + 0x20] = 1;
                    if (cut == AnimationCut.Competition) host.Ram[0xFFE9] = 1;
                    if (cut != AnimationCut.Admitted) {
                        AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x608), "unsupported initial-object");
                        continue;
                    }
                    host.FireExecuteCallback(0x608);
                    var output = new StringWriter();
                    observer.FlushFrame(0, output);
                    AssertEx.Equal(true, output.ToString().Contains("\"phase\":\"initial_presentation\""));
                    host.FireExecuteCallback(0x6484); host.FireExecuteCallback(0x648A); host.FireExecuteCallback(0x64DC);
                    observer.FlushFrame(1, output);
                    observer.VerifyComplete();
                }
            }
        }

        private enum SnakeCut { Admitted, OtherPc, OtherSlot, OtherReturn, OtherParent, OtherPass,
            OtherPlayer, ActivePlayerTwo, WrongCount, DeferredWork }

        private static void SnakeBlockCut()
        {
            string path = Environment.GetEnvironmentVariable("S3K_ROM_PATH");
            if (string.IsNullOrEmpty(path)) throw new TestMain.SkipTestException("S3K_ROM_PATH is not set");
            byte[] rom = File.ReadAllBytes(path);
            foreach (SnakeCut cut in Enum.GetValues(typeof(SnakeCut))) {
                var host = new FakeS1Host(null);
                using (var observer = new S3kInitializationTimingObserver(host, rom, phase => Fp)) {
                    host.FireExecuteCallback(0x6000); host.FireExecuteCallback(0x62CC);
                    host.FireExecuteCallback(0x6326); host.FireExecuteCallback(0x632C);
                    host.FireExecuteCallback(0x6468); host.FireExecuteCallback(0x647E);
                    host.SetCpuRegister("M68K A7", 0xFFFF8000);
                    host.Ram[0xF600] = 0x8C; host.Ram[0xF730] = 1;
                    host.Ram[0xF624] = 0x8A; host.Ram[0xF625] = 0xFF;
                    WriteLong(host, 0x8000 + 32, 0xFFFFB456);
                    WriteLong(host, 0x8000 + 36, cut == SnakeCut.OtherPlayer ? 0xFFFFB04AU : 0xFFFFB000U);
                    WriteLong(host, 0x8000 + 28, cut == SnakeCut.WrongCount ? 95U : 94U);
                    WriteLong(host, 0x8000 + 62, cut == SnakeCut.OtherPc ? 0x1DC62U : 0x1DC66U);
                    WriteLong(host, 0x8000 + 66, cut == SnakeCut.OtherReturn ? 0x25746U : 0x25744U);
                    WriteLong(host, 0x8000 + 70, cut == SnakeCut.OtherParent ? 0x1AB08U : 0x1AB04U);
                    WriteLong(host, 0x8000 + 74, cut == SnakeCut.OtherPass ? 0x648AU : 0x6484U);
                    WriteLong(host, 0xB456, cut == SnakeCut.OtherSlot ? 0x256BEU : 0x25724U);
                    if (cut == SnakeCut.ActivePlayerTwo) host.Ram[0xB04E] = 0x80;
                    if (cut == SnakeCut.DeferredWork) host.Ram[0xF64F] = 1;
                    if (cut != SnakeCut.Admitted) {
                        AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x608), "unsupported initial-object");
                        continue;
                    }
                    host.FireExecuteCallback(0x608);
                    WriteLong(host, 0xB4A0, 0x123456);
                    host.SetCpuRegister("M68K A0", 0xFFFFB4A0);
                    host.SetCpuRegister("M68K A1", 0x123456);
                    AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x1AB02), "unreviewed remaining");
                    WriteLong(host, 0xB4A0, 0x256BE);
                    host.SetCpuRegister("M68K A1", 0x256BE);
                    host.FireExecuteCallback(0x1AB02);
                    var output = new StringWriter();
                    observer.FlushFrame(0, output);
                    AssertEx.Equal(true, output.ToString().Contains("\"phase\":\"initial_presentation\""));
                    host.FireExecuteCallback(0x6484); host.FireExecuteCallback(0x648A); host.FireExecuteCallback(0x64DC);
                    observer.FlushFrame(1, output);
                    observer.VerifyComplete();
                }
            }
        }

        private static void ReviewedPostAnimationPlcCut()
        {
            string path = Environment.GetEnvironmentVariable("S3K_ROM_PATH");
            if (string.IsNullOrEmpty(path)) throw new TestMain.SkipTestException("S3K_ROM_PATH is not set");
            byte[] rom = File.ReadAllBytes(path);
            foreach (int broken in new[] { -1, 0, 1, 2 }) {
                var host = new FakeS1Host(null);
                using (var observer = new S3kInitializationTimingObserver(host, rom, phase => Fp)) {
                    host.FireExecuteCallback(0x6000); host.FireExecuteCallback(0x62CC);
                    host.FireExecuteCallback(0x6326); host.FireExecuteCallback(0x632C);
                    host.FireExecuteCallback(0x6468); host.FireExecuteCallback(0x647E);
                    host.FireExecuteCallback(0x6484); host.FireExecuteCallback(0x648A);
                    var output = new StringWriter();
                    observer.FlushFrame(0, output);
                    host.SetCpuRegister("M68K A7", 0xFFFF8000);
                    // -1: dry free-slot branch; 2: the Knuckles run's wet HCZ
                    // shape at Load_PLC_Raw's entry (BK2 row 222778). Negative
                    // controls: 0 is past Load_PLC_Raw, 1 returns elsewhere.
                    WriteLong(host, 0x8000 + 62, broken == 0 ? 0x1746U : broken == 2 ? 0x172CU : 0x1736U);
                    WriteLong(host, 0x8000 + 66, broken == 1 ? 0x64CEU : 0x64DCU);
                    host.Ram[0xF730] = broken == 2 ? (byte)1 : (byte)0;
                    if (broken == 0 || broken == 1) {
                        AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x608), "after animation entry");
                        continue;
                    }
                    host.FireExecuteCallback(0x608);
                    host.FireExecuteCallback(0x64DC);
                    observer.FlushFrame(1, output);
                    observer.VerifyComplete();
                    string[] lines = output.ToString().TrimEnd().Split('\n');
                    AssertEx.Equal(true, lines[lines.Length - 3].Contains("\"operation\":\"hold\""));
                    AssertEx.Equal(true, lines[lines.Length - 2].Contains("\"phase\":\"initial_presentation\""));
                    AssertEx.Equal(true, lines[lines.Length - 2].Contains("\"operation\":\"vint_0\""));
                    AssertEx.Equal(true, lines[lines.Length - 1].Contains("\"operation\":\"resume\""));
                }
            }
        }

        /// <summary>Cuts inside GetDemoPtr (sonic3k.asm:9489-9499) or the dry
        /// Water_palette_line_2 clear before it (7890-7893) after animation
        /// entry. Native shapes from the Knuckles run: BK2 row 243670 (IRQ PC
        /// $75D8, return $64BA), 260351 (PC $64A6) and 302819 (PC $28718 in
        /// AnimateTiles_DoAniPLC, return $6490), all dry. Competition mode,
        /// another return or a wet clear or AniPLC cut must reject.</summary>
        private static void ReviewedPostAnimationDemoPtrCut()
        {
            string path = Environment.GetEnvironmentVariable("S3K_ROM_PATH");
            if (string.IsNullOrEmpty(path)) throw new TestMain.SkipTestException("S3K_ROM_PATH is not set");
            byte[] rom = File.ReadAllBytes(path);
            // -1: GetDemoPtr; -2: the Water_palette_line_2 clear (BK2 row
            // 260351, IRQ PC $64A6, dry). Negative controls: 0 another return,
            // 1 Competition mode, 2 a wet palette-clear cut.
            // -4: Add_To_DMA_Queue under DoAniPLC (BK2 row 330490, IRQ PC $155C,
            // return $28734, then $6490, dry); 4 another outer return, 5 wet.
            foreach (int broken in new[] { -1, -2, -3, -4, 0, 1, 2, 3, 4, 5 }) {
                var host = new FakeS1Host(null);
                using (var observer = new S3kInitializationTimingObserver(host, rom, phase => Fp)) {
                    host.FireExecuteCallback(0x6000); host.FireExecuteCallback(0x62CC);
                    host.FireExecuteCallback(0x6326); host.FireExecuteCallback(0x632C);
                    host.FireExecuteCallback(0x6468); host.FireExecuteCallback(0x647E);
                    host.FireExecuteCallback(0x6484); host.FireExecuteCallback(0x648A);
                    var output = new StringWriter();
                    observer.FlushFrame(0, output);
                    host.SetCpuRegister("M68K A7", 0xFFFF8000);
                    // -3: AnimateTiles_DoAniPLC (BK2 row 302819, IRQ PC $28718,
                    // return $6490, dry); 3: the same cut wet.
                    bool aniPlc = broken == -3 || broken == 3;
                    bool dmaQueue = broken == -4 || broken == 4 || broken == 5;
                    WriteLong(host, 0x8000 + 62, dmaQueue ? 0x155CU : aniPlc ? 0x28718U : broken == -2 || broken == 2 ? 0x64A6U : 0x75D8U);
                    WriteLong(host, 0x8000 + 66, dmaQueue ? 0x28734U : broken == 0 ? 0x64DCU : aniPlc ? 0x6490U : broken == -2 || broken == 2 ? 0x4C4U : 0x64BAU);
                    if (broken == 1) host.Ram[0xFFE9] = 1;
                    if (dmaQueue) WriteLong(host, 0x8000 + 70, broken == 4 ? 0x64BAU : 0x6490U);
                    if (broken == 2 || broken == 3 || broken == 5) host.Ram[0xF730] = 1;
                    if (broken >= 0) {
                        AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x608), "after animation entry");
                        continue;
                    }
                    host.FireExecuteCallback(0x608);
                    host.FireExecuteCallback(0x64DC);
                    observer.FlushFrame(1, output);
                    observer.VerifyComplete();
                    string[] lines = output.ToString().TrimEnd().Split('\n');
                    AssertEx.Equal(true, lines[lines.Length - 2].Contains("\"phase\":\"initial_presentation\""));
                    AssertEx.Equal(true, lines[lines.Length - 2].Contains("\"operation\":\"vint_0\""));
                    AssertEx.Equal(true, lines[lines.Length - 1].Contains("\"operation\":\"resume\""));
                }
            }
        }

        private enum WaterCopy { Normal, NotWetAtEntry, FullyUnderwater, Deferred, ChangedLine,
            ChangedPalette, WrongCaller, WrongLoad, WrongCursor, WrongCount, OtherMode, OtherPc, Competition }

        private static void WaterPaletteCopyCut()
        {
            string path = Environment.GetEnvironmentVariable("S3K_ROM_PATH");
            if (string.IsNullOrEmpty(path)) throw new TestMain.SkipTestException("S3K_ROM_PATH is not set");
            byte[] rom = File.ReadAllBytes(path);
            foreach (WaterCopy cut in Enum.GetValues(typeof(WaterCopy))) {
                var host = new FakeS1Host(null);
                using (var observer = new S3kInitializationTimingObserver(host, rom, phase => Fp)) {
                    host.FireExecuteCallback(0x6000); host.FireExecuteCallback(0x62CC);
                    host.FireExecuteCallback(0x6326); host.FireExecuteCallback(0x632C);
                    host.FireExecuteCallback(0x6468); host.FireExecuteCallback(0x647E);
                    host.Ram[0xF600] = 0x8C;
                    host.Ram[0xF624] = 0x8A; host.Ram[0xF625] = 0xFF;
                    if (cut != WaterCopy.NotWetAtEntry) host.Ram[0xF730] = 1;
                    host.FireExecuteCallback(0x6484); host.FireExecuteCallback(0x648A);
                    var output = new StringWriter();
                    observer.FlushFrame(0, output);
                    host.SetCpuRegister("M68K A7", 0xFFFF8000);
                    WriteLong(host, 0x8000 + 62, cut == WaterCopy.OtherPc ? 0x3E0AU : 0x3E08U);
                    WriteLong(host, 0x8000 + 66, cut == WaterCopy.WrongCaller ? 0x7A0CU : 0x7A06U);
                    WriteLong(host, 0x8000 + 70, cut == WaterCopy.WrongLoad ? 0x6490U : 0x649AU);
                    WriteLong(host, 0x8000 + 44, cut == WaterCopy.WrongCursor ? 0xFFFFFCE4U : 0xFFFFF0E4U);
                    WriteLong(host, 0x8000 + 28, cut == WaterCopy.WrongCount ? 6U : 7U);
                    host.Ram[0xF730] = 1;
                    host.Ram[0xF0E0] = 0xE;
                    if (cut == WaterCopy.ChangedPalette) host.Ram[0xFC7F] ^= 2;
                    if (cut == WaterCopy.ChangedLine) host.Ram[0xF625] = 0xA0;
                    if (cut == WaterCopy.FullyUnderwater) host.Ram[0xF64E] = 1;
                    if (cut == WaterCopy.Deferred) host.Ram[0xF64F] = 1;
                    if (cut == WaterCopy.OtherMode) host.Ram[0xF600] = 0;
                    if (cut == WaterCopy.Competition) host.Ram[0xFFE9] = 1;
                    if (cut != WaterCopy.Normal) {
                        AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x608), "after animation entry");
                        continue;
                    }
                    host.FireExecuteCallback(0x608); host.FireExecuteCallback(0x64DC);
                    observer.FlushFrame(1, output);
                    observer.VerifyComplete();
                    string[] lines = output.ToString().TrimEnd().Split('\n');
                    AssertEx.Equal(true, lines[lines.Length - 2].Contains("\"phase\":\"initial_presentation\""));
                    AssertEx.Equal(true, lines[lines.Length - 2].Contains("\"operation\":\"vint_0\""));
                }
            }
        }

        private static void ReviewedDrySonicHistoryCut()
        {
            string path = Environment.GetEnvironmentVariable("S3K_ROM_PATH");
            if (string.IsNullOrEmpty(path)) throw new TestMain.SkipTestException("S3K_ROM_PATH is not set");
            byte[] rom = File.ReadAllBytes(path);
            foreach (int broken in new[] { -1, 0, 1, 2, 3, 4, 5 }) {
                var host = new FakeS1Host(null);
                using (var observer = new S3kInitializationTimingObserver(host, rom, phase => Fp)) {
                    host.FireExecuteCallback(0x6000); host.FireExecuteCallback(0x62CC);
                    host.FireExecuteCallback(0x6326); host.FireExecuteCallback(0x632C);
                    host.FireExecuteCallback(0x6468); host.FireExecuteCallback(0x647E);
                    host.SetCpuRegister("M68K A7", 0xFFFF8000);
                    WriteLong(host, 0x8000 + 28, broken == 0 ? 108U : 109U);
                    WriteLong(host, 0x8000 + 32, 0xFFFFB000);
                    WriteLong(host, 0x8000 + 62, 0x10DF4);
                    WriteLong(host, 0x8000 + 66, broken == 1 ? 0x10BB0U : 0x10BACU);
                    WriteLong(host, 0x8000 + 70, broken == 2 ? 0x1AB08U : 0x1AB04U);
                    WriteLong(host, 0xB000, broken == 3 ? 0x1365CU : 0x10A94U);
                    host.Ram[0xB005] = broken == 4 ? (byte)0 : (byte)2;
                    host.Ram[0xF730] = broken == 5 ? (byte)1 : (byte)0;
                    if (broken >= 0) {
                        AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x608), "unsupported initial-object");
                        continue;
                    }
                    host.FireExecuteCallback(0x608);
                    WriteLong(host, 0xB04A, 0x1365C);
                    host.SetCpuRegister("M68K A0", 0xFFFFB04A);
                    host.SetCpuRegister("M68K A1", 0x1365C);
                    host.Ram[0xB04F] = 2;
                    AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x1AB02), "unreviewed remaining");
                    host.Ram[0xB04F] = 0;
                    host.FireExecuteCallback(0x1AB02);
                    WriteLong(host, 0xB128, 0x3DA00);
                    host.SetCpuRegister("M68K A0", 0xFFFFB128);
                    host.SetCpuRegister("M68K A1", 0x3DA00);
                    host.FireExecuteCallback(0x1AB02);
                    host.FireExecuteCallback(0x6484); host.FireExecuteCallback(0x648A); host.FireExecuteCallback(0x64DC);
                    var output = new StringWriter();
                    observer.FlushFrame(0, output);
                    observer.VerifyComplete();
                    AssertEx.Equal(true, output.ToString().Contains("\"phase\":\"initial_presentation\""));
                }
            }
        }

        private static void ReviewedDryDashDustCut()
        {
            string path = Environment.GetEnvironmentVariable("S3K_ROM_PATH");
            if (string.IsNullOrEmpty(path)) throw new TestMain.SkipTestException("S3K_ROM_PATH is not set");
            byte[] rom = File.ReadAllBytes(path);
            var host = new FakeS1Host(null);
            using (var observer = new S3kInitializationTimingObserver(host, rom, phase => Fp)) {
                host.FireExecuteCallback(0x6000); host.FireExecuteCallback(0x62CC);
                host.FireExecuteCallback(0x6326); host.FireExecuteCallback(0x632C);
                host.FireExecuteCallback(0x6468); host.FireExecuteCallback(0x647E);
                host.SetCpuRegister("M68K A7", 0xFFFF8000);
                WriteLong(host, 0x8000 + 28, 10);
                WriteLong(host, 0x8000 + 32, 0xFFFFCC9E);
                WriteLong(host, 0x8000 + 62, 0x18B54);
                WriteLong(host, 0x8000 + 66, 0x1AB04);
                WriteLong(host, 0xCC9E, 0x18B3E);
                WriteLong(host, 0x8000 + 70, 0x648A);
                AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x608), "unsupported initial-object");
                WriteLong(host, 0x8000 + 70, 0x6484);
                host.FireExecuteCallback(0x608);
                WriteLong(host, 0xCCE8, 0x196C2);
                host.Ram[0xCCE8 + 0x42] = 0xB0;
                host.SetCpuRegister("M68K A0", 0xFFFFCCE8);
                host.SetCpuRegister("M68K A1", 0x196C2);
                host.Ram[0xB02A] = 0x40;
                AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x1AB02), "unreviewed remaining");
                host.Ram[0xB02A] = 0;
                host.FireExecuteCallback(0x1AB02);
                host.FireExecuteCallback(0x6484); host.FireExecuteCallback(0x648A); host.FireExecuteCallback(0x64DC);
                var output = new StringWriter();
                observer.FlushFrame(0, output);
                observer.VerifyComplete();
                AssertEx.Equal(true, output.ToString().Contains("\"phase\":\"initial_presentation\""));
            }
        }

        private static void DispatchClockReader(FakeS1Host host)
        {
            WriteLong(host, 0xB65C, 0x60C56);
            host.SetCpuRegister("M68K A0", 0xFFFFB65C);
            host.SetCpuRegister("M68K A1", 0x60C56);
            host.FireExecuteCallback(0x1AB02);
        }

        private static void CompleteClockRead(FakeS1Host host)
        {
            host.SetCpuRegister("M68K A7", 0xFFFF8046);
            WriteLong(host, 0x8046, 0x1AB04);
            WriteLong(host, 0x804A, 0x6484);
            WriteLong(host, 0xB65C, 0x60CB8);
            host.FireExecuteCallback(0x60C7A);
            host.FireExecuteCallback(0x60C80);
        }

        private static void SetAllocationFrame(FakeS1Host host, uint pc)
        {
            host.SetCpuRegister("M68K A7", 0xFFFF8000);
            WriteLong(host, 0x8000 + 28, 87);
            WriteLong(host, 0x8000 + 32, 0xFFFFB65C);
            WriteLong(host, 0x8000 + 40, pc == 0x840A6 ? 0x6141EU : 0x613FA);
            WriteLong(host, 0x8000 + 62, pc);
            int caller = 0x8000 + 66;
            if (pc < 0x84060) {
                WriteLong(host, caller, 0x8406A);
                caller += 4;
            }
            WriteLong(host, caller, 0x60CB8);
            WriteLong(host, caller + 4, 0x1AB04);
            WriteLong(host, caller + 8, 0x6484);
        }

        private enum AllocationCut { Accepted, Wet, Competition, Operand, WrongCount, WrongSlot, WrongParent,
            WrongGrandparent, WrongPass, OtherChildTable, LaterDispatch, UnknownChild, RandomChild }

        private static void ClockReaderAllocationCut()
        {
            string path = Environment.GetEnvironmentVariable("S3K_ROM_PATH");
            if (string.IsNullOrEmpty(path)) throw new TestMain.SkipTestException("S3K_ROM_PATH is not set");
            byte[] rom = File.ReadAllBytes(path);
            foreach (AllocationCut cut in Enum.GetValues(typeof(AllocationCut))) {
                foreach (uint pc in new uint[] { 0x1BB0A, 0x1BB0E, 0x1BB10, 0x8406C, 0x840A6 }) {
                    if (cut != AllocationCut.Accepted && pc != 0x1BB0E) continue;
                    var host = new FakeS1Host(null);
                    using (var observer = new S3kInitializationTimingObserver(host, rom, phase => Fp)) {
                        host.FireExecuteCallback(0x6000); host.FireExecuteCallback(0x62CC);
                        host.FireExecuteCallback(0x6326); host.FireExecuteCallback(0x632C);
                        host.FireExecuteCallback(0x6468); host.FireExecuteCallback(0x647E);
                        DispatchClockReader(host);
                        CompleteClockRead(host);
                        var output = new StringWriter();
                        observer.FlushFrame(0, output);
                        SetAllocationFrame(host, pc);
                        switch (cut) {
                            case AllocationCut.Wet: host.Ram[0xF730] = 1; break;
                            case AllocationCut.Competition: host.Ram[0xFFE9] = 1; break;
                            case AllocationCut.Operand: WriteLong(host, 0x8000 + 62, 0x1BB0C); break;
                            case AllocationCut.WrongCount: WriteLong(host, 0x8000 + 28, 86); break;
                            case AllocationCut.WrongSlot:
                                WriteLong(host, 0x8000 + 28, 86);
                                WriteLong(host, 0x8000 + 32, 0xFFFFB6A6);
                                WriteLong(host, 0xB6A6, 0x60CB8);
                                break;
                            case AllocationCut.WrongParent: WriteLong(host, 0x8000 + 66, 0x8406C); break;
                            case AllocationCut.WrongGrandparent: WriteLong(host, 0x8000 + 70, 0x60CB6); break;
                            case AllocationCut.WrongPass: WriteLong(host, 0x8000 + 78, 0x6490); break;
                            case AllocationCut.OtherChildTable: WriteLong(host, 0x8000 + 40, 0x61426); break;
                            case AllocationCut.LaterDispatch:
                                WriteLong(host, 0xB6A6, 0x123456);
                                host.SetCpuRegister("M68K A0", 0xFFFFB6A6);
                                host.SetCpuRegister("M68K A1", 0x123456);
                                host.FireExecuteCallback(0x1AB02);
                                break;
                        }
                        if (cut != AllocationCut.Accepted && cut != AllocationCut.UnknownChild && cut != AllocationCut.RandomChild) {
                            AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x608), "unsupported initial-object");
                            continue;
                        }
                        host.FireExecuteCallback(0x608);
                        uint target = cut == AllocationCut.UnknownChild ? 0x123456U
                            : cut == AllocationCut.RandomChild ? 0x60EBAU : 0x60D58;
                        WriteLong(host, 0xB6A6, target);
                        host.SetCpuRegister("M68K A0", 0xFFFFB6A6);
                        host.SetCpuRegister("M68K A1", target);
                        if (cut != AllocationCut.Accepted) {
                            AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x1AB02), "unreviewed remaining");
                            continue;
                        }
                        host.FireExecuteCallback(0x1AB02);
                        host.FireExecuteCallback(0x6484); host.FireExecuteCallback(0x648A); host.FireExecuteCallback(0x64DC);
                        observer.FlushFrame(1, output);
                        observer.VerifyComplete();
                        var objects = output.ToString().Split('\n').Where(s => s.Contains("\"phase\":\"initial_objects\"")).ToArray();
                        AssertEx.Equal(4, objects.Length);
                        AssertEx.Equal(true, objects[0].Contains("\"operation\":\"resume\""));
                        AssertEx.Equal(true, objects[1].Contains("\"operation\":\"hold\""));
                        AssertEx.Equal(true, objects[2].Contains("\"operation\":\"vint_0\""));
                        AssertEx.Equal(true, objects[3].Contains("\"operation\":\"resume\""));
                    }
                }
            }
        }

        private enum SetupCut { Admitted, Wet, OtherCaller, OtherParent, OtherPass, OtherSlot, OtherRoutine,
            OtherCount, OperandPc, MissingRead, ChangedReader, MissingPostRead }

        private static void ClockReaderSetupCut()
        {
            string path = Environment.GetEnvironmentVariable("S3K_ROM_PATH");
            if (string.IsNullOrEmpty(path)) throw new TestMain.SkipTestException("S3K_ROM_PATH is not set");
            byte[] rom = File.ReadAllBytes(path);
            foreach (SetupCut cut in Enum.GetValues(typeof(SetupCut))) {
                var host = new FakeS1Host(null);
                using (var observer = new S3kInitializationTimingObserver(host, rom, phase => Fp)) {
                    host.FireExecuteCallback(0x6000); host.FireExecuteCallback(0x62CC);
                    host.FireExecuteCallback(0x6326); host.FireExecuteCallback(0x632C);
                    host.FireExecuteCallback(0x6468); host.FireExecuteCallback(0x647E);
                    DispatchClockReader(host);
                    var output = new StringWriter();
                    observer.FlushFrame(0, output);
                    var dispatch = output.ToString().Split('\n').Single(s => s.Contains("\"phase\":\"initial_objects\""));
                    AssertEx.Equal(true, dispatch.Contains("\"operation\":\"hold\""));
                    host.SetCpuRegister("M68K A7", 0xFFFF8000);
                    if (cut == SetupCut.Wet) host.Ram[0xF730] = 1;
                    if (cut == SetupCut.OtherRoutine) WriteLong(host, 0xB65C, 0x60F2E);
                    if (cut == SetupCut.OtherSlot) WriteLong(host, 0xB6A6, 0x60C56);
                    WriteLong(host, 0x8000 + 28, cut == SetupCut.OtherCount || cut == SetupCut.OtherSlot ? 86U : 87);
                    WriteLong(host, 0x8000 + 32, cut == SetupCut.OtherSlot ? 0xFFFFB6A6 : 0xFFFFB65C);
                    WriteLong(host, 0x8000 + 62, cut == SetupCut.OperandPc ? 0x8404EU : 0x8404C);
                    WriteLong(host, 0x8000 + 66, cut == SetupCut.OtherCaller ? 0x60F38U : 0x60C60);
                    WriteLong(host, 0x8000 + 70, cut == SetupCut.OtherParent ? 0x1AB08U : 0x1AB04);
                    WriteLong(host, 0x8000 + 74, cut == SetupCut.OtherPass ? 0x648AU : 0x6484);
                    if (cut != SetupCut.Admitted && cut != SetupCut.MissingRead
                        && cut != SetupCut.ChangedReader && cut != SetupCut.MissingPostRead) {
                        AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x608), "unsupported initial-object");
                        continue;
                    }
                    host.FireExecuteCallback(0x608);
                    if (cut == SetupCut.MissingRead) {
                        AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x1AB04), "incomplete initial clock");
                        continue;
                    }
                    if (cut == SetupCut.ChangedReader) {
                        host.SetCpuRegister("M68K A0", 0xFFFFB6A6);
                        WriteLong(host, 0xB6A6, 0x60CB8);
                        AssertEx.Throws<InvalidOperationException>(() => CompleteClockRead(host), "unmatched initial clock");
                        continue;
                    }
                    if (cut == SetupCut.MissingPostRead) {
                        host.SetCpuRegister("M68K A7", 0xFFFF8046);
                        WriteLong(host, 0xB65C, 0x60CB8);
                        host.FireExecuteCallback(0x60C7A);
                        AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x6484), "incomplete initial clock");
                        continue;
                    }
                    CompleteClockRead(host);
                    host.FireExecuteCallback(0x6484); host.FireExecuteCallback(0x648A); host.FireExecuteCallback(0x64DC);
                    observer.FlushFrame(1, output);
                    observer.VerifyComplete();
                    var objects = output.ToString().Split('\n').Where(s => s.Contains("\"phase\":\"initial_objects\"")).ToArray();
                    AssertEx.Equal(4, objects.Length);
                    AssertEx.Equal(true, objects[1].Contains("\"operation\":\"vint_0\""));
                    AssertEx.Equal(true, objects[2].Contains("\"operation\":\"resume\""));
                    AssertEx.Equal(true, objects[3].Contains("\"operation\":\"resume\""));
                }
            }
        }

        private enum ClockReadCase { Admitted, AdmittedInAttributes, AttributesOtherCaller, UnreviewedIntermediate, RngBeforeReader, WetCut, ReaderNeverDispatched, NoCut }

        /// <summary>A dry zero-routine cut inside Obj_GumballTriangleBumper's
        /// init precedes Obj_GumballMachine's V_int_run_count -> RNG_seed copy
        /// (sonic3k.asm:127458-127466,127693-127730), either between its LEA and
        /// JSR or inside the SetUp_ObjAttributes it calls (176992-177009). The
        /// service stays in the current initial_objects operation, which ends at
        /// the clock read. SetUp_ObjAttributes from an unproven caller rejects.</summary>
        private static void DryCutBeforeInitialClockRead()
        {
            string path = Environment.GetEnvironmentVariable("S3K_ROM_PATH");
            if (string.IsNullOrEmpty(path)) throw new TestMain.SkipTestException("S3K_ROM_PATH is not set");
            byte[] rom = File.ReadAllBytes(path);
            foreach (ClockReadCase testCase in Enum.GetValues(typeof(ClockReadCase))) {
                var host = new FakeS1Host(null);
                using (var observer = new S3kInitializationTimingObserver(host, rom, phase => Fp)) {
                    host.FireExecuteCallback(0x6000); host.FireExecuteCallback(0x62CC);
                    host.FireExecuteCallback(0x6326); host.FireExecuteCallback(0x632C);
                    host.FireExecuteCallback(0x6468); host.FireExecuteCallback(0x647E);
                    WriteLong(host, 0xB4EA, 0x60F2E);
                    WriteLong(host, 0xB534, testCase == ClockReadCase.UnreviewedIntermediate ? 0x123456U
                        : testCase == ClockReadCase.RngBeforeReader ? 0x3DA00U : 0x60F2E);
                    WriteLong(host, 0xB65C, 0x60C56);
                    host.SetCpuRegister("M68K A7", 0xFFFF8000);
                    WriteLong(host, 0x8000 + 28, 92);
                    WriteLong(host, 0x8000 + 32, 0xFFFFB4EA);
                    bool inAttributes = testCase == ClockReadCase.AdmittedInAttributes
                        || testCase == ClockReadCase.AttributesOtherCaller;
                    if (inAttributes) {
                        // Knuckles run BK2 row 315494: IRQ PC $84050 inside
                        // SetUp_ObjAttributes, return $60F38, parent $1AB04.
                        WriteLong(host, 0x8000 + 62, 0x84050);
                        WriteLong(host, 0x8000 + 66, testCase == ClockReadCase.AttributesOtherCaller ? 0x60C60U : 0x60F38);
                        WriteLong(host, 0x8000 + 70, 0x1AB04);
                        WriteLong(host, 0x8000 + 74, 0x6484);
                    } else {
                        WriteLong(host, 0x8000 + 62, 0x60F32);
                        WriteLong(host, 0x8000 + 66, 0x1AB04);
                        WriteLong(host, 0x8000 + 70, 0x6484);
                    }
                    if (testCase == ClockReadCase.AttributesOtherCaller) {
                        AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x608), "unsupported initial-object");
                        continue;
                    }
                    if (testCase == ClockReadCase.WetCut) {
                        host.Ram[0xF730] = 1;
                        AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x608), "unsupported initial-object");
                        continue;
                    }
                    if (testCase != ClockReadCase.NoCut) host.FireExecuteCallback(0x608);
                    if (testCase == ClockReadCase.ReaderNeverDispatched) {
                        AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x6484), "never dispatched");
                        continue;
                    }
                    host.SetCpuRegister("M68K A0", 0xFFFFB534);
                    host.SetCpuRegister("M68K A1", RamLongOf(host, 0xB534));
                    if (testCase == ClockReadCase.UnreviewedIntermediate || testCase == ClockReadCase.RngBeforeReader) {
                        AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x1AB02), "unreviewed remaining");
                        continue;
                    }
                    host.FireExecuteCallback(0x1AB02);
                    DispatchClockReader(host);
                    CompleteClockRead(host);
                    host.FireExecuteCallback(0x6484); host.FireExecuteCallback(0x648A); host.FireExecuteCallback(0x64DC);
                    var output = new StringWriter();
                    observer.FlushFrame(0, output);
                    observer.VerifyComplete();
                    var operations = new List<string>();
                    foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(output.ToString(),
                            "\"phase\":\"(initial_[a-z]+)\"[^}]*\"operation\":\"([a-z_0-9]+)\""))
                        operations.Add(match.Groups[1].Value + ":" + match.Groups[2].Value);
                    string actual = string.Join(",", operations);
                    string expected = testCase == ClockReadCase.NoCut
                        ? "initial_placement:resume,initial_objects:resume,initial_objects:resume,initial_presentation:resume"
                        : "initial_placement:resume,initial_objects:vint_0,initial_objects:resume,initial_objects:resume,initial_presentation:resume";
                    AssertEx.Equal(expected, actual);
                }
            }
        }

        private enum OnScreenCase { Admitted, AdmittedWet, AdmittedDrawSprite, JsrCaller, OtherParent, WetBeforeClockReader }

        /// <summary>A dry zero-routine cut inside Sprite_OnScreen_Test
        /// (sonic3k.asm:37302-37319) that an object callback tail-jumped to.
        /// The suffix reads neither clock nor RNG, so the service commutes to
        /// the presentation boundary, dry or wet (HCZ2 is wet). A JSR caller
        /// or another parent must still reject. Native shape from the Knuckles
        /// run's HCZ2 load: BK2 row 82105, IRQ PC $1B58C, slot $B1BC, D7 103,
        /// return $1AB04, parent $6484, Water_flag set.</summary>
        private static void OnScreenTestTailCut()
        {
            string path = Environment.GetEnvironmentVariable("S3K_ROM_PATH");
            if (string.IsNullOrEmpty(path)) throw new TestMain.SkipTestException("S3K_ROM_PATH is not set");
            byte[] rom = File.ReadAllBytes(path);
            foreach (OnScreenCase testCase in Enum.GetValues(typeof(OnScreenCase))) {
                var host = new FakeS1Host(null);
                using (var observer = new S3kInitializationTimingObserver(host, rom, phase => Fp)) {
                    host.FireExecuteCallback(0x6000); host.FireExecuteCallback(0x62CC);
                    host.FireExecuteCallback(0x6326); host.FireExecuteCallback(0x632C);
                    host.FireExecuteCallback(0x6468); host.FireExecuteCallback(0x647E);
                    host.SetCpuRegister("M68K A7", 0xFFFF8000);
                    WriteLong(host, 0x8000 + 28, 103);
                    WriteLong(host, 0x8000 + 32, 0xFFFFB1BC);
                    // Draw_Sprite shape: Knuckles run BK2 row 222028, IRQ PC $1ABCA,
                    // slot $B4A0, D7 93, tail-jumped from its callback.
                    WriteLong(host, 0x8000 + 62, testCase == OnScreenCase.AdmittedDrawSprite ? 0x1ABCAU : 0x1B58C);
                    WriteLong(host, 0x8000 + 66, testCase == OnScreenCase.JsrCaller ? 0x123456U : 0x1AB04);
                    WriteLong(host, 0x8000 + 70, testCase == OnScreenCase.OtherParent ? 0x7000U : 0x6484);
                    if (testCase == OnScreenCase.AdmittedWet) host.Ram[0xF730] = 1;
                    if (testCase == OnScreenCase.JsrCaller || testCase == OnScreenCase.OtherParent) {
                        AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x608), "unsupported initial-object");
                        continue;
                    }
                    if (testCase == OnScreenCase.WetBeforeClockReader) {
                        // A wet cut cannot take the pre-read split, so commuting
                        // it past a later clock reader must reject.
                        host.Ram[0xF730] = 1;
                        WriteLong(host, 0xB65C, 0x60C56);
                        host.FireExecuteCallback(0x608);
                        host.SetCpuRegister("M68K A0", 0xFFFFB65C);
                        host.SetCpuRegister("M68K A1", 0x60C56);
                        AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x1AB02), "unreviewed remaining");
                        continue;
                    }
                    host.FireExecuteCallback(0x608);
                    host.FireExecuteCallback(0x6484); host.FireExecuteCallback(0x648A); host.FireExecuteCallback(0x64DC);
                    var output = new StringWriter();
                    observer.FlushFrame(0, output);
                    observer.VerifyComplete();
                    var operations = new List<string>();
                    foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(output.ToString(),
                            "\"phase\":\"(initial_[a-z]+)\"[^}]*\"operation\":\"([a-z_0-9]+)\""))
                        operations.Add(match.Groups[1].Value + ":" + match.Groups[2].Value);
                    AssertEx.Equal("initial_placement:resume,initial_objects:resume,initial_presentation:vint_0,initial_presentation:resume",
                        string.Join(",", operations));
                }
            }
        }

        private enum KnucklesInitCase { Admitted, AdmittedWet, RoutineNotAdvanced, OtherPlayerRoutine, InsidePositionReset }

        /// <summary>A cut inside Knuckles_Init after its routine advance
        /// (sonic3k.asm:30389-30426), whose suffix reads neither clock nor RNG.
        /// Native shape from the Knuckles run (BK2 row 176961): IRQ PC $16500,
        /// slot $B000, D7 109, return $1AB04, parent $6484. An unadvanced
        /// routine, another player routine or a cut inside
        /// Reset_Player_Position_Array (return $1655E) must reject.</summary>
        private static void KnucklesInitTailCut()
        {
            string path = Environment.GetEnvironmentVariable("S3K_ROM_PATH");
            if (string.IsNullOrEmpty(path)) throw new TestMain.SkipTestException("S3K_ROM_PATH is not set");
            byte[] rom = File.ReadAllBytes(path);
            foreach (KnucklesInitCase testCase in Enum.GetValues(typeof(KnucklesInitCase))) {
                var host = new FakeS1Host(null);
                using (var observer = new S3kInitializationTimingObserver(host, rom, phase => Fp)) {
                    host.FireExecuteCallback(0x6000); host.FireExecuteCallback(0x62CC);
                    host.FireExecuteCallback(0x6326); host.FireExecuteCallback(0x632C);
                    host.FireExecuteCallback(0x6468); host.FireExecuteCallback(0x647E);
                    WriteLong(host, 0xB000, testCase == KnucklesInitCase.OtherPlayerRoutine ? 0x10A94U : 0x16444);
                    host.Ram[0xB005] = (byte)(testCase == KnucklesInitCase.RoutineNotAdvanced ? 0 : 2);
                    host.SetCpuRegister("M68K A7", 0xFFFF8000);
                    WriteLong(host, 0x8000 + 28, 109);
                    WriteLong(host, 0x8000 + 32, 0xFFFFB000);
                    WriteLong(host, 0x8000 + 62, 0x16500);
                    WriteLong(host, 0x8000 + 66, testCase == KnucklesInitCase.InsidePositionReset ? 0x1655EU : 0x1AB04);
                    WriteLong(host, 0x8000 + 70, 0x6484);
                    if (testCase == KnucklesInitCase.AdmittedWet) host.Ram[0xF730] = 1;
                    if (testCase != KnucklesInitCase.Admitted && testCase != KnucklesInitCase.AdmittedWet) {
                        AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x608), "unsupported initial-object");
                        continue;
                    }
                    host.FireExecuteCallback(0x608);
                    // Knuckles' ICZ load: the teleporter and its beam dispatch
                    // later in the same pass. Reviewed only after a dry cut.
                    WriteLong(host, 0xB1BC, 0x53AD4);
                    WriteLong(host, 0xB206, 0x459B4);
                    host.SetCpuRegister("M68K A0", 0xFFFFB1BC);
                    host.SetCpuRegister("M68K A1", 0x53AD4);
                    if (testCase == KnucklesInitCase.AdmittedWet) {
                        AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x1AB02), "unreviewed remaining");
                        continue;
                    }
                    host.FireExecuteCallback(0x1AB02);
                    host.SetCpuRegister("M68K A0", 0xFFFFB206);
                    host.SetCpuRegister("M68K A1", 0x459B4);
                    host.FireExecuteCallback(0x1AB02);
                    // ICZ crushing column: init only (routine 0).
                    WriteLong(host, 0xB250, 0x8A44A);
                    host.SetCpuRegister("M68K A0", 0xFFFFB250);
                    host.SetCpuRegister("M68K A1", 0x8A44A);
                    host.Ram[0xB255] = 2;
                    AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x1AB02), "unreviewed remaining");
                    host.Ram[0xB255] = 0;
                    host.FireExecuteCallback(0x1AB02);
                    // LRZ solid moving platform init (BK2 row 404494).
                    WriteLong(host, 0xB29A, 0x2582E);
                    host.SetCpuRegister("M68K A0", 0xFFFFB29A);
                    host.SetCpuRegister("M68K A1", 0x2582E);
                    host.FireExecuteCallback(0x1AB02);
                    // Its later routine is not qualified.
                    WriteLong(host, 0xB29A, 0x2588C);
                    host.SetCpuRegister("M68K A1", 0x2588C);
                    AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x1AB02), "unreviewed remaining");
                    // The rest of the LRZ pass (BK2 row 404494): spring, button, door,
                    // orbiting spike ball and collapsing bridge inits.
                    WriteLong(host, 0xB2E4, 0x22D06);
                    host.SetCpuRegister("M68K A0", 0xFFFFB2E4);
                    host.SetCpuRegister("M68K A1", 0x22D06);
                    host.FireExecuteCallback(0x1AB02);
                    WriteLong(host, 0xB32E, 0x42CD6);
                    host.SetCpuRegister("M68K A0", 0xFFFFB32E);
                    host.SetCpuRegister("M68K A1", 0x42CD6);
                    host.FireExecuteCallback(0x1AB02);
                    WriteLong(host, 0xB378, 0x4292A);
                    host.SetCpuRegister("M68K A0", 0xFFFFB378);
                    host.SetCpuRegister("M68K A1", 0x4292A);
                    host.FireExecuteCallback(0x1AB02);
                    WriteLong(host, 0xB3C2, 0x43B3A);
                    host.SetCpuRegister("M68K A0", 0xFFFFB3C2);
                    host.SetCpuRegister("M68K A1", 0x43B3A);
                    host.FireExecuteCallback(0x1AB02);
                    WriteLong(host, 0xB40C, 0x20630);
                    host.SetCpuRegister("M68K A0", 0xFFFFB40C);
                    host.SetCpuRegister("M68K A1", 0x20630);
                    host.FireExecuteCallback(0x1AB02);
                    // Toxomister: only while its slot is not yet on screen.
                    WriteLong(host, 0xB456, 0x8FD30);
                    host.SetCpuRegister("M68K A0", 0xFFFFB456);
                    host.SetCpuRegister("M68K A1", 0x8FD30);
                    host.Ram[0xB45A] = 0x84;
                    AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x1AB02), "unreviewed remaining");
                    host.Ram[0xB45A] = 0x04;
                    host.FireExecuteCallback(0x1AB02);
                    host.FireExecuteCallback(0x6484); host.FireExecuteCallback(0x648A); host.FireExecuteCallback(0x64DC);
                    var output = new StringWriter();
                    observer.FlushFrame(0, output);
                    observer.VerifyComplete();
                    var operations = new List<string>();
                    foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(output.ToString(),
                            "\"phase\":\"(initial_[a-z]+)\"[^}]*\"operation\":\"([a-z_0-9]+)\""))
                        operations.Add(match.Groups[1].Value + ":" + match.Groups[2].Value);
                    AssertEx.Equal("initial_placement:resume,initial_objects:resume,initial_presentation:vint_0,initial_presentation:resume",
                        string.Join(",", operations));
                }
            }
        }

        private static uint RamLongOf(FakeS1Host host, int address)
        {
            return (uint)((host.Ram[address] << 24) | (host.Ram[address + 1] << 16) | (host.Ram[address + 2] << 8) | host.Ram[address + 3]);
        }

        private static void ReviewedDryInterCallbackShieldCut()
        {
            string path = Environment.GetEnvironmentVariable("S3K_ROM_PATH");
            if (string.IsNullOrEmpty(path)) throw new TestMain.SkipTestException("S3K_ROM_PATH is not set");
            byte[] rom = File.ReadAllBytes(path);
            foreach (uint shield in new uint[] { 0x194CE, 0x195A6, 0x196C2 }) {
                foreach (bool dryAtInterrupt in new[] { false, true }) {
                    var host = new FakeS1Host(null);
                    using (var observer = new S3kInitializationTimingObserver(host, rom, phase => Fp)) {
                        host.FireExecuteCallback(0x6000); host.FireExecuteCallback(0x62FE);
                        host.FireExecuteCallback(0x6326); host.FireExecuteCallback(0x632C);
                        host.FireExecuteCallback(0x6468); host.FireExecuteCallback(0x647E);
                        host.SetCpuRegister("M68K A7", 0xFFFF8000);
                        WriteLong(host, 0x8000 + 28, 73);
                        WriteLong(host, 0x8000 + 32, 0xFFFFBA68);
                        WriteLong(host, 0x8000 + 62, 0x1AAFC);
                        if (!dryAtInterrupt) host.Ram[0xF730] = 1;
                        host.FireExecuteCallback(0x608);

                        WriteLong(host, 0xCCE8, shield);
                        host.Ram[0xCCE8 + 0x42] = 0xB0;
                        host.SetCpuRegister("M68K A0", 0xFFFFCCE8);
                        host.SetCpuRegister("M68K A1", shield);
                        host.Ram[0xF730] = 0;
                        if (!dryAtInterrupt) {
                            AssertEx.Throws<InvalidOperationException>(
                                () => host.FireExecuteCallback(0x1AB02), "unreviewed remaining");
                            continue;
                        }
                        host.Ram[0xF730] = 1;
                        AssertEx.Throws<InvalidOperationException>(
                            () => host.FireExecuteCallback(0x1AB02), "unreviewed remaining");
                        host.Ram[0xF730] = 0;
                        if (shield != 0x194CE) {
                            host.Ram[0xB02A] = 0x40;
                            AssertEx.Throws<InvalidOperationException>(
                                () => host.FireExecuteCallback(0x1AB02), "unreviewed remaining");
                            host.Ram[0xB02A] = 0;
                        }
                        host.FireExecuteCallback(0x1AB02);
                        host.FireExecuteCallback(0x6484); host.FireExecuteCallback(0x648A); host.FireExecuteCallback(0x64DC);
                        var output = new StringWriter();
                        observer.FlushFrame(0, output);
                        observer.VerifyComplete();
                        AssertEx.Equal(true, output.ToString().Contains("\"phase\":\"initial_presentation\""));
                    }
                }
            }
        }

        private static void ReviewedRemainingCallbacks()
        {
            string path = Environment.GetEnvironmentVariable("S3K_ROM_PATH");
            if (string.IsNullOrEmpty(path)) throw new TestMain.SkipTestException("S3K_ROM_PATH is not set");
            byte[] rom = File.ReadAllBytes(path);
            foreach (bool malformedCount in new[] { false, true }) {
                var host = new FakeS1Host(null);
                using (var observer = new S3kInitializationTimingObserver(host, rom, phase => Fp)) {
                    host.FireExecuteCallback(0x6000); host.FireExecuteCallback(0x62CC);
                    host.FireExecuteCallback(0x6326); host.FireExecuteCallback(0x632C);
                    host.FireExecuteCallback(0x6468); host.FireExecuteCallback(0x647E);
                    host.SetCpuRegister("M68K A7", 0xFFFF8000);
                    WriteLong(host, 0x8000 + 32, 0xFFFFB206);
                    WriteLong(host, 0x8000 + 28, malformedCount ? 102U : 103U);
                    WriteLong(host, 0x8000 + 62, 0x1AB08);
                    if (malformedCount) {
                        AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x608), "unsupported initial-object");
                        continue;
                    }
                    // A stale completed-callback observation cannot admit an
                    // interrupt whose actual saved PC is inside that callback.
                    host.SetCpuRegister("M68K A0", 0xFFFFB1BC);
                    host.SetCpuRegister("M68K D7", 103);
                    WriteLong(host, 0xB206, 0x2B928);
                    host.FireExecuteCallback(0x1AB04);
                    WriteLong(host, 0x8000 + 62, 0x2B940);
                    AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x608), "unsupported initial-object");
                    WriteLong(host, 0x8000 + 62, 0x1AB08);
                    host.FireExecuteCallback(0x608);
                    host.SetCpuRegister("M68K A0", 0xFFFFB206);
                    host.SetCpuRegister("M68K A1", 0x2B928);
                    host.FireExecuteCallback(0x1AB02);
                    var output = new StringWriter(); observer.FlushFrame(0, output);
                    AssertEx.Equal(true, output.ToString().Contains("\"phase\":\"initial_presentation\""));
                    // A later newly allocated child invalidates already staged
                    // rows unless its actual target has a reviewed closure.
                    WriteLong(host, 0xB250, 0x123456);
                    host.SetCpuRegister("M68K A0", 0xFFFFB250);
                    host.SetCpuRegister("M68K A1", 0x123456);
                    AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x1AB02), "unreviewed remaining");
                    WriteLong(host, 0xB250, 0x18B3E);
                    host.SetCpuRegister("M68K A1", 0x18B3E);
                    host.FireExecuteCallback(0x1AB02);
                    host.SetCpuRegister("M68K A1", 0x256BE);
                    AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x1AB02), "sampling boundary mismatch");
                    host.FireExecuteCallback(0x6484);
                    // Ordinary gameplay callbacks after Render_Sprites entry
                    // are outside this bounded validation interval.
                    host.FireExecuteCallback(0x1AB02);
                    host.FireExecuteCallback(0x648A); host.FireExecuteCallback(0x64DC);
                    observer.FlushFrame(1, output);
                }
            }
        }

        private static void CappedInitializationRollsBack()
        {
            string romPath = Environment.GetEnvironmentVariable("S3K_ROM_PATH");
            if (string.IsNullOrEmpty(romPath)) throw new TestMain.SkipTestException("S3K_ROM_PATH is not set");
            byte[] rom = File.ReadAllBytes(romPath);
            // Use the actual producer checkout, including standalone worktrees;
            // the legacy consumer-layout TestScratch helper assumes a gitlink.
            string root = Path.Combine(EndToEndTests.TraceChaserRoot, "bizhawk-headless", ".scratch",
                "initialization-cap-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try {
                string moviePath = Path.Combine(root, "three-rows.bk2");
                using (var archive = new ZipArchive(File.Create(moviePath), ZipArchiveMode.Create)) {
                    foreach (string name in new[] { "Header.txt", "SyncSettings.json", "Input Log.txt" }) {
                        using (var writer = new StreamWriter(archive.CreateEntry(name).Open())) {
                            writer.Write(name == "Input Log.txt"
                                ? "[Input]\nLogKey:#Power|Reset|#P1 Up|P1 Down|P1 Left|P1 Right|P1 A|P1 B|P1 C|P1 Start|#P2 Up|P2 Down|P2 Left|P2 Right|P2 A|P2 B|P2 C|P2 Start|\n|..|........|........|\n|..|........|........|\n|..|........|........|\n[/Input]\n"
                                : "{}");
                        }
                    }
                }
                var movie = new Bk2Movie(moviePath) { FrameCount = 3 };
                for (int scenario = 0; scenario < 4; scenario++) {
                    int selected = scenario;
                    string output = Path.Combine(root, "capture-" + scenario);
                    var host = new FakeS1Host((h, frame) => {
                        // Frame 1 is the first represented row, after the
                        // segmenter's arm-and-return bootstrap boundary.
                        if (frame == 2) {
                            h.FireExecuteCallback(0x6000);
                            if (selected == 3) {
                                h.Ram[0xF62A] = 0x14;
                                h.FireExecuteCallback(0x584);
                                return;
                            }
                            if (selected == 0) return;
                            h.FireExecuteCallback(0x62CC); h.FireExecuteCallback(0x6326);
                            h.FireExecuteCallback(0x632C); h.FireExecuteCallback(0x6468);
                            h.FireExecuteCallback(0x647E);
                            h.SetCpuRegister("M68K A7", 0xFFFF8000);
                            WriteLong(h, 0x803E, 0x1AB08);
                            WriteLong(h, 0x8020, 0xFFFFB206);
                            WriteLong(h, 0x801C, 103);
                            h.FireExecuteCallback(0x608);
                        }
                        if (frame == 3 && selected == 2) {
                            h.SetCpuRegister("M68K A0", 0xFFFFB206);
                            h.SetCpuRegister("M68K A1", 0x2B928);
                            WriteLong(h, 0xB206, 0x2B928);
                            h.FireExecuteCallback(0x1AB02);
                            h.FireExecuteCallback(0x6484); h.FireExecuteCallback(0x648A);
                            h.FireExecuteCallback(0x64DC);
                        }
                    });
                    host.Ram[S3KRam.GameMode] = (byte)(scenario == 3
                        ? S3KRam.GameModeLevel | 0x80 : S3KRam.GameModeLevel);
                    using (var session = new NoReplacePublisher().OpenSession(output))
                    using (var sink = new S3KStagedSegmentSink(session)) {
                        TextWriter timing = sink.OpenInitializationTimingStream();
                        TextWriter readiness = sink.OpenInitializationHardwareTimingStream();
                        // Even pre-written eligible output must be revoked on a
                        // capped phase, ordinary IRQ or provisional callback tail.
                        new InitializationHardwareTimingWriter(readiness).ObserveCompletion(1, 1, false,
                            "post_objects", "kos_module_queue", 0, Fp);
                        Action capture = () => S3KCompleteRunCaptureRunner.Capture(movie, host,
                            "cap-test", "three-rows.bk2", "2026-11-03", 3, rom, sink, false, timing, readiness);
                        if (scenario != 2) {
                            AssertEx.Throws<InvalidOperationException>(capture, scenario == 3
                                ? "no represented run rows" : "incomplete native initialization");
                        } else {
                            capture(); sink.CompleteRunFiles(); session.Complete().Publish();
                        }
                    }
                    AssertEx.Equal(scenario == 2 ? 1 : 0,
                        Directory.GetFiles(output, "initialization_timing.jsonl", SearchOption.AllDirectories).Length);
                    AssertEx.Equal(scenario == 2 ? 1 : 0,
                        Directory.GetFiles(output, "initialization_hardware_timing.jsonl", SearchOption.AllDirectories).Length);
                    if (scenario != 2) AssertEx.Equal(0, Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length);
                }
            } finally { Directory.Delete(root, true); }
        }

        private static void EmptyObjectTail()
        {
            string path = Environment.GetEnvironmentVariable("S3K_ROM_PATH");
            if (string.IsNullOrEmpty(path)) throw new TestMain.SkipTestException("S3K_ROM_PATH is not set");
            var host = new FakeS1Host(null);
            using (var observer = new S3kInitializationTimingObserver(host, File.ReadAllBytes(path), phase => Fp)) {
                host.FireExecuteCallback(0x6000); host.FireExecuteCallback(0x62CC);
                host.FireExecuteCallback(0x6326); host.FireExecuteCallback(0x632C);
                host.FireExecuteCallback(0x6468); host.FireExecuteCallback(0x647E);
                int next = S3KRam.PlayerBase + S3KRam.ObjectSlotSize * 100;
                host.SetCpuRegister("M68K A0", (uint)(0xFFFF0000 | (next - S3KRam.ObjectSlotSize)));
                host.SetCpuRegister("M68K D7", 10);
                host.Ram[next + S3KRam.ObjectSlotSize + 3] = 1;
                host.FireExecuteCallback(0x1AB04);
                AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x608), "unsupported initial-object");
                host.Ram[next + S3KRam.ObjectSlotSize + 3] = 0;
                host.SetCpuRegister("M68K A0", (uint)(0xFFFF0000 | (next + 1)));
                host.FireExecuteCallback(0x1AB04);
                AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x608), "unsupported initial-object");
                host.SetCpuRegister("M68K A0", (uint)(0xFFFF0000 | (next - S3KRam.ObjectSlotSize)));
                host.SetCpuRegister("M68K D7", 10);
                host.SetCpuRegister("M68K D7", 11);
                host.FireExecuteCallback(0x1AB04);
                AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x608), "unsupported initial-object");
                host.SetCpuRegister("M68K D7", 10);
                // An IRQ can precede the next LEA/DBF execute callback.
                host.FireExecuteCallback(0x1AB04); host.FireExecuteCallback(0x608);
                host.FireExecuteCallback(0x6484); host.FireExecuteCallback(0x648A); host.FireExecuteCallback(0x64DC);
                var output = new StringWriter(); observer.FlushFrame(0, output);
                AssertEx.Equal(true, output.ToString().Contains("\"phase\":\"initial_presentation\""));
                AssertEx.Equal(false, output.ToString().Contains("saved_a0"));
            }
        }

        private static void BootstrapBoundary()
        {
            string path = Environment.GetEnvironmentVariable("S3K_ROM_PATH");
            if (string.IsNullOrEmpty(path)) throw new TestMain.SkipTestException("S3K_ROM_PATH is not set");
            var host = new FakeS1Host(null);
            bool represented = false;
            using (var observer = new S3kInitializationTimingObserver(host, File.ReadAllBytes(path),
                phase => Fp, () => represented)) {
                host.Ram[0xFFE9] = 1;
                AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x6000), "competition initialization");
                host.Ram[0xFFE9] = 0;
                host.Ram[0xF62A] = 0x14;
                host.FireExecuteCallback(0x6000);
                host.FireExecuteCallback(0x584);
                observer.VerifyComplete();
                var output = new StringWriter();
                observer.FlushFrame(0, output);
                AssertEx.Equal("", output.ToString());

                represented = true;
                host.FireExecuteCallback(0x6000);
                observer.FlushFrame(1, output);
                AssertEx.Equal(true, output.ToString().Contains("\"load_ordinal\":1"));
                represented = false;
                AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x6000), "nested native initialization");
                AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x584), "ordinary interrupt");
                represented = true;
                host.Ram[0xF62A] = 0;
                host.FireExecuteCallback(0x62CC); host.FireExecuteCallback(0x6326);
                host.FireExecuteCallback(0x632C); host.FireExecuteCallback(0x6468);
                host.FireExecuteCallback(0x647E); host.FireExecuteCallback(0x6484);
                host.FireExecuteCallback(0x648A); host.FireExecuteCallback(0x64DC);
                observer.FlushFrame(2, output);
                observer.VerifyComplete();
            }
        }

        private static void NativeHooks()
        {
            var host = new FakeS1Host(null);
            AssertEx.Throws<InvalidDataException>(() => new S3kInitializationTimingObserver(
                host, new byte[16], phase => Fp), "ROM identity");
            AssertEx.Equal(false, host.ExecuteCallbackAddress.HasValue);
            string path = Environment.GetEnvironmentVariable("S3K_ROM_PATH");
            if (string.IsNullOrEmpty(path)) throw new TestMain.SkipTestException("S3K_ROM_PATH is not set");
            byte[] rom = File.ReadAllBytes(path);
            using (var observer = new S3kInitializationTimingObserver(host, rom, phase => Fp))
            {
                host.FireExecuteCallback(0x6468);
                host.FireExecuteCallback(0x64DC); // Shared routines outside a fresh load create no work.
                host.FireExecuteCallback(0x6000);
                var output = new StringWriter();
                observer.FlushFrame(0, output);
                AssertEx.Equal(false, output.ToString().Contains("vint_0"));
                host.FireExecuteCallback(0x584);
                host.FireExecuteCallback(0x608);
                host.FireExecuteCallback(0x62CC);
                host.FireExecuteCallback(0x62CC); // Another title iteration creates no phase.
                host.FireExecuteCallback(0x6326);
                host.FireExecuteCallback(0x632C);
                observer.FlushFrame(1, output);
                string[] lines = output.ToString().Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
                AssertEx.Equal(5, lines.Length);
                AssertEx.Equal(true, lines[1].Contains("\"operation\":\"vint_0\""));
                AssertEx.Equal(true, lines[2].Contains("\"phase\":\"display_clear\""));
                AssertEx.Equal(true, lines[3].Contains("\"phase\":\"level_data_decode\""));
                AssertEx.Equal(true, lines[4].Contains("\"phase\":\"level_setup\""));
                host.Ram[0xF62A] = 0x14;
                AssertEx.Throws<InvalidOperationException>(() => host.FireExecuteCallback(0x584), "ordinary interrupt");
                host.Ram[0xF62A] = 0;
                host.FireExecuteCallback(0x6468);
                host.FireExecuteCallback(0x647E);
                host.FireExecuteCallback(0x6484);
                host.FireExecuteCallback(0x648A);
                host.FireExecuteCallback(0x64DC);
                observer.FlushFrame(2, output);
            }
            AssertEx.Equal(true, host.ExecuteCallbackDisposed);
        }
    }
}
