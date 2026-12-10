using System;
using System.Collections.Generic;
using System.IO;

namespace OpenGGF.BizHawk.Headless.Tests
{
    internal static class S2LevelLoadInitializationTimingObserverTests
    {
        public static void Register(ICollection<TestMain.TestCase> tests)
        {
            tests.Add(new TestMain.TestCase("S2LevelLoadInitializationTimingObserver excludes bootstrap and observes release interrupts",
                ObservesDisplayPrefix));
            tests.Add(new TestMain.TestCase("S2LevelLoadInitializationTimingObserver rejects unrelated interrupts",
                RejectsOrdinaryInterrupt));
            if (Environment.GetEnvironmentVariable("S2_ROM_PATH") != null)
                tests.Add(new TestMain.TestCase("S2LevelLoadInitializationTimingObserver matches the verified ROM title selection",
                    RetailVector));
        }

        private static void ObservesDisplayPrefix()
        {
            var host = new FakeS1Host(null);
            var output = new StringWriter();
            bool represented = false;
            using (var observer = new S2LevelLoadInitializationTimingObserver(host,
                    () => "sha256:" + new string('a', 64), () => represented))
            {
                host.FireExecuteCallback(S2LevelLoadInitializationTimingObserver.DisplayBeginPc);
                host.FireExecuteCallback(S2LevelLoadInitializationTimingObserver.QueueClearPc);
                observer.FlushFrame(0, output);
                AssertEx.Equal("", output.ToString());
                represented = true;
                host.FireExecuteCallback(S2LevelLoadInitializationTimingObserver.DisplayBeginPc);
                observer.FlushFrame(1, output);
                host.FireExecuteCallback(S2LevelLoadInitializationTimingObserver.VintEntryPc);
                host.FireExecuteCallback(S2LevelLoadInitializationTimingObserver.QueueClearPc);
                host.FireExecuteCallback(S2LevelLoadInitializationTimingObserver.VintEntryPc);
                observer.FlushFrame(2, output);
                observer.VerifyComplete();
            }
            string[] events = output.ToString().Split(new[] {'\n'}, StringSplitOptions.RemoveEmptyEntries);
            AssertEx.Equal(3, events.Length);
            AssertEx.Equal(true, events[0].Contains("\"raw_frame\":1,\"sequence\":0,\"load_ordinal\":1,\"phase_ordinal\":1,\"phase\":\"display_clear\""));
            AssertEx.Equal(true, events[0].EndsWith("\"operation\":\"hold\"}"));
            AssertEx.Equal(true, events[1].EndsWith("\"operation\":\"vint_0\"}"));
            AssertEx.Equal(true, events[2].EndsWith("\"operation\":\"resume\"}"));
        }

        private static void RejectsOrdinaryInterrupt()
        {
            var host = new FakeS1Host(null);
            using (var observer = new S2LevelLoadInitializationTimingObserver(host,
                    () => "sha256:" + new string('a', 64), () => true))
            {
                host.FireExecuteCallback(S2LevelLoadInitializationTimingObserver.DisplayBeginPc);
                host.Ram[0xF62A] = 12;
                AssertEx.Throws<InvalidOperationException>(() =>
                    host.FireExecuteCallback(S2LevelLoadInitializationTimingObserver.VintEntryPc),
                    "ordinary interrupt");
            }
        }

        private static void RetailVector()
        {
            var rom = File.ReadAllBytes(Environment.GetEnvironmentVariable("S2_ROM_PATH"));
            RomIdentity.ValidateSonic2Rev01(rom);
            AssertEx.Equal("sha256:1a1afec580eebe97ca59c1b818c2b2febdb5aed91e5ed4106ccfc4f308bd91a4",
                S2LevelLoadInitializationTimingObserver.DisplayFingerprint(rom, 0x0A));
        }
    }
}
