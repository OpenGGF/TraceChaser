using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace OpenGGF.BizHawk.Headless.Tests
{
    internal static class S3kPartialObjectPassObserverTests
    {
        public static void Register(ICollection<TestMain.TestCase> tests)
        {
            tests.Add(new TestMain.TestCase("S3K partial object pass records only a finished resume", FinishedResume));
            tests.Add(new TestMain.TestCase("S3K partial object pass ignores a complete prior row", CompletePriorRow));
            tests.Add(new TestMain.TestCase("S3K partial object pass requires the lag and held frame counters", WrongCounters));
            tests.Add(new TestMain.TestCase("S3K LevelLoop module hold observes the pre-step interrupt", ModuleHoldBeforeStep));
            tests.Add(new TestMain.TestCase("S3K LevelLoop module hold requires an active sprite scan at its return", ModuleHoldAtSpriteReturn));
            tests.Add(new TestMain.TestCase("S3K LevelLoop module hold ignores a finished step", ModuleHoldAfterStep));
        }

        private static void FinishedResume()
        {
            string result = Observe(false, 0x24760, 0x1C3B, 1);
            JObject observed = JObject.Parse(result);
            AssertEx.Equal(2, (int)observed["frame"]);
            AssertEx.Equal(1, (int)observed["partial_frame"]);
            AssertEx.Equal(0x24760, (int)observed["vint_return_pc"]);
        }

        private static void CompletePriorRow()
        {
            AssertEx.Equal<string>(null, Observe(true, 0x24760, 0x1C3B, 1));
            AssertEx.Equal<string>(null, Observe(false, 0x650C, 0x1C3B, 1));
        }

        private static void WrongCounters()
        {
            AssertEx.Equal<string>(null, Observe(false, 0x24760, 0x1C3C, 1));
            AssertEx.Equal<string>(null, Observe(false, 0x24760, 0x1C3B, 0));
        }

        private static void ModuleHoldBeforeStep()
        {
            var evidence = JObject.Parse(ObserveModuleHold(false, 0x5502C));
            AssertEx.Equal("s3k_level_loop_module_hold", (string)evidence["event"]);
            AssertEx.Equal(2, (int)evidence["raw_frame"]);
            AssertEx.Equal(0x5502C, (int)evidence["vint_return_pc"]);
            var block = JObject.Parse(ObserveModuleHold(false, 0x4EA5E));
            AssertEx.Equal(0x4EA5E, (int)block["vint_return_pc"]);
            AssertEx.Equal(2, (int)block["raw_frame"]);
            AssertEx.Equal<string>(null, ObserveModuleHold(false, 0x4EA60));
        }

        private static void ModuleHoldAfterStep()
        {
            AssertEx.Equal<string>(null, ObserveModuleHold(true, 0x1B092));
            AssertEx.Equal<string>(null, ObserveModuleHold(true, 0x5502C));
            AssertEx.Equal<string>(null, ObserveModuleHold(true, 0x4EA5E));
        }

        private static void ModuleHoldAtSpriteReturn()
        {
            foreach (uint pc in new uint[] { 0x18B3E, 0x1AB0C, 0x1AB04 })
            {
                string result = ObserveModuleHold(false, pc, true);
                AssertEx.Equal(true, result != null);
                var observation = JObject.Parse(result);
                AssertEx.Equal("s3k_level_loop_module_hold", (string)observation["event"]);
                AssertEx.Equal(2, (int)observation["raw_frame"]);
                AssertEx.Equal(pc, (uint)observation["vint_return_pc"]);
                AssertEx.Equal<string>(null, ObserveModuleHold(false, pc));
                AssertEx.Equal<string>(null, ObserveModuleHold(true, pc, true));
            }
            AssertEx.Equal<string>(null, ObserveModuleHold(false, 0x1AB0E, true));
            AssertEx.Equal<string>(null, ObserveModuleHold(false, 0x18B40, true));
        }

        private static string ObserveModuleHold(bool stepAlreadyRan, uint pc, bool spriteScan = false)
        {
            using (var host = new FakeS1Host(null))
            using (var observer = new S3kPartialObjectPassObserver(host, host))
            {
                host.SetCpuRegister("M68K A7", 0xFFFFF000);
                host.SetU32(0xF002, pc);
                observer.BeginSegment();
                host.FireExecuteCallback(0x6520);
                if (spriteScan) host.FireExecuteCallback(0x653A);
                if (stepAlreadyRan)
                {
                    if (spriteScan) host.FireExecuteCallback(0x6540);
                    host.FireExecuteCallback(0x6576);
                }
                host.Advance();
                host.SetU16(S3KRam.LevelFrameCounter, 2);
                host.SetU16(S3KRam.VblankWord, 39);
                observer.ObserveLevelRow(1, out string first);
                AssertEx.Equal<string>(null, first);
                host.FireExecuteCallback(0x584);
                if (!stepAlreadyRan)
                {
                    if (spriteScan) host.FireExecuteCallback(0x6540);
                    host.FireExecuteCallback(0x6576);
                    host.FireExecuteCallback(0x657C);
                }
                host.Advance();
                host.SetU16(S3KRam.VblankWord, 40);
                host.SetU16(S3KRam.LagFrameCount, 1);
                observer.ObserveLevelRow(2, out string hold);
                return hold;
            }
        }

        private static string Observe(bool priorComplete, uint returnPc, ushort afterClock, ushort afterLag)
        {
            using (var host = new FakeS1Host(null))
            using (var observer = new S3kPartialObjectPassObserver(host, host))
            {
                host.SetCpuRegister("M68K A7", 0xFFFFF000);
                host.SetU32(0xF002, returnPc);
                observer.BeginSegment();
                host.FireExecuteCallback(0x653A);
                if (priorComplete) host.FireExecuteCallback(0x6540);
                host.Advance();
                host.SetU16(S3KRam.LevelFrameCounter, 0x1C3B);
                AssertEx.Equal<string>(null, observer.ObserveLevelRow(1, out _));
                host.FireExecuteCallback(0x584);
                if (!priorComplete) host.FireExecuteCallback(0x6540);
                host.FireExecuteCallback(0x650C);
                host.Advance();
                host.SetU16(S3KRam.LevelFrameCounter, afterClock);
                host.SetU16(S3KRam.LagFrameCount, afterLag);
                return observer.ObserveLevelRow(2, out _);
            }
        }
    }
}
