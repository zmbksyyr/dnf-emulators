using System;
using System.Collections.Generic;

namespace GmTool.Core.Models
{
    public class MagicSealEntry
    {
        public byte SealId { get; set; }
        public string SealName { get; set; }
        public ushort SealLevel { get; set; }
    }

    /// <summary>
    /// 1:1 binary layout of DNF 61-byte inventory/equipslot/cargo slot (sqlManager2.DnfItemSlot).
    /// </summary>
    public class DnfItemSlot
    {
        public const int SlotByteLength = 61;

        public static readonly Dictionary<byte, string> TypeNames = new Dictionary<byte, string>
        {
            { 0x00, "已删除/空槽位" },
            { 0x01, "装备" },
            { 0x02, "消耗品" },
            { 0x03, "材料" },
            { 0x04, "任务材料" },
            { 0x05, "宠物" },
            { 0x06, "宠物装备" },
            { 0x07, "宠物消耗品" },
            { 0x08, "时装" },
            { 0x0A, "副职业" }
        };

        public static readonly Dictionary<byte, string> IncreaseTypeNames = new Dictionary<byte, string>
        {
            { 0x00, "空-0" },
            { 0x01, "异次元体力-1" },
            { 0x02, "异次元精神-2" },
            { 0x03, "异次元力量-3" },
            { 0x04, "异次元智力-4" }
        };

        public byte[] OriBytes { get; private set; }
        public byte IsSeal { get; set; }
        public byte Type { get; set; }
        public uint Id { get; set; }
        public byte EnhancementLevel { get; set; }
        public byte SealCnt { get; set; }
        public uint NumGrade { get; set; }
        public ushort Durability { get; set; }
        public uint Orb { get; set; }
        public byte IncreaseType { get; set; }
        public ushort IncreaseValue { get; set; }
        public byte[] Others20To30 { get; set; }
        public byte[] Otherworld { get; set; }
        public byte[] Others33To36 { get; set; }
        public byte[] MagicSeal { get; set; }
        public byte CoverMagic { get; set; }
        public byte ForgeLevel { get; set; }
        public byte[] Others52ToEnd { get; set; }

        public DnfItemSlot(byte[] itemBytes = null)
        {
            if (itemBytes == null || itemBytes.Length < SlotByteLength)
            {
                itemBytes = new byte[SlotByteLength];
            }

            OriBytes = new byte[itemBytes.Length];
            Buffer.BlockCopy(itemBytes, 0, OriBytes, 0, itemBytes.Length);

            IsSeal = itemBytes[0];
            Type = itemBytes[1];
            Id = ReadUInt32LE(itemBytes, 2);
            EnhancementLevel = (byte)(itemBytes[6] & 0x1F);
            SealCnt = (byte)(itemBytes[6] >> 5);

            NumGrade = (Type == 0x01)
                ? ReadUInt32BE(itemBytes, 7)
                : ReadUInt32LE(itemBytes, 7);

            Durability = ReadUInt16LE(itemBytes, 11);
            Orb = ReadUInt32LE(itemBytes, 13);
            IncreaseType = itemBytes[17];
            IncreaseValue = ReadUInt16LE(itemBytes, 18);

            Others20To30 = Slice(itemBytes, 20, 11);
            Otherworld = Slice(itemBytes, 31, 2);
            Others33To36 = Slice(itemBytes, 33, 4);
            MagicSeal = Slice(itemBytes, 37, 14);
            CoverMagic = MagicSeal[13];
            ForgeLevel = itemBytes[51];
            Others52ToEnd = Slice(itemBytes, 52, itemBytes.Length - 52);
        }

        public uint Quantity
        {
            get
            {
                if (Id == 0) return 0;
                if (Type == 0x01 || Type == 0x06) return 1;
                return NumGrade;
            }
        }

        public string TypeZh
        {
            get
            {
                string s;
                return TypeNames.TryGetValue(Type, out s) ? s : ("未知-" + Type);
            }
        }

        public string IncreaseTypeZh
        {
            get
            {
                string s;
                return IncreaseTypeNames.TryGetValue(IncreaseType, out s) ? s : ("None-" + IncreaseType);
            }
        }

        /// <summary>
        /// Jewel equ_id at slot byte offset 25..28 (Others20To30[5..8], little-endian uint32).
        /// </summary>
        public uint JewelEquId
        {
            get
            {
                if (Others20To30 == null || Others20To30.Length < 9) return 0;
                return ReadUInt32LE(Others20To30, 5);
            }
        }

