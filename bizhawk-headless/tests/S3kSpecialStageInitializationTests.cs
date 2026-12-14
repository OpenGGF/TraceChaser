using System;
using System.Collections.Generic;
using System.IO;

namespace OpenGGF.BizHawk.Headless.Tests
{
    internal static class S3kSpecialStageInitializationTests
    {
        internal static void Register(ICollection<TestMain.TestCase> tests)
        {
            tests.Add(new TestMain.TestCase("InitializationTiming SpecialStage measures the mask and completed services", Visits, game: "s3k"));
            tests.Add(new TestMain.TestCase("InitializationTiming SpecialStage rejects incomplete or unqualified startup", Rejects, game: "s3k"));
        }

        private static byte[] Rom()
        {
            string path = Environment.GetEnvironmentVariable("S3K_ROM_PATH");
            if (string.IsNullOrEmpty(path)) throw new TestMain.SkipTestException("S3K_ROM_PATH is not set");
            return File.ReadAllBytes(path);
        }

        private static void Mask(FakeS1Host host)
        {
            host.Ram[0xF62A] = 0x12;
            host.FireExecuteCallback(0x586);
            host.Ram[0xF62A] = 0;
            host.FireExecuteCallback(0x5DC);
            host.FireExecuteCallback(0x81E8);
        }

        private static void RequestWait(FakeS1Host host)
        {
            host.FireExecuteCallback(0x8652);
            host.FireExecuteCallback(0x8454);
            host.Ram[0xF62A] = 0x1C;
            host.FireExecuteCallback(0x848C);
        }

        private static void Wait(FakeS1Host host)
        {
            RequestWait(host);
            host.FireExecuteCallback(0x1D18);
            host.FireExecuteCallback(0x586);
            host.Ram[0xF62A] = 0;
        }

        private static void Visits()
        {
            var host = new FakeS1Host(null);
            host.Ram[S3KRam.GameMode] = S3KRam.GameModeSpecialStage;
            var output = new StringWriter();
            using (var observer = new S3kSpecialStageInitializationObserver(host, Rom())) {
                // Exercise two different mask durations and selections. Both
                // IRQ entries occur on the wait row, before VInt_Done.
                for (int visit = 0; visit < 2; visit++) {
                    int row = 30 * visit;
                    host.Ram[S3KRam.CurrentSpecialStage] = (byte)visit;
                    host.Ram[0xFFBB] = (byte)visit;
                    host.Ram[S3KRam.PlayerMode + 1] = (byte)(3 * visit);
                    observer.FlushFrame(row++, true, output);
                    Mask(host);
                    observer.FlushFrame(row++, true, output);
                    for (int i = 0; i <= visit; i++) observer.FlushFrame(row++, true, output);
                    Wait(host);
                    observer.FlushFrame(row++, true, output);
                    host.FireExecuteCallback(0xC20);
                    host.FireExecuteCallback(0x5DC);
                    if (visit == 0) {
                        host.FireExecuteCallback(0x586);
                        host.FireExecuteCallback(0x60C);
                        host.FireExecuteCallback(0x5DC);
                    }
                    host.FireExecuteCallback(0x8490);
                    observer.FlushFrame(row++, true, output);
                    observer.FlushFrame(row, false, output);
                }
                observer.VerifyComplete();
            }
            // Independently committed Sonic/Tails board-zero fingerprint.
            var lines = output.ToString().Trim().Split('\n');
            AssertEx.Equal(8, lines.Length);
            AssertEx.Equal("{\"event\":\"load_phase_timing\",\"raw_frame\":2,\"sequence\":0,\"load_ordinal\":1,"
                + "\"phase_ordinal\":1,\"phase\":\"special_stage_setup\",\"submission_fingerprint\":"
                + "\"sha256:7b625d8f883021bdb1767c88418049a331636b07eb3227c70d7b45f9a6008435\",\"operation\":\"hold\"}", lines[0].Trim());
            AssertEx.Equal(true, lines[1].Contains("\"raw_frame\":3,") && lines[1].Contains("\"resume\""));
            AssertEx.Equal(true, lines[2].Contains("\"raw_frame\":4,\"sequence\":0,") && lines[2].Contains("\"vint_0\""));
            AssertEx.Equal(true, lines[3].Contains("\"raw_frame\":4,\"sequence\":1,") && lines[3].Contains("\"resume\""));
            AssertEx.Equal(true, lines[4].Contains("\"raw_frame\":32,\"sequence\":0,\"load_ordinal\":2,"));
            AssertEx.Equal(true, lines[5].Contains("\"hold\""));
            AssertEx.Equal(true, lines[6].Contains("\"raw_frame\":34,") && lines[6].Contains("\"resume\""));
            AssertEx.Equal(true, lines[7].Contains("\"raw_frame\":35,\"sequence\":0,") && lines[7].Contains("\"resume\""));
        }

        private static void Rejects()
        {
            var rom = Rom();
            for (int fault = 0; fault < 12; fault++) {
                var host = new FakeS1Host(null);
                host.Ram[S3KRam.GameMode] = S3KRam.GameModeSpecialStage;
                using (var observer = new S3kSpecialStageInitializationObserver(host, rom)) {
                    observer.FlushFrame(0, true, TextWriter.Null);
                    AssertEx.Throws<InvalidOperationException>(() => {
                        if (fault == 0) { host.FireExecuteCallback(0x81E8); return; }
                        if (fault == 1) { observer.VerifyComplete(); return; }
                        Mask(host);
                        observer.FlushFrame(1, true, TextWriter.Null);
                        if (fault == 2) { host.FireExecuteCallback(0x586); return; }
                        if (fault == 3) { host.FireExecuteCallback(0x8454); return; }
                        if (fault == 4) host.Ram[S3KRam.CurrentSpecialStage] = 8;
                        if (fault == 5) host.Ram[0xFFAF] = 1;
                        observer.FlushFrame(2, true, TextWriter.Null);
                        if (fault == 11) {
                            host.FireExecuteCallback(0x8652);
                            host.FireExecuteCallback(0x8454);
                            host.Ram[0xF62A] = 0x1C;
                            observer.FlushFrame(3, true, TextWriter.Null);
                            return;
                        }
                        if (fault == 10) {
                            RequestWait(host);
                            observer.FlushFrame(3, true, TextWriter.Null);
                            return;
                        }
                        Wait(host);
                        if (fault == 6) { host.FireExecuteCallback(0x5DC); return; }
                        if (fault == 7) {
                            host.FireExecuteCallback(0xC20);
                            host.FireExecuteCallback(0x5DC);
                        }
                        observer.FlushFrame(3, true, TextWriter.Null);
                        if (fault == 8) { observer.FlushFrame(4, true, TextWriter.Null); return; }
                        if (fault == 9) {
                            host.FireExecuteCallback(0xC20);
                            host.FireExecuteCallback(0x5DC);
                            host.FireExecuteCallback(0x586);
                            host.FireExecuteCallback(0x60C);
                            host.FireExecuteCallback(0x8490);
                        }
                    }, "SpecialStage");
                }
            }
        }
    }
}
