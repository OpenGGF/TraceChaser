using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace OpenGGF.BizHawk.Headless
{
    /// <summary>Canonical readiness codec for independently identified disc work.</summary>
    internal static class ScdDiscWork
    {
        internal const string FileName = "hardware_timing.jsonl";

        internal enum Role { RunMMD, StreamStart, FileRead }

        internal static string Format(int rawFrame, int ordinal, Role role, string fingerprint)
        {
            return new JObject
            {
                ["event"] = "hardware_work_completed",
                ["raw_frame"] = rawFrame,
                ["boundary"] = role == Role.RunMMD ? "disc_program_entry" : "disc_data_ready",
                ["kind"] = "disc_work",
                ["ordinal"] = ordinal,
                ["submission_fingerprint"] = fingerprint
            }.ToString(Formatting.None);
        }

        // The verified USA MODE1/2352 track stores the ISO root directory and all MMDs
        // in track 1. Match the IPX RunMMD file identity, not any sampled gameplay datum.
        internal static Dictionary<string, string> ReadProgramFingerprints(string dataTrack,
            bool observeStageLoads, out string residentResultsProgram,
            out List<ScdStageLoadInterruptObserver.Program> initializationPrograms)
        {
            residentResultsProgram = null;
            initializationPrograms = new List<ScdStageLoadInterruptObserver.Program>();
            using (var track = new BinaryReader(File.OpenRead(dataTrack)))
            {
                byte[] pvd = ReadSector(track, 16);
                if (pvd[0] != 1 || Encoding.ASCII.GetString(pvd, 1, 5) != "CD001")
                    throw new InvalidDataException("Expected a primary ISO 9660 volume descriptor.");
                int root = ReadInt(pvd, 158);
                int size = ReadInt(pvd, 166);
                var result = new Dictionary<string, string>(StringComparer.Ordinal);
                for (int offset = 0; offset < size; offset += 2048)
                {
                    byte[] sector = ReadSector(track, root + offset / 2048);
                    for (int entry = 0; entry < sector.Length && sector[entry] != 0; entry += sector[entry])
                    {
                        int length = sector[entry];
                        if (length < 34 || entry + length > sector.Length || sector[entry + 32] > length - 33)
                            throw new InvalidDataException("Malformed ISO 9660 directory record.");
                        string name = Encoding.ASCII.GetString(sector, entry + 33, sector[entry + 32]);
                        string identity;
                        Role role = Role.RunMMD;
                        bool stage = false;
                        switch (name)
                        {
                            case "OPEN_M.MMD;1": identity = "OPEN_M"; break;
                            case "TITLEM.MMD;1": identity = "TITLEM"; break;
                            case "OPN.STM;1": identity = "OPN.STM"; role = Role.StreamStart; break;
                            case "ENDING.MMD;1": identity = "ENDING"; break;
                            case "BADEND.STM;1": identity = "BADEND.STM"; role = Role.StreamStart; break;
                            case "GOODEND.STM;1": identity = "GOODEND.STM"; role = Role.StreamStart; break;
                            default:
                                if (name == "SPMM__.MMD;1")
                                {
                                    identity = "SPMM";
                                    break;
                                }
                                stage = Regex.IsMatch(name, @"^(?:R[1-8][1-3][A-D]__|DEMO(?:11A|43C|82A))\.MMD;1$");
                                if (!stage) continue;
                                identity = name.Substring(0, name[0] == 'R' ? 4 : 7);
                                break;
                        }
                        int extent = ReadInt(sector, entry + 2);
                        int lengthBytes = ReadInt(sector, entry + 10);
                        string fingerprint = Fingerprint(extent, lengthBytes, role);
                        result.Add(identity, fingerprint);
                        if (stage && observeStageLoads)
                        {
                            const int sectorSize = 2048;
                            int prefixLength = ScdStageLoadInterruptObserver.CodeOffset + ScdStageLoadInterruptObserver.CodeBytes;
                            if (lengthBytes < prefixLength) throw new InvalidDataException("Stage code extent is truncated.");
                            var prefix = new byte[prefixLength];
                            for (int offsetInFile = 0; offsetInFile < prefixLength; offsetInFile += sectorSize)
                                ReadSector(track, extent + offsetInFile / sectorSize).CopyTo(prefix, offsetInFile);
                            initializationPrograms.Add(new ScdStageLoadInterruptObserver.Program(prefix, fingerprint));
                        }
                        if (name == "SPMM__.MMD;1")
                            residentResultsProgram = EncodeFingerprint("SCD_STAGE_LOAD", extent, lengthBytes, "RunMMD");
                    }
                }
                return result;
            }
        }

        internal static string ResultsSetupFingerprint(string programFingerprint)
        {
            using (var sha = SHA256.Create())
            {
                var bytes = Encoding.UTF8.GetBytes("SPMM Results Setup\n" + programFingerprint);
                return "sha256:" + BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
            }
        }

        private static byte[] ReadSector(BinaryReader track, int sector)
        {
            track.BaseStream.Position = 2352L * sector + 16;
            byte[] data = track.ReadBytes(2048);
            if (data.Length != 2048) throw new EndOfStreamException("Incomplete ISO 9660 sector.");
            return data;
        }

        private static int ReadInt(byte[] data, int at)
        {
            return data[at] | data[at + 1] << 8 | data[at + 2] << 16 | data[at + 3] << 24;
        }

        // HardwareSubmissionFingerprint's length-prefixed UTF-8, big-endian integers.
        internal static string Fingerprint(int extent, int size, Role role)
        {
            return EncodeFingerprint("DISC_WORK", extent, size, role.ToString());
        }

        private static string EncodeFingerprint(string domain, int extent, int size, string role)
        {
            using (var payload = new MemoryStream())
            using (var hash = SHA256.Create())
            {
                WriteString(payload, domain);
                WriteInt(payload, extent);
                WriteInt(payload, size);
                WriteInt(payload, 0);
                WriteInt(payload, 0);
                WriteString(payload, role);
                WriteInt(payload, 0);
                return "sha256:" + BitConverter.ToString(hash.ComputeHash(payload.ToArray()))
                    .Replace("-", "").ToLowerInvariant();
            }
        }

        private static void WriteString(Stream output, string value)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            WriteInt(output, bytes.Length);
            output.Write(bytes, 0, bytes.Length);
        }

        private static void WriteInt(Stream output, int value)
        {
            output.WriteByte((byte)(value >> 24));
            output.WriteByte((byte)(value >> 16));
            output.WriteByte((byte)(value >> 8));
            output.WriteByte((byte)value);
        }
    }
}
