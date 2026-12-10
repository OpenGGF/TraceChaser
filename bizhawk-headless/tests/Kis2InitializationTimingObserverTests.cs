using System;
using System.Collections.Generic;
using System.IO;

namespace OpenGGF.BizHawk.Headless.Tests
{
    internal static class Kis2InitializationTimingObserverTests
    {
        public static void Register(ICollection<TestMain.TestCase> tests)
        {
            tests.Add(new TestMain.TestCase("Kis2InitializationTimingObserver rejects a non-KiS2 image", RejectsOtherRom));
            tests.Add(new TestMain.TestCase("Kis2InitializationTimingObserver pins the LoadZoneTiles patch decodes", PinsPatchDecodes));
            tests.Add(new TestMain.TestCase("Kis2InitializationTimingObserver holds the HTZ decode through its chunk patch", HtzPatchDecode));
            tests.Add(new TestMain.TestCase("Kis2InitializationTimingObserver ends an ordinary decode at the primary return", OrdinaryDecode));
            tests.Add(new TestMain.TestCase("Kis2InitializationTimingObserver admits an interrupt at Sonic_RecordPos entry", RecordPositionEntryCut));
            tests.Add(new TestMain.TestCase("Kis2InitializationTimingObserver rejects an interrupt before Sonic_RecordPos", RejectsBeforeRecordPosition));
            tests.Add(new TestMain.TestCase("Kis2InitializationTimingObserver gives each Obj34 slot its own phase", Obj34SlotPhases));
            tests.Add(new TestMain.TestCase("Kis2InitializationTimingObserver holds a callback that starts after a between-callback row edge", CallbackEdgeHold));
        }

        private static byte[] Kis2Rom()
        {
            string path = Environment.GetEnvironmentVariable("KIS2_ROM_PATH");
            if (string.IsNullOrEmpty(path)) throw new TestMain.SkipTestException("KIS2_ROM_PATH is not set.");
            return File.ReadAllBytes(path);
        }

        private static void RejectsOtherRom()
        {
            AssertEx.Throws<InvalidDataException>(
                () => new Kis2InitializationTimingObserver(new FakeS1Host(null), new byte[0x400000]),
                "verified lock-on ROM");
        }

        private static void PinsPatchDecodes()
        {
            byte[] rom = Kis2Rom();
            Kis2InitializationTimingObserver.ValidateRom(rom);
            rom[Kis2InitializationTimingObserver.HtzPatchReturn - 3] ^= 1;
            AssertEx.Throws<InvalidDataException>(() => Kis2InitializationTimingObserver.ValidateRom(rom),
                Kis2InitializationTimingObserver.HtzPatchReturn.ToString("X6").Substring(0, 4));
        }

        // Cold load completes, then a represented load runs its display prefix and
        // reaches LoadZoneTiles' KosDec call (KiS2 s2.asm:6470-6499).
        private static string DecodeLoad(int zone, Action<FakeS1Host, Kis2InitializationTimingObserver, StringWriter> afterCall)
        {
            byte[] rom = Kis2Rom();
            var host = new FakeS1Host(null);
            var output = new StringWriter();
            host.Ram[0xFE10] = (byte)zone;
            using (var observer = new Kis2InitializationTimingObserver(host, rom))
            {
                host.FireExecuteCallback((uint)Kis2InitializationTimingObserver.LeaveWait);
                observer.FlushFrame(0, output);
                host.FireExecuteCallback((uint)Kis2InitializationTimingObserver.DisplayBegin);
                host.FireExecuteCallback((uint)Kis2InitializationTimingObserver.QueueClear);
                observer.FlushFrame(1, output);
                host.SetCpuRegister("M68K A0", 0x0A0000);
                host.FireExecuteCallback((uint)Kis2InitializationTimingObserver.PrimaryTileDecodeCall);
                host.FireExecuteCallback((uint)Kis2InitializationTimingObserver.PrimaryTileDecodeReturn);
                observer.FlushFrame(2, output);
                afterCall(host, observer, output);
            }
            return output.ToString();
        }

        private static string DecodeRow(string output, int row)
        {
            var lines = new List<string>();
            foreach (string line in output.Split('\n'))
                if (line.Contains("\"raw_frame\":" + row + ",") && line.Contains("level_data_decode")) lines.Add(line);
            return string.Join("\n", lines);
        }