        public void ClearJewel()
        {
            if (Others20To30 == null || Others20To30.Length < 11)
            {
                var next = new byte[11];
                if (Others20To30 != null) Buffer.BlockCopy(Others20To30, 0, next, 0, Math.Min(Others20To30.Length, 11));
                Others20To30 = next;
            }
            for (int i = 5; i < 9; i++) Others20To30[i] = 0;
            if (OriBytes != null && OriBytes.Length >= 29)
            {
                for (int i = 25; i < 29; i++) OriBytes[i] = 0;
            }
        }

        public MagicSealEntry[] ReadMagicSeals(IDictionary<int, string> magicSealDict)
        {
            var result = new MagicSealEntry[4];
            int[] offsets = new int[] { 0, 3, 6, 10 };
            for (int i = 0; i < 4; i++)
            {
                int off = offsets[i];
                byte sealId = MagicSeal[off];
                ushort sealLev = (ushort)((MagicSeal[off + 1] << 8) | MagicSeal[off + 2]);
                string sealName = string.Empty;
                if (magicSealDict != null)
                {
                    string found;
                    if (magicSealDict.TryGetValue(sealId, out found) && found != null)
                    {
                        sealName = found.Trim();
                    }
                }
                result[i] = new MagicSealEntry
                {
                    SealId = sealId,
                    SealName = sealName,
                    SealLevel = sealLev
                };
            }
            return result;
        }

        public void WriteMagicSeals(byte coverMagic, MagicSealEntry[] seals)
        {
            byte[] next = new byte[14];
            if (MagicSeal != null && MagicSeal.Length >= 10)
            {
                next[9] = MagicSeal[9];
            }
            int[] offsets = new int[] { 0, 3, 6, 10 };
            for (int i = 0; i < 4 && seals != null && i < seals.Length; i++)
            {
                int off = offsets[i];
                var entry = seals[i];
                if (entry == null || entry.SealId == 0) continue;
                next[off] = entry.SealId;
                next[off + 1] = (byte)((entry.SealLevel >> 8) & 0xFF);
                next[off + 2] = (byte)(entry.SealLevel & 0xFF);
            }
            next[13] = coverMagic;
            CoverMagic = coverMagic;
            MagicSeal = next;
        }

        public byte[] BuildBytes()
        {
            int totalLen = 52 + (Others52ToEnd != null ? Others52ToEnd.Length : 9);
            byte[] buf = new byte[totalLen];
            buf[0] = IsSeal;
            buf[1] = Type;
            WriteUInt32LE(buf, 2, Id);
            buf[6] = (byte)((EnhancementLevel & 0x1F) | ((SealCnt & 0x07) << 5));

            if (Type == 0x01)
                WriteUInt32BE(buf, 7, NumGrade);
            else
                WriteUInt32LE(buf, 7, NumGrade);

            WriteUInt16LE(buf, 11, Durability);
            WriteUInt32LE(buf, 13, Orb);
            buf[17] = IncreaseType;
            WriteUInt16LE(buf, 18, IncreaseValue);

            CopyFixed(Others20To30, buf, 20, 11);
            CopyFixed(Otherworld, buf, 31, 2);
            CopyFixed(Others33To36, buf, 33, 4);
            CopyFixed(MagicSeal, buf, 37, 14);
            buf[50] = CoverMagic;
            buf[51] = ForgeLevel;
            if (Others52ToEnd != null && Others52ToEnd.Length > 0)
            {
                Buffer.BlockCopy(Others52ToEnd, 0, buf, 52, Others52ToEnd.Length);
            }
            return buf;
        }

        public static byte[] TryDecompressBlobRaw(byte[] blobBytes, out string error)
        {
            error = "";
            if (blobBytes == null || blobBytes.Length == 0)
                return new byte[0];
            if (blobBytes.Length < 4)
            {
                error = string.Format("BLOB 头长度仅 {0} 字节（不足 4 字节）", blobBytes.Length);
                return null;
            }
            if (blobBytes.Length == 4)
                return new byte[0];

            try
            {
                int compLen = blobBytes.Length - 4;
                if (compLen < 6)
                {
                    error = string.Format("Zlib 压缩段仅 {0} 字节（格式不完整）", compLen);
                    return null;
                }
                byte cmf = blobBytes[4];
                byte flg = blobBytes[5];
                if ((cmf & 0x0F) != 8 || (((cmf << 8) + flg) % 31) != 0)
                {
                    error = string.Format("Zlib 头校验失败 (0x{0:X2} 0x{1:X2})", cmf, flg);
                    return null;
                }
                byte[] compressed = new byte[compLen];
                Buffer.BlockCopy(blobBytes, 4, compressed, 0, compressed.Length);
                return Utils.ZlibHelper.Decompress(compressed);
            }
            catch (Exception ex)
            {
                error = "Zlib 解压失败: " + ex.Message;
                return null;
            }
        }

