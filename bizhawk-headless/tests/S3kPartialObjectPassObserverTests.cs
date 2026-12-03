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
                AssertEx.Equal<string>(null, observer.ObserveLevelRow(1));
                host.FireExecuteCallback(0x584);
                if (!priorComplete) host.FireExecuteCallback(0x6540);
                host.FireExecuteCallback(0x650C);
                host.Advance();
                host.SetU16(S3KRam.LevelFrameCounter, afterClock);
                host.SetU16(S3KRam.LagFrameCount, afterLag);
                return observer.ObserveLevelRow(2);
            }
        }
    }
}