        private static void HtzPatchDecode()
        {
            string output = DecodeLoad(Kis2InitializationTimingObserver.HtzZone, (host, observer, writer) => {
                host.FireExecuteCallback((uint)Kis2InitializationTimingObserver.HtzPatchReturn);
                observer.FlushFrame(3, writer);
            });
            AssertEx.Equal(true, DecodeRow(output, 2).Contains("\"operation\":\"hold\""));
            AssertEx.Equal(false, DecodeRow(output, 2).Contains("\"operation\":\"resume\""));
            AssertEx.Equal(true, DecodeRow(output, 3).Contains("\"operation\":\"resume\""));
        }

        private static void OrdinaryDecode()
        {
            string output = DecodeLoad(4, (host, observer, writer) => {
                // A patch return outside its zone never ends the decode twice.
                host.FireExecuteCallback((uint)Kis2InitializationTimingObserver.HtzPatchReturn);
                observer.FlushFrame(3, writer);
            });
            AssertEx.Equal(true, DecodeRow(output, 2).Contains("\"operation\":\"resume\""));
            AssertEx.Equal(false, DecodeRow(output, 2).Contains("\"operation\":\"hold\""));
            AssertEx.Equal("", DecodeRow(output, 3));
        }
    
        // One represented load whose Sonic callback is interrupted at returnPc
        // before LoadSonicDynPLC publishes the playable art.
        private static string SonicCallbackInterrupt(int returnPc)
        {
            byte[] rom = Kis2Rom();
            var host = new FakeS1Host(null);
            var output = new StringWriter();
            host.Ram[0xFE10] = 4;
            using (var observer = new Kis2InitializationTimingObserver(host, rom))
            {
                Fire(host, Kis2InitializationTimingObserver.LeaveWait);
                observer.FlushFrame(0, output);
                Fire(host, Kis2InitializationTimingObserver.DisplayBegin);
                Fire(host, Kis2InitializationTimingObserver.QueueClear);
                host.SetCpuRegister("M68K A0", 0x0A0000);
                Fire(host, Kis2InitializationTimingObserver.PrimaryTileDecodeCall);
                Fire(host, Kis2InitializationTimingObserver.PrimaryTileDecodeReturn);
                Fire(host, Kis2InitializationTimingObserver.Setup);
                Fire(host, Kis2InitializationTimingObserver.Placement);
                Fire(host, Kis2InitializationTimingObserver.Objects);
                host.Ram[0xB000] = 1;
                host.SetCpuRegister("M68K A0", 0xFFB000);
                Fire(host, Kis2InitializationTimingObserver.Dispatch);
                // A dry, empty-bank routine-zero VInt; the frame pushes SR then PC.
                host.SetCpuRegister("M68K A7", 0xFFFE00);
                host.SetU32(0xFE02, (uint)returnPc);
                Fire(host, Kis2InitializationTimingObserver.Vint);
                Fire(host, Kis2InitializationTimingObserver.PlayableArt);
                Fire(host, Kis2InitializationTimingObserver.ObjectReturn);
                Fire(host, Kis2InitializationTimingObserver.Presentation);
                Fire(host, Kis2InitializationTimingObserver.LeaveWait);
                observer.FlushFrame(1, output);
                observer.VerifyComplete();
            }
            return output.ToString();
        }

        private static void Fire(FakeS1Host host, int pc) { host.FireExecuteCallback((uint)pc); }

        private static void RecordPositionEntryCut()
        {
            string output = SonicCallbackInterrupt(Kis2InitializationTimingObserver.RecordPositionBegin);
            bool cut = false;
            foreach (string line in output.Split('\n'))
                if (line.Contains("\"phase\":\"initial_objects\"") && line.Contains("\"operation\":\"vint_0\"")) cut = true;
            AssertEx.Equal(true, cut);
        }

        private static void RejectsBeforeRecordPosition()
        {
            AssertEx.Throws<InvalidDataException>(
                () => SonicCallbackInterrupt(Kis2InitializationTimingObserver.RecordPositionBegin - 2),
                "No qualified adjacent callback cut");
        }