        public static List<KeyValuePair<int, DnfItemSlot>> UnpackBlob(byte[] blobBytes)
        {
            var result = new List<KeyValuePair<int, DnfItemSlot>>();
            if (blobBytes == null || blobBytes.Length <= 4) return result;

            try
            {
                byte[] compressed = new byte[blobBytes.Length - 4];
                Buffer.BlockCopy(blobBytes, 4, compressed, 0, compressed.Length);
                byte[] itemsBytes = Utils.ZlibHelper.Decompress(compressed);
                int num = itemsBytes.Length / SlotByteLength;
                for (int i = 0; i < num; i++)
                {
                    byte[] slice = new byte[SlotByteLength];
                    Buffer.BlockCopy(itemsBytes, i * SlotByteLength, slice, 0, SlotByteLength);
                    result.Add(new KeyValuePair<int, DnfItemSlot>(i, new DnfItemSlot(slice)));
                }
            }
            catch
            {
            }
            return result;
        }

        public static Dictionary<int, DnfItemSlot> UnpackBlobMap(byte[] blobBytes)
        {
            var list = UnpackBlob(blobBytes);
            var map = new Dictionary<int, DnfItemSlot>(list.Count);
            foreach (var kv in list)
                map[kv.Key] = kv.Value;
            return map;
        }

        public static byte[] BuildBlob(byte[] originBlob, IDictionary<int, DnfItemSlot> editedSlots)
        {
            if (originBlob == null || originBlob.Length <= 4) return originBlob;
            byte[] compressed = new byte[originBlob.Length - 4];
            Buffer.BlockCopy(originBlob, 4, compressed, 0, compressed.Length);
            byte[] itemsBytes = Utils.ZlibHelper.Decompress(compressed);

            if (editedSlots != null)
            {
                foreach (var kv in editedSlots)
                {
                    int idx = kv.Key;
                    if (idx < 0 || (idx + 1) * SlotByteLength > itemsBytes.Length) continue;
                    byte[] slotBytes = kv.Value != null ? kv.Value.BuildBytes() : new byte[SlotByteLength];
                    Buffer.BlockCopy(slotBytes, 0, itemsBytes, idx * SlotByteLength, SlotByteLength);
                }
            }

            byte[] recompressed = Utils.ZlibHelper.Compress(itemsBytes);
            byte[] output = new byte[4 + recompressed.Length];
            Buffer.BlockCopy(originBlob, 0, output, 0, 4);
            Buffer.BlockCopy(recompressed, 0, output, 4, recompressed.Length);
            return output;
        }

        private static byte[] Slice(byte[] src, int offset, int length)
        {
            byte[] dst = new byte[Math.Max(0, length)];
            if (src != null && offset < src.Length && length > 0)
            {
                int copyLen = Math.Min(length, src.Length - offset);
                Buffer.BlockCopy(src, offset, dst, 0, copyLen);
            }
            return dst;
        }

        private static void CopyFixed(byte[] src, byte[] dst, int dstOffset, int length)
        {
            if (src == null) return;
            int copyLen = Math.Min(src.Length, length);
            Buffer.BlockCopy(src, 0, dst, dstOffset, copyLen);
        }

        private static ushort ReadUInt16LE(byte[] b, int off)
        {
            return (ushort)(b[off] | (b[off + 1] << 8));
        }

        private static uint ReadUInt32LE(byte[] b, int off)
        {
            return (uint)(b[off] | (b[off + 1] << 8) | (b[off + 2] << 16) | (b[off + 3] << 24));
        }

        private static uint ReadUInt32BE(byte[] b, int off)
        {
            return (uint)((b[off] << 24) | (b[off + 1] << 16) | (b[off + 2] << 8) | b[off + 3]);
        }

        private static void WriteUInt16LE(byte[] b, int off, ushort val)
        {
            b[off] = (byte)(val & 0xFF);
            b[off + 1] = (byte)((val >> 8) & 0xFF);
        }

        private static void WriteUInt32LE(byte[] b, int off, uint val)
        {
            b[off] = (byte)(val & 0xFF);
            b[off + 1] = (byte)((val >> 8) & 0xFF);
            b[off + 2] = (byte)((val >> 16) & 0xFF);
            b[off + 3] = (byte)((val >> 24) & 0xFF);
        }

        private static void WriteUInt32BE(byte[] b, int off, uint val)
        {
            b[off] = (byte)((val >> 24) & 0xFF);
            b[off + 1] = (byte)((val >> 16) & 0xFF);
            b[off + 2] = (byte)((val >> 8) & 0xFF);
            b[off + 3] = (byte)(val & 0xFF);
        }
    }
}
