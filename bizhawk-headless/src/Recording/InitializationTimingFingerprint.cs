using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace OpenGGF.BizHawk.Headless
{
    /// <summary>Canonical ROM-operation identity shared with OpenGGF NativeLevelLoadInputs.</summary>
    public static class InitializationTimingFingerprint
    {
        public struct RegionSelection
        {
            public readonly int Address;
            public readonly int Length;
            public RegionSelection(int address, int length)
            {
                if (address < 0 || length <= 0) throw new ArgumentOutOfRangeException("address/length");
                Address = address; Length = length;
            }
        }

        internal enum S2ObjectCut
        {
            Dispatch,
            PlayableArtPublication
        }

        /// <summary>The ROM callback selected by RunObject, with a semantic service boundary.</summary>
        internal static string ComputeS2ObjectCut(byte[] rom, int dispatch, int objectId, S2ObjectCut cut)
        {
            if (rom == null) throw new ArgumentNullException("rom");
            if (objectId <= 0 || objectId > 0xFF) throw new ArgumentOutOfRangeException("objectId");
            if (cut != S2ObjectCut.Dispatch && cut != S2ObjectCut.PlayableArtPublication)
                throw new ArgumentOutOfRangeException("cut");
            if (dispatch < 4 || (long)dispatch + 2 > rom.Length
                || rom[dispatch - 4] != 0x22 || rom[dispatch - 3] != 0x7B
                || rom[dispatch - 2] != 0 || rom[dispatch] != 0x4E || rom[dispatch + 1] != 0x91)
                throw new InvalidDataException("unverified S2 RunObject indirect dispatch");
            // movea.l Obj_Index-4(pc,d0.w),a1 / jsr (a1).
            int extension = dispatch - 2;
            int entry = checked(extension + unchecked((sbyte)rom[dispatch - 1]) + 4 * objectId);
            if (entry < 0 || (long)entry + 4 > rom.Length)
                throw new InvalidDataException("S2 RunObject index entry outside ROM");
            uint pointer = ((uint)rom[entry] << 24) | ((uint)rom[entry + 1] << 16)
                | ((uint)rom[entry + 2] << 8) | rom[entry + 3];
            if (pointer == 0 || (pointer & 1) != 0 || pointer >= rom.Length)
                throw new InvalidDataException("S2 RunObject index entry does not address ROM code");
            return Compute(rom, "initial_objects", new[] {
                new RegionSelection(dispatch, 2),
                new RegionSelection(entry, 4)
            }, new[] { (int)cut });
        }

        internal static void RequirePhase(string phase)
        {
            if (phase != "display_clear" && phase != "level_data_decode"
                && phase != "level_setup" && phase != "initial_placement"
                && phase != "initial_objects" && phase != "initial_presentation"
                && phase != "special_stage_setup" && phase != "special_stage_entry_tail")
                throw new ArgumentException("unsupported initialization phase", "phase");
        }

        public static string Compute(byte[] rom, string phase,
            IList<RegionSelection> regions, IList<int> recipeChoices)
        {
            if (rom == null || regions == null || recipeChoices == null) throw new ArgumentNullException();
            RequirePhase(phase);
            using (var payload = new MemoryStream())
            using (SHA256 sha = SHA256.Create())
            {
                WriteString(payload, "INITIALIZATION_PHASE_V1");
                WriteString(payload, phase);
                byte[] digest = sha.ComputeHash(rom);
                payload.Write(digest, 0, digest.Length);
                WriteInt(payload, regions.Count);
                foreach (RegionSelection region in regions)
                {
                    if (region.Address < 0 || region.Length <= 0
                        || (long)region.Address + region.Length > rom.Length)
                        throw new ArgumentOutOfRangeException("regions");
                    WriteInt(payload, region.Address); WriteInt(payload, region.Length);
                    payload.Write(rom, region.Address, region.Length);
                }
                WriteInt(payload, recipeChoices.Count);
                foreach (int choice in recipeChoices) WriteInt(payload, choice);
                payload.Position = 0;
                digest = sha.ComputeHash(payload);
                var result = new StringBuilder("sha256:");
                foreach (byte value in digest) result.Append(value.ToString("x2"));
                return result.ToString();
            }
        }

        private static void WriteString(Stream output, string value)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            WriteInt(output, bytes.Length); output.Write(bytes, 0, bytes.Length);
        }

        private static void WriteInt(Stream output, int value)
        {
            output.WriteByte((byte)(value >> 24)); output.WriteByte((byte)(value >> 16));
            output.WriteByte((byte)(value >> 8)); output.WriteByte((byte)value);
        }
    }
}