        // RunObject dispatches each live slot separately (s2.asm:29833-29846): two
        // adjacent title-card slots are two initial_objects phases, not one.
        private static void Obj34SlotPhases()
        {
            byte[] rom = Kis2Rom();
            var host = new FakeS1Host(null);
            var output = new StringWriter();
            host.Ram[0xFE10] = 4;
            using (var observer = new Kis2InitializationTimingObserver(host, rom))
            {
                Fire(host, Kis2InitializationTimingObserver.LeaveWait);
                observer.FlushFrame(0, output);
                Fire(host, Kis2InitializationTimingObserver.DisplayBegin);
                Fire(host, Kis2InitializationTimingObserver.QueueClear);
                host.SetCpuRegister("M68K A0", 0x0A0000);
                Fire(host, Kis2InitializationTimingObserver.PrimaryTileDecodeCall);
                Fire(host, Kis2InitializationTimingObserver.PrimaryTileDecodeReturn);
                Fire(host, Kis2InitializationTimingObserver.Setup);
                Fire(host, Kis2InitializationTimingObserver.Placement);
                Fire(host, Kis2InitializationTimingObserver.Objects);
                foreach (int slot in new[] { 0xB080, 0xB0C0 })
                {
                    host.Ram[slot & 0xFFFF] = 0x34;
                    host.SetCpuRegister("M68K A0", (uint)(0xFF0000 | slot));
                    Fire(host, Kis2InitializationTimingObserver.Dispatch);
                    Fire(host, Kis2InitializationTimingObserver.ObjectReturn);
                }
                Fire(host, Kis2InitializationTimingObserver.Presentation);
                Fire(host, Kis2InitializationTimingObserver.LeaveWait);
                observer.FlushFrame(1, output);
                observer.VerifyComplete();
            }
            var ordinals = new HashSet<string>();
            foreach (string line in output.ToString().Split('\n'))
            {
                if (!line.Contains("\"phase\":\"initial_objects\"")) continue;
                int at = line.IndexOf("\"phase_ordinal\":");
                ordinals.Add(line.Substring(at, line.IndexOf(',', at) - at));
            }
            AssertEx.Equal(2, ordinals.Count);
        }

        // The physical row ends after the first title-card slot returns; the second
        // slot dispatches before that row's routine-zero interrupt, which lands in
        // its body. The second slot's phase holds on the earlier row.
        private static void CallbackEdgeHold()
        {
            byte[] rom = Kis2Rom();
            var host = new FakeS1Host(null);
            var output = new StringWriter();
            host.Ram[0xFE10] = 4;
            using (var observer = new Kis2InitializationTimingObserver(host, rom))
            {
                Fire(host, Kis2InitializationTimingObserver.LeaveWait);
                observer.FlushFrame(0, output);
                Fire(host, Kis2InitializationTimingObserver.DisplayBegin);
                Fire(host, Kis2InitializationTimingObserver.QueueClear);
                host.SetCpuRegister("M68K A0", 0x0A0000);
                Fire(host, Kis2InitializationTimingObserver.PrimaryTileDecodeCall);
                Fire(host, Kis2InitializationTimingObserver.PrimaryTileDecodeReturn);
                Fire(host, Kis2InitializationTimingObserver.Setup);
                Fire(host, Kis2InitializationTimingObserver.Placement);
                Fire(host, Kis2InitializationTimingObserver.Objects);
                host.Ram[0xB080] = 0x34;
                host.Ram[0xB0C0] = 0x34;
                host.SetCpuRegister("M68K A0", 0xFFB080);
                Fire(host, Kis2InitializationTimingObserver.Dispatch);
                Fire(host, Kis2InitializationTimingObserver.ObjectReturn);
                observer.FlushFrame(1, output);
                host.SetCpuRegister("M68K A0", 0xFFB0C0);
                Fire(host, Kis2InitializationTimingObserver.Dispatch);
                host.SetCpuRegister("M68K A7", 0xFFFE00);
                host.SetU32(0xFE02, 0x3128C8 + 0x1000);
                Fire(host, Kis2InitializationTimingObserver.Vint);
                Fire(host, Kis2InitializationTimingObserver.ObjectReturn);
                Fire(host, Kis2InitializationTimingObserver.Presentation);
                Fire(host, Kis2InitializationTimingObserver.LeaveWait);
                observer.FlushFrame(2, output);
                observer.VerifyComplete();
            }
            string held = null, interrupted = null;
            foreach (string line in output.ToString().Split('\n'))
            {
                if (!line.Contains("\"phase\":\"initial_objects\"")) continue;
                if (line.Contains("\"raw_frame\":1,") && line.Contains("\"operation\":\"hold\"")) held = line;
                if (line.Contains("\"raw_frame\":2,") && line.Contains("\"operation\":\"vint_0\"")) interrupted = line;
            }
            AssertEx.Equal(true, held != null && interrupted != null);
            AssertEx.Equal(JsonOrdinal(held), JsonOrdinal(interrupted));
        }

        private static string JsonOrdinal(string line)
        {
            int at = line.IndexOf("\"phase_ordinal\":");
            return line.Substring(at, line.IndexOf(',', at) - at);
        }
    }
}
