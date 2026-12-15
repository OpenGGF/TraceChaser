using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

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
            {
                tests.Add(new TestMain.TestCase("S2LevelLoadInitializationTimingObserver matches the verified ROM title selection",
                    RetailVector));
                tests.Add(new TestMain.TestCase("S2LevelLoadInitializationTimingObserver observes the two player slots and presentation cuts",
                    StockPass));
                tests.Add(new TestMain.TestCase("S2LevelLoadInitializationTimingObserver separates map palette publication from wet service",
                    WetService));
                tests.Add(new TestMain.TestCase("S2LevelLoadInitializationTimingObserver rejects unproved interrupts and dispatch identities",
                    RejectsUnsupportedCuts));
            }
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

        private sealed class Recording : IDisposable
        {
            internal readonly FakeS1Host Host = new FakeS1Host(null);
            internal readonly S2LevelLoadInitializationTimingObserver Observer;
            private readonly byte[] rom = File.ReadAllBytes(Environment.GetEnvironmentVariable("S2_ROM_PATH"));
            private readonly StringWriter output = new StringWriter();
            private int row;

            internal Recording()
            {
                Host.Ram[0xF600] = 0x8C;
                Host.SetCpuRegister("M68K A7", 0xFFFFF000);
                Observer = new S2LevelLoadInitializationTimingObserver(Host, rom, () => true);
            }

            internal void Hit(params uint[] addresses)
            {
                foreach (var address in addresses) Host.FireExecuteCallback(address);
            }

            internal void ToMaps()
            {
                Hit(0x3EE6);
                Flush(); // install the narrow hooks outside the executing callback
                Hit(0x4030);
                Host.SetCpuRegister("M68K A0", (uint)(rom[0x42595] << 16 | rom[0x42596] << 8 | rom[0x42597]));
                Host.SetCpuRegister("M68K A1", 0xFFFF0000);
                Hit(0x4EC2, 0x4EC6, 0x4140);
            }

            internal void ToPlayers()
            {
                ToMaps();
                Hit(0x4144, 0x4234, 0x4246);
                Select(0xB000, 1, 0x19F50);
            }

            internal void Select(int slot, byte id, uint target)
            {
                Host.Ram[slot] = id;
                Host.SetCpuRegister("M68K A0", 0xFFFF0000u | (uint)slot);
                Host.SetCpuRegister("M68K A1", target);
            }

            internal void Interrupt(uint pc)
            {
                Host.SetU32(0xF002, pc);
                Hit(0x408);
            }

            internal void Flush() => Observer.FlushFrame(row++, output);
            internal string[] Lines() => output.ToString().Split(new[] {'\n'}, StringSplitOptions.RemoveEmptyEntries);
            public void Dispose() => Observer.Dispose();
        }

        private static void StockPass()
        {
            using (var r = new Recording())
            {
                r.ToPlayers();
                r.Hit(0x15FD8);
                r.Flush();
                r.Interrupt(0x1A15C);
                r.Hit(0x1B848, 0x15FDA);
                r.Select(0xB040, 2, 0x1B8A4);
                r.Hit(0x15FD8, 0x1D1AC, 0x15FDA);
                r.Flush(); // next live object is not yet known
                r.Select(0xB080, 0x34, 0x13C48);
                r.Interrupt(0x15FD8);
                r.Hit(0x15FD8, 0x15FDA);
                r.Select(0xB0C0, 0x34, 0x13C48);
                r.Hit(0x15FD8, 0x15FDA);
                r.Interrupt(0x15FE4);
                r.Hit(0x424C, 0x4252);
                r.Interrupt(0x144E);
                r.Hit(0x42FA);
                r.Flush();
                r.Observer.VerifyComplete();
                var lines = r.Lines();
                var resumes = lines.Where(l => l.Contains("\"resume\"")).ToList();
                AssertEx.Equal(13, resumes.Count);
                AssertEx.Equal(2, resumes.Count(l => l.Contains("\"level_setup\"")));
                AssertEx.Equal(6, resumes.Count(l => l.Contains("\"initial_objects\"")));
                AssertEx.Equal(2, resumes.Count(l => l.Contains("\"initial_presentation\"")));
                AssertEx.Equal(4, lines.Count(l => l.Contains("\"vint_0\"")));
                AssertEx.Equal(true, lines.Any(l => l.Contains("\"raw_frame\":2,") &&
                    l.Contains("\"phase_ordinal\":10,") && l.Contains("\"hold\"")));
                AssertEx.Equal(true, lines.Any(l => l.Contains("\"phase_ordinal\":7,") && l.Contains("\"vint_0\"")));
                AssertEx.Equal(true, lines.Any(l => l.Contains("\"phase_ordinal\":13,") && l.Contains("\"vint_0\"")));
                AssertEx.Throws<InvalidOperationException>(() => r.Hit(0x15FD8), "No execute callback");
            }
        }

        private static void WetService()
        {
            using (var r = new Recording())
            {
                r.Host.Ram[0xF730] = 1;
                r.ToMaps();
                r.Interrupt(0x1942);
                r.Hit(0x500, 0x54A);
                r.Host.Ram[0xFB20] = 2; // PalLoad_Now before the return
                r.Hit(0x4144);
                r.Interrupt(0xE358);
                r.Hit(0x500, 0x54A, 0x4234);
                r.Flush();
                var cuts = r.Lines().Where(l => l.Contains("\"vint_0\"")).ToList();
                AssertEx.Equal(2, cuts.Count);
                AssertEx.Equal(true, cuts[0].Contains("\"phase_ordinal\":3,\"phase\":\"level_setup\""));
                AssertEx.Equal(true, cuts[1].Contains("\"phase_ordinal\":4,\"phase\":\"level_setup\""));
            }
            foreach (int field in new[] { 0xF800, 0xF616, 0xFB40, 0xDC02 })
            using (var r = new Recording())
            {
                r.Host.Ram[0xF730] = 1;
                r.ToMaps();
                r.Interrupt(0x1942);
                r.Hit(0x500);
                r.Host.Ram[field]++;
                AssertEx.Throws<InvalidDataException>(() => r.Hit(0x54A), "Wet service changed");
            }
            using (var r = new Recording())
            {
                r.Host.Ram[0xF730] = 1;
                r.ToMaps();
                r.Interrupt(0x1942);
                AssertEx.Throws<InvalidDataException>(() => r.Hit(0x526), "Wrong wet palette");
                AssertEx.Throws<InvalidDataException>(r.Flush, "Incomplete S2 interrupt");
            }
        }

        private static void RejectsUnsupportedCuts()
        {
            using (var r = new Recording())
            {
                r.Host.SetU16(0xFFD8, 1);
                AssertEx.Throws<InvalidDataException>(() => r.Hit(0x3EE6), "competition");
            }
            using (var r = new Recording())
            {
                r.ToMaps();
                r.Host.Ram[0xF64F] = 1;
                AssertEx.Throws<InvalidDataException>(() => r.Interrupt(0x1942), "Unsupported S2");
                r.Host.Ram[0xF64F] = 0;
                r.Host.Ram[0xF800]++;
                AssertEx.Throws<InvalidDataException>(() => r.Interrupt(0x1942), "Unqualified S2 Maps");
            }
            using (var r = new Recording())
            {
                r.Host.Ram[0xF730] = r.Host.Ram[0xF64E] = 1;
                r.ToMaps();
                AssertEx.Throws<InvalidDataException>(() => r.Interrupt(0x1942), "Unqualified S2");
            }
            using (var r = new Recording())
            {
                r.ToPlayers();
                r.Select(0xB000, 1, 0x1B8A4);
                AssertEx.Throws<InvalidDataException>(() => r.Hit(0x15FD8), "dispatch");
                r.Select(0xD000, 1, 0x19F50);
                AssertEx.Throws<InvalidDataException>(() => r.Hit(0x15FD8), "dispatch");
                AssertEx.Throws<InvalidDataException>(r.Observer.VerifyComplete, "expected Outside");
            }
            foreach (uint read in new uint[] { 0x3390, 0x1B4EC })
            using (var r = new Recording())
            {
                r.ToPlayers();
                r.Hit(0x15FD8);
                r.Interrupt(0x1A15C);
                r.Hit(read);
                AssertEx.Throws<InvalidOperationException>(() => r.Hit(0x1B848), "clock/RNG");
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
