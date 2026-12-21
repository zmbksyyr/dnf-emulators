using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using GmTool.Core.Models;
using GmTool.Core.Services;
using GmTool.Core.Utils;
using Newtonsoft.Json.Linq;

namespace GmTool.Tests
{
    internal static class Program
    {
        private static int _passed;
        private static int _failed;

        private static void Assert(bool cond, string name)
        {
            if (cond)
            {
                _passed++;
                Console.WriteLine("[PASS] " + name);
            }
            else
            {
                _failed++;
                Console.WriteLine("[FAIL] " + name);
            }
        }

        public static int Main()
        {
            TestZlibAndCrc32();
            TestPngEncoder();
            TestZipRoundTrip();
            TestTarRoundTrip();
            TestDnfItemSlotPackUnpack();
            TestDnfEncodingAndLatin1RoundTrip();
            TestBatchSimplifyAndFileStamp();
            TestQuestBlobRoundTrip();
            TestRsaTokenGeneration();
            TestDispatcherBasicApis();
            TestCrashServiceServerAndCustomRules();
            TestPvfCatalogAndMailPayload();
            TestLauncherCopyPvfAndTopMostBridge();
            TestBackupStreamingAndCharBackupCloneApis();

            Console.WriteLine(string.Format("\nTests finished: {0} passed, {1} failed", _passed, _failed));
            return _failed == 0 ? 0 : 1;
        }

        private static void TestZlibAndCrc32()
        {
            byte[] src = Encoding.UTF8.GetBytes("DNF GM Tool Net35 Miniblink Test Payload 1234567890!");
            byte[] compressed = ZlibHelper.Compress(src);
            byte[] back = ZlibHelper.Decompress(compressed);
            Assert(Encoding.UTF8.GetString(back) == Encoding.UTF8.GetString(src), "ZlibHelper Compress/Decompress");
            Assert(ZlibHelper.ComputeCrc32(Encoding.ASCII.GetBytes("123456789")) == 0xCBF43926u, "ZlibHelper CRC32 IEEE vector");
        }

        private static void TestPngEncoder()
        {
            byte[] rgba = new byte[4 * 4]; // 2x2 transparent/colored
            rgba[0] = 255; rgba[1] = 0; rgba[2] = 0; rgba[3] = 255;
            byte[] png = PngHelper.EncodeRgba(2, 2, rgba);
            Assert(png.Length > 24 && png[0] == 137 && png[1] == 80 && png[2] == 78 && png[3] == 71, "PngHelper PNG signature");
        }

        private static void TestTarRoundTrip()
        {
            string root = Path.Combine(Path.GetTempPath(), "gm_tar_test_" + Guid.NewGuid().ToString("N"));
            try
            {
                string src = Path.Combine(root, "源目录");
                string deep = Path.Combine(Path.Combine(src, new string('a', 60)), new string('b', 60));
                Directory.CreateDirectory(deep);
                Directory.CreateDirectory(Path.Combine(src, "空目录"));
                File.WriteAllText(Path.Combine(src, "中文文件.txt"), "你好 tar", Encoding.UTF8);
                byte[] big = new byte[700 * 1024 + 13];
                new Random(1).NextBytes(big);
                File.WriteAllBytes(Path.Combine(deep, "long_name_file.bin"), big);
                File.WriteAllBytes(Path.Combine(src, "empty.dat"), new byte[0]);

                var entries = GmTool.Core.Utils.TarArchive.Collect(new[] { src });
                Assert(entries.Count == 7, "TarArchive.Collect counts dirs + files");
                foreach (bool gz in new[] { false, true })
                {
                    string pkg = Path.Combine(root, gz ? "p.tgz" : "p.tar");
                    using (var fs = File.Create(pkg)) GmTool.Core.Utils.TarArchive.Write(fs, entries, gz, null, null);
                    string outDir = Path.Combine(root, gz ? "out_gz" : "out_tar");
                    int n;
                    using (var fs = File.OpenRead(pkg)) n = GmTool.Core.Utils.TarArchive.Extract(fs, outDir, null, null);
                    string o = Path.Combine(outDir, "源目录");
                    bool ok = n == 3
                        && File.ReadAllText(Path.Combine(o, "中文文件.txt"), Encoding.UTF8) == "你好 tar"
                        && Directory.Exists(Path.Combine(o, "空目录"))
                        && new FileInfo(Path.Combine(o, "empty.dat")).Length == 0;
                    byte[] back = File.ReadAllBytes(Path.Combine(Path.Combine(o, new string('a', 60)), Path.Combine(new string('b', 60), "long_name_file.bin")));
                    ok = ok && back.Length == big.Length;
                    for (int i = 0; ok && i < big.Length; i++) if (back[i] != big[i]) ok = false;
                    Assert(ok, "TarArchive roundtrip (gzip=" + gz + ", 中文名 / GNU 长名 / 空文件)");
                }
                Assert(!GmTool.Core.Utils.TarArchive.WorthCompressing(GmTool.Core.Utils.TarArchive.Collect(new[] { Path.Combine(deep, "long_name_file.bin") })),
                    "TarArchive.WorthCompressing: random data not worth gzip");
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        private static void TestZipRoundTrip()
        {
            string tmp = Path.Combine(Path.GetTempPath(), "gm_zip_test_" + Guid.NewGuid().ToString("N") + ".zip");
            try
            {
                byte[] payload = Encoding.UTF8.GetBytes("{\"hello\":\"world\"}");
                ZipHelper.CreateSingleFileZip(tmp, "backup.json", payload);
                byte[] back = ZipHelper.ReadFirstMatchingEntry(tmp, ".json");
                Assert(back != null && Encoding.UTF8.GetString(back) == "{\"hello\":\"world\"}", "ZipHelper single-file roundtrip");
            }
            finally
            {
                if (File.Exists(tmp)) File.Delete(tmp);
            }
        }

        private static void TestDnfItemSlotPackUnpack()
        {
            var rawSlot = new byte[DnfItemSlot.SlotByteLength];
            var slot = new DnfItemSlot(rawSlot)
            {
                IsSeal = 1,
                Type = 1,
                Id = 10030001,
                EnhancementLevel = 15,
                ForgeLevel = 7,
                NumGrade = 1,
                Durability = 35,
                IncreaseType = 2,
                IncreaseValue = 88,
                Orb = 900123,
            };
            slot.WriteMagicSeals(3, new[]
            {
                new MagicSealEntry { SealId = 10, SealLevel = 50 },
                new MagicSealEntry { SealId = 11, SealLevel = 20 },
                new MagicSealEntry { SealId = 12, SealLevel = 30 },
                new MagicSealEntry { SealId = 13, SealLevel = 40 },
            });

            byte[] packedItem = slot.BuildBytes();
            Assert(packedItem.Length == 61, "DnfItemSlot BuildBytes length == 61");

            // Pack into a blob: [4-byte header (0,0,0,0)] + [compressed]
            byte[] rawArr = new byte[61 * 2];
            Buffer.BlockCopy(packedItem, 0, rawArr, 0, 61);
            byte[] comp = ZlibHelper.Compress(rawArr);
            byte[] blob = new byte[4 + comp.Length];
            Buffer.BlockCopy(comp, 0, blob, 4, comp.Length);

            var unpacked = DnfItemSlot.UnpackBlobMap(blob);
            Assert(unpacked.ContainsKey(0) && unpacked[0].Id == 10030001 && unpacked[0].EnhancementLevel == 15 && unpacked[0].ForgeLevel == 7,
                "DnfItemSlot UnpackBlob item & enhance/forge");
            var seals = unpacked[0].ReadMagicSeals(new Dictionary<int, string> { { 10, "力" }, { 13, "智" } });
            Assert(seals[0].SealId == 10 && seals[0].SealLevel == 50 && seals[3].SealId == 13 && seals[3].SealLevel == 40,
                "DnfItemSlot 4 magic seals roundtrip");

            // Jewel bytes 25..28 check & ClearJewel
            var jewelRaw = new byte[61];
            Array.Copy(packedItem, jewelRaw, 61);
            Buffer.BlockCopy(BitConverter.GetBytes((uint)555666), 0, jewelRaw, 25, 4);
            var jewelSlot = new DnfItemSlot(jewelRaw);
            Assert(jewelSlot.JewelEquId == 555666u, "DnfItemSlot JewelEquId read");
            jewelSlot.ClearJewel();
            Assert(jewelSlot.JewelEquId == 0u && jewelSlot.Id == 10030001, "DnfItemSlot ClearJewel keeps item");
        }

        private static void TestBatchSimplifyAndFileStamp()
        {
            // 批量繁转简（PVF 字符串表用）必须和逐条转结果一样
            var arr = new[] { "攻擊力", "abc", "裝備強化", "", "體力與精神" };
            var expect = new[] { StringHelper.ToSimplifiedChinese(arr[0]), "abc", StringHelper.ToSimplifiedChinese(arr[2]), "", StringHelper.ToSimplifiedChinese(arr[4]) };
            StringHelper.ToSimplifiedChineseInPlace(arr, new List<int> { 0, 2, 3, 4 });
            bool same = true;
            for (int i = 0; i < arr.Length; i++) same &= arr[i] == expect[i];
            Assert(same && arr[0] == "攻击力", "StringHelper.ToSimplifiedChineseInPlace matches per-string conversion");

            // 文件指纹：大小 + 修改时间；FNV 带分隔符，"ab"+"c" 与 "a"+"bc" 不同
            string tmp = Path.Combine(Path.GetTempPath(), "gm_stamp_" + Guid.NewGuid().ToString("N") + ".bin");
            File.WriteAllBytes(tmp, new byte[] { 1, 2, 3 });
            long size, mtime;
            bool ok = FileStamp.TryGet(tmp, out size, out mtime);
            File.Delete(tmp);
            ulong h1 = FileStamp.Fnv(FileStamp.Fnv(FileStamp.FnvOffset, "ab"), "c");
            ulong h2 = FileStamp.Fnv(FileStamp.Fnv(FileStamp.FnvOffset, "a"), "bc");
            Assert(ok && size == 3 && mtime > 0 && h1 != h2 && !FileStamp.TryGet(tmp, out size, out mtime), "FileStamp size/mtime and separated FNV");
        }

        private static void TestDnfEncodingAndLatin1RoundTrip()
        {
            string cn = "测试角色名";
            string mojibake = DnfEncoding.ToMojibake(cn);
            string restored = DnfEncoding.DecodeMixed(mojibake);
            Assert(restored == cn, "DnfEncoding mojibake roundtrip");

            var variants = DnfEncoding.BuildSearchVariants("剑圣");
            Assert(variants.Count >= 2, "DnfEncoding BuildSearchVariants");
        }

        private static void TestQuestBlobRoundTrip()
        {
            byte[] values = new byte[2000];
            values[10] = 1;
            values[500] = 1;
            byte[] blob = QuestService.PackClearQuest(values);
            byte[] back = QuestService.UnpackClearQuest(blob);
            Assert(back.Length == 2000 && back[10] == 1 && back[500] == 1 && back[11] == 0,
                "QuestService Pack/Unpack clear_quest");
        }

        private static void TestRsaTokenGeneration()
        {
            using (var rsa = new RSACryptoServiceProvider(1024))
            {
                byte[] spki = ExportSpkiPublicKeyPem(rsa.ExportParameters(false));
                string pem = "-----BEGIN PUBLIC KEY-----\n" +
                             Convert.ToBase64String(spki, Base64FormattingOptions.InsertLineBreaks) +
                             "\n-----END PUBLIC KEY-----";
                string token = RsaHelper.EncryptTokenWithPublicKey(1800001, pem);
                Assert(!string.IsNullOrEmpty(token), "RsaHelper public PEM encrypt produces token");
            }
        }

        private static void TestDispatcherBasicApis()
        {
            string tmpRoot = Path.Combine(Path.GetTempPath(), "gm_test_root_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpRoot);
            try
            {
                using (var disp = new GmApiDispatcher(tmpRoot))
                {
                    var ping = JObject.Parse(disp.DispatchJson("ping", "[]"));
                    Assert((bool)ping["ok"] && (bool)ping["data"]["pong"], "GmApiDispatcher ping");

                    var info = JObject.Parse(disp.DispatchJson("get_app_info", "[]"));
                    Assert((bool)info["ok"] && (string)info["data"]["author"] == "很大丶1184582324", "GmApiDispatcher get_app_info");

                    var jobs = JObject.Parse(disp.DispatchJson("job_catalog", "[]"));
                    Assert((bool)jobs["ok"] && jobs["data"]["jobs"] != null, "GmApiDispatcher job_catalog");

                    var seals = JObject.Parse(disp.DispatchJson("search_magic_seals", "[\"\", 10]"));
                    Assert((bool)seals["ok"], "GmApiDispatcher search_magic_seals");

                    var wfBlank = JObject.Parse(disp.DispatchJson("welfare_blank_scheme", "[]"));
                    Assert((bool)wfBlank["ok"] && wfBlank["data"]["scheme"] != null, "GmApiDispatcher welfare_blank_scheme");

                    var events = JObject.Parse(disp.DispatchJson("event_list_available", "[]"));
                    Assert((bool)events["ok"], "GmApiDispatcher event_list_available");

                    var formResp = JObject.Parse(disp.DispatchJson("get_db_form", "[]"));
                    Assert((bool)formResp["ok"] && formResp["data"]["connections"] is JArray && ((JArray)formResp["data"]["connections"]).Count >= 1,
                        "GmApiDispatcher get_db_form seeds connections");

                    var saveConn = JObject.Parse(disp.DispatchJson("save_db_connection",
                        "[{\"name\":\"测试服\",\"host\":\"10.0.0.88\",\"port\":3307,\"user\":\"root\",\"password\":\"pwd123\",\"note\":\"备注A\"}]"));
                    Assert((bool)saveConn["ok"] && (string)saveConn["data"]["connection"]["name"] == "测试服" && (int)saveConn["data"]["connection"]["port"] == 3307,
                        "GmApiDispatcher save_db_connection create");

                    string newConnId = (string)saveConn["data"]["connection"]["id"];
                    var updateConn = JObject.Parse(disp.DispatchJson("save_db_connection",
                        "[{\"id\":\"" + newConnId + "\",\"name\":\"测试服改名\",\"host\":\"10.0.0.88\",\"port\":3307,\"user\":\"root\",\"password\":\"pwd123\",\"note\":\"备注B\"}]"));
                    Assert((bool)updateConn["ok"] && (string)updateConn["data"]["connection"]["name"] == "测试服改名",
                        "GmApiDispatcher save_db_connection update");

                    var delConn = JObject.Parse(disp.DispatchJson("delete_db_connection", "[\"" + newConnId + "\"]"));
                    Assert((bool)delConn["ok"] && (bool)delConn["data"]["deleted"],
                        "GmApiDispatcher delete_db_connection");
                }
            }
            finally
            {
                try { Directory.Delete(tmpRoot, true); } catch { }
            }
        }

        private static byte[] MakeBlob(byte[] rawItems)
        {
            byte[] comp = ZlibHelper.Compress(rawItems ?? new byte[0]);
            byte[] outBytes = new byte[4 + comp.Length];
            // 服务端 uncompress_zip 以头 4 字节为解压容量，必须写真实长度
            int len = rawItems != null ? rawItems.Length : 0;
            outBytes[0] = (byte)len; outBytes[1] = (byte)(len >> 8); outBytes[2] = (byte)(len >> 16); outBytes[3] = (byte)(len >> 24);
            Buffer.BlockCopy(comp, 0, outBytes, 4, comp.Length);
            return outBytes;
        }

        private static void TestCrashServiceServerAndCustomRules()
        {
            string tmpRoot = Path.Combine(Path.GetTempPath(), "gm_crash_test_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpRoot);
            try
            {
                var cfg = new ConfigService(tmpRoot);
                var db = new DbService(cfg);
                var pvf = new PvfService(cfg);
                pvf.SetTestItems(new[]
                {
                    new PvfItemEntry { Id = 10001, Name = "测试史诗太刀", Category = "equipment", TypeTag = "[weapon]", ItemType = 1, ItemTypeZh = "武器", StackLimit = 1, Rarity = 4, AttachType = "[sealing]" },
                    new PvfItemEntry { Id = 10002, Name = "测试高级太刀", Category = "equipment", TypeTag = "[weapon]", ItemType = 1, ItemTypeZh = "武器", StackLimit = 1, Rarity = 1, AttachType = "[sealing]" },
                    new PvfItemEntry { Id = 10003, Name = "账号绑定首饰", Category = "equipment", TypeTag = "[ring]", ItemType = 1, ItemTypeZh = "戒指", StackLimit = 1, Rarity = 4, AttachType = "[account]" },
                    new PvfItemEntry { Id = 20001, Name = "测试药水", Category = "stackable", TypeTag = "[waste]", ItemType = 2, ItemTypeZh = "消耗品", StackLimit = 100, Rarity = 0, AttachType = "[free]" },
                    new PvfItemEntry { Id = 30001, Name = "有效宝珠", Category = "stackable", TypeTag = "[enchant waste]", ItemType = 2, ItemTypeZh = "宝珠/附魔消耗", StackLimit = 100, Rarity = 2, AttachType = "[free]" },
                    new PvfItemEntry { Id = 40001, Name = "测试宠物", Category = "equipment", TypeTag = "[creature]", ItemType = 5, ItemTypeZh = "宠物", StackLimit = 1, Rarity = 3, AttachType = "[trade]" },
                    new PvfItemEntry { Id = 40002, Name = "红宠物装备", Category = "equipment", TypeTag = "[artifact red]", ItemType = 6, ItemTypeZh = "红宠物装备", StackLimit = 1, Rarity = 3, AttachType = "[trade]" },
                });
                var chars = new CharService(cfg, db, pvf);
                var backup = new CharBackupService(cfg, db);
                var crash = new CrashService(cfg, db, pvf, chars, backup);

                // Build a 120-slot inventory buffer
                byte[] raw = new byte[120 * DnfItemSlot.SlotByteLength];
                Action<int, DnfItemSlot> putSlot = (idx, s) =>
                {
                    byte[] sb = s.BuildBytes();
                    Buffer.BlockCopy(sb, 0, raw, idx * DnfItemSlot.SlotByteLength, DnfItemSlot.SlotByteLength);
                };

                // Slot 4: Dirty empty byte (Id==0, offset 18 non-zero -> 0x1562)
                raw[4 * DnfItemSlot.SlotByteLength + 18] = 0x55;
                // Slot 10 (equip range 9..56): Rare/Sealing equip with unknown jewel (custom rule, bytes 25..28)
                var jSlot = new DnfItemSlot(new byte[61]) { Id = 10001, Type = 1, NumGrade = 1 };
                byte[] jBytes = BitConverter.GetBytes(999999u);
                Buffer.BlockCopy(jBytes, 0, jSlot.Others20To30, 5, 4);
                putSlot(10, jSlot);
                // Slot 11: Rarity<=1 with SealCnt>0 (server 0x15c2)
                putSlot(11, new DnfItemSlot(new byte[61]) { Id = 10002, Type = 1, NumGrade = 1, SealCnt = 1 });
                // Slot 12: [account] attach with IsSeal=1 (server 0x15e1)
                putSlot(12, new DnfItemSlot(new byte[61]) { Id = 10003, Type = 1, NumGrade = 1, IsSeal = 1 });
                // Slot 13: [waste] misplaced inside equip range 9..56 (server 0x15f8 -> move_slot)
                putSlot(13, new DnfItemSlot(new byte[61]) { Id = 20001, Type = 2, NumGrade = 10 });
                // Slot 58 (consume range 57..104): [waste] over stack limit 500 > 100 (server 0x159e -> cap_qty)
                putSlot(58, new DnfItemSlot(new byte[61]) { Id = 20001, Type = 2, NumGrade = 500 });
                // Slot 60 (consume range): [weapon] misplaced + wrong Type=9 (server 0x15f8 -> move_slot)
                putSlot(60, new DnfItemSlot(new byte[61]) { Id = 10001, Type = 9, NumGrade = 1 });
                // Slot 61: Pet inside inventory (server 0x15b0 -> delete)
                putSlot(61, new DnfItemSlot(new byte[61]) { Id = 40001, Type = 5, NumGrade = 1 });

                var findings = crash.InspectBlob(1, 2, "测试号", "inventory", "背包", MakeBlob(raw));
                Func<int, string, bool> hasAction = (slot, act) =>
                {
                    foreach (var f in findings)
                    {
                        if (StringHelper.AsInt(f["slot"], -9) == slot && StringHelper.AsText(f["action"]) == act)
                            return true;
                    }
                    return false;
                };

                Assert(hasAction(4, "clear_empty"), "CrashService detects dirty empty slot (0x1562)");
                bool slot10Flagged = false;
                foreach (var f in findings) if (StringHelper.AsInt(f["slot"], -9) == 10) slot10Flagged = true;
                Assert(!slot10Flagged, "CrashService no longer flags bytes 25..28 (server _verifyItem does not check them)");
                Assert(hasAction(11, "unseal"), "CrashService detects rarity<=1 SealCnt (0x15c2)");
                Assert(hasAction(12, "unseal"), "CrashService detects [account] sealed item (0x15e1)");
                Assert(hasAction(13, "move_slot"), "CrashService moves misplaced consumable to empty consume slot (0x15f8)");
                Assert(hasAction(58, "cap_qty"), "CrashService caps stackable overflow (0x159e)");
                Assert(hasAction(60, "move_slot"), "CrashService moves misplaced weapon to empty equip slot (0x15f8)");
                Assert(hasAction(61, "delete"), "CrashService flags pet in inventory (0x15b0)");

                // Verify creature blob accepts pet(5) and artifact(6) without false positive
                byte[] creatureRaw = new byte[10 * DnfItemSlot.SlotByteLength];
                byte[] petBytes = new DnfItemSlot(new byte[61]) { Id = 40001, Type = 5, NumGrade = 1 }.BuildBytes();
                byte[] artBytes = new DnfItemSlot(new byte[61]) { Id = 40002, Type = 6, NumGrade = 1 }.BuildBytes();
                Buffer.BlockCopy(petBytes, 0, creatureRaw, 0, 61);
                Buffer.BlockCopy(artBytes, 0, creatureRaw, 61, 61);
                var creatureFindings = crash.InspectBlob(1, 2, "测试号", "creature", "宠物栏", MakeBlob(creatureRaw));
                Assert(creatureFindings.Count == 0, "CrashService accepts pet(5) and artifact(6) in creature blob");

                // Apply fixes and re-inspect inventory
                var actionObjs = new List<JObject>();
                foreach (var f in findings) actionObjs.Add(JObject.FromObject(f));
                int applied;
                byte[] repaired = crash.ApplyActionsToBlob(MakeBlob(raw), actionObjs, out applied);
                var postFindings = crash.InspectBlob(1, 2, "测试号", "inventory", "背包", repaired);
                Assert(repaired != null && applied == findings.Count && postFindings.Count == 0,
                    "CrashService repairs all findings cleanly on re-scan");

                // Verify corrupt compressed blob is detected and reset_blob returns empty
                var badComp = crash.InspectBlob(1, 2, "测试号", "cargo", "仓库", new byte[] { 1, 2, 3, 4, 5, 6, 7 });
                Assert(badComp.Count == 1 && StringHelper.AsText(badComp[0]["action"]) == "reset_blob",
                    "CrashService detects corrupt compressed blob");

                // Verify unaligned decompressed blob is detected and trim_blob aligns length
                byte[] oddRaw = new byte[61 * 2 + 13];
                var oddRes = crash.InspectBlob(1, 2, "测试号", "cargo", "仓库", MakeBlob(oddRaw));
                Assert(oddRes.Count == 1 && StringHelper.AsText(oddRes[0]["action"]) == "trim_blob",
                    "CrashService detects unaligned decompressed length");
                byte[] trimmedBlob = crash.ApplyActionsToBlob(MakeBlob(oddRaw), new[] { JObject.FromObject(oddRes[0]) }, out applied);
                string trimErr;
                byte[] trimmedRaw = DnfItemSlot.TryDecompressBlobRaw(trimmedBlob, out trimErr);
                Assert(trimmedRaw != null && trimmedRaw.Length == 61 * 2, "CrashService trim_blob aligns to 61B boundary");

                // ---- 源码规则：BLOB 头长度小于实际解压长度 → uncompress 失败
                byte[] shortHdr = MakeBlob(new byte[61 * 3]);
                shortHdr[0] = 1; shortHdr[1] = 0;
                var hdrRes = crash.InspectBlob(1, 2, "测试号", "cargo", "仓库", shortHdr);
                Assert(hdrRes.Count == 1 && StringHelper.AsText(hdrRes[0]["action"]) == "repack_blob",
                    "Rules: header shorter than data is a load failure");

                // ---- 源码规则：仓库超过 152 格会覆盖时装数据
                var big = crash.InspectBlob(1, 2, "测试号", "cargo", "仓库", MakeBlob(new byte[61 * 160]));
                Assert(big.Count == 1 && StringHelper.AsText(big[0]["action"]) == "trim_blob" &&
                       StringHelper.AsInt(big[0]["fix_param"]) == 152, "Rules: cargo overflow > 152 slots");

                // ---- 源码规则：inventory_capacity 只能是 0/8/16
                byte[] capRaw = new byte[61 * 20];
                byte[] w = new DnfItemSlot(new byte[61]) { Id = 10001, Type = 1, NumGrade = 1 }.BuildBytes();
                Buffer.BlockCopy(w, 0, capRaw, 9 * 61, 61);
                var capRes = crash.InspectBlob(1, 2, "测试号", "inventory", "背包", MakeBlob(capRaw), 5);
                Assert(capRes.Count == 1 && StringHelper.AsText(capRes[0]["action"]) == "fix_capacity",
                    "Rules: invalid inventory_capacity reported once");
                Assert(ServerItemRules.GetSlotItemType(40, 0) == 1 && ServerItemRules.GetSlotItemType(41, 0) == 11 &&
                       ServerItemRules.GetSlotItemType(56, 16) == 1 && ServerItemRules.GetSlotItemType(300, 8) == 9,
                    "Rules: CSlotBoundChecker ranges follow capacity");

                // ---- 源码规则：扩展穿戴有 4 字节前缀，穿戴位禁止可堆叠
                byte[] exp = new byte[4 + 61 * 2];
                byte[] pot = new DnfItemSlot(new byte[61]) { Id = 20001, Type = 2, NumGrade = 1 }.BuildBytes();
                Buffer.BlockCopy(pot, 0, exp, 4 + 61, 61);
                var expRes = crash.InspectBlob(1, 2, "测试号", "expand_equipslot", "扩展穿戴", MakeBlob(exp));
                Assert(expRes.Count == 1 && StringHelper.AsInt(expRes[0]["slot"]) == 1 &&
                       StringHelper.AsInt(expRes[0]["code"]) == 0x1582, "Rules: expand_equipslot prefix + stackable 0x1582");
                byte[] expFixed = crash.ApplyActionsToBlob(MakeBlob(exp), new[] { JObject.FromObject(expRes[0]) }, out applied, "expand_equipslot");
                Assert(crash.InspectBlob(1, 2, "测试号", "expand_equipslot", "扩展穿戴", expFixed).Count == 0,
                    "Rules: expand_equipslot repair keeps 4-byte prefix");

                // ---- 源码规则：数量 0 合法（服务端只拒绝 > 上限 或 < 0）
                byte[] zeroRaw = new byte[61 * 60];
                byte[] z = new DnfItemSlot(new byte[61]) { Id = 20001, Type = 2, NumGrade = 0 }.BuildBytes();
                Buffer.BlockCopy(z, 0, zeroRaw, 57 * 61, 61);
                Assert(crash.InspectBlob(1, 2, "测试号", "inventory", "背包", MakeBlob(zeroRaw)).Count == 0,
                    "Rules: stack count 0 is accepted by server");
            }
            finally
            {
                try { Directory.Delete(tmpRoot, true); } catch { }
            }
        }

        private static void TestPvfCatalogAndMailPayload()
        {
            string tmpRoot = Path.Combine(Path.GetTempPath(), "gm_pvf_test_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpRoot);
            try
            {
                var cfg = new ConfigService(tmpRoot);
                var db = new DbService(cfg);
                var pvf = new PvfService(cfg);

                // Test legacy cache normalization (old IsAvatar=10->8, Expert=8->10, Pet=7->5)
                pvf.SetTestItems(new[]
                {
                    new PvfItemEntry { Id = 101, Name = "龙跃武器", Category = "", TypeTag = "", ItemType = 1, ItemTypeZh = "武器", MinLevel = 85, Rarity = 4, UsableJobs = "[swordman]", StackLimit = 1 },
                    new PvfItemEntry { Id = 102, Name = "旧缓存时装", Category = "", ItemType = 10, ItemTypeZh = "帽子装扮", IsAvatar = true, Rarity = 2, StackLimit = 1 },
                    new PvfItemEntry { Id = 103, Name = "旧缓存副职材料", Category = "", ItemType = 8, ItemTypeZh = "副职业材料", StackLimit = 1000, Rarity = 1 },
                    new PvfItemEntry { Id = 104, Name = "旧缓存宠物", Category = "", ItemType = 7, ItemTypeZh = "宠物", StackLimit = 1, Rarity = 3 },
                    new PvfItemEntry { Id = 105, Name = "魔力果汁", Category = "stackable", TypeTag = "[waste]", ItemType = 2, ItemTypeZh = "消耗品", MinLevel = 10, Rarity = 1, StackLimit = 1000 },
                });

                PvfItemEntry av, ex, pet;
                pvf.TryGetItem(102, out av);
                pvf.TryGetItem(103, out ex);
                pvf.TryGetItem(104, out pet);
                Assert(av.ItemType == 8, "PvfService migrates legacy avatar ItemType 10 -> 8");
                Assert(ex.ItemType == 10, "PvfService migrates legacy expert material ItemType 8 -> 10");
                Assert(pet.ItemType == 5, "PvfService migrates legacy equ creature ItemType 7 -> 5");

                var qAll = pvf.QueryCatalog(new JObject());
                Assert(StringHelper.AsInt(qAll["total"]) == 5, "PvfService.QueryCatalog all count");
                var qWp = pvf.QueryCatalog(new JObject { { "category", "equ_weapon" }, { "min_level", 80 }, { "rarity", 4 }, { "job", "swordman" } });
                Assert(StringHelper.AsInt(qWp["total"]) == 1, "PvfService.QueryCatalog filtered weapon count");

                var chars = new CharService(cfg, db, pvf);
                var mail = new MailService(cfg, db, pvf, chars);
                var nPet = mail.NormalizeItemPayload(new JObject { { "item_id", 104 }, { "num", 1 }, { "mail_type", "普通邮件" }, { "endurance", 45 } });
                Assert(StringHelper.AsText(nPet["mail_type"]) == "creature" && StringHelper.AsInt(nPet["durability"]) == 45,
                    "MailService infers creature type & accepts endurance fallback");
                var nAv = mail.NormalizeItemPayload(new JObject { { "item_id", 102 }, { "mail_type", "时装邮件" } });
                Assert(StringHelper.AsText(nAv["mail_type"]) == "avatar", "MailService normalizes Chinese avatar mail type");
            }
            finally
            {
                try { Directory.Delete(tmpRoot, true); } catch { }
            }
        }

        private sealed class FakeUiBridge : IUiDialogBridge
        {
            public bool TopMostState;
            public string PickOpenFile(string filter, string title) => "";
            public string[] PickOpenFiles(string filter, string title) => new string[0];
            public string PickSaveFile(string filter, string defaultFileName, string title) => "";
            public string PickFolder(string description) => "";
            public bool GetTopMost() => TopMostState;
            public bool SetTopMost(bool topMost)
            {
                TopMostState = topMost;
                return TopMostState;
            }
            public bool ShowLauncher(bool show) => true;
            public void Broadcast(string evt, string origin) { }
        }

        private static void TestLauncherCopyPvfAndTopMostBridge()
        {
            string tmpRoot = Path.Combine(Path.GetTempPath(), "gm_launcher_test_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpRoot);
            try
            {
                string clientDir = Path.Combine(tmpRoot, "client");
                Directory.CreateDirectory(clientDir);
                string fakeExe = Path.Combine(clientDir, "DNF.exe");
                File.WriteAllText(fakeExe, "MZ");

                string srcPvf = Path.Combine(tmpRoot, "source.pvf");
                File.WriteAllText(srcPvf, "PVF_TEST_CONTENT_12345");

                using (var disp = new GmApiDispatcher(tmpRoot))
                {
                    var bridge = new FakeUiBridge();
                    disp.UiBridge = bridge;

                    var rGet = (Dictionary<string, object>)disp.Dispatch("window_get_topmost", new JArray());
                    Assert(!StringHelper.AsBool(rGet["topmost"]), "window_get_topmost initially false");

                    var rSet = (Dictionary<string, object>)disp.Dispatch("window_set_topmost", new JArray(true));
                    Assert(StringHelper.AsBool(rSet["topmost"]) && bridge.TopMostState, "window_set_topmost sets true");

                    var rToggle = (Dictionary<string, object>)disp.Dispatch("window_set_topmost", new JArray());
                    Assert(!StringHelper.AsBool(rToggle["topmost"]) && !bridge.TopMostState, "window_set_topmost toggles false");

                    disp.Dispatch("launcher_save_settings", new JArray(new JObject
                    {
                        { "server_address", "192.168.200.131" },
                        { "client_dir", clientDir },
                        { "pvf_source_path", srcPvf }
                    }));
                    var s = (Dictionary<string, object>)disp.Dispatch("launcher_get_settings", new JArray());
                    Assert(StringHelper.AsText(s["server_address"]) == "192.168.200.131", "LauncherService saves/loads server_address");

                    var copyRes = (Dictionary<string, object>)disp.Dispatch("launcher_copy_pvf", new JArray(new JObject()));
                    string dstPvf = Path.Combine(clientDir, "Script.pvf");
                    Assert(StringHelper.AsBool(copyRes["ok"]) && File.Exists(dstPvf) && File.ReadAllText(dstPvf) == "PVF_TEST_CONTENT_12345",
                        "launcher_copy_pvf copies source PVF to client Script.pvf");
                    Assert(StringHelper.AsText(s["client_path"]) == fakeExe, "client_dir resolves DNF.exe");

                    var again = (Dictionary<string, object>)disp.Dispatch("launcher_copy_pvf", new JArray(new JObject()));
                    Assert(!StringHelper.AsBool(again["copied"]), "launcher_copy_pvf skips when MD5 matches");

                    File.WriteAllText(srcPvf, "PVF_TEST_CONTENT_67890");
                    var third = (Dictionary<string, object>)disp.Dispatch("launcher_copy_pvf", new JArray(new JObject()));
                    Assert(StringHelper.AsBool(third["copied"]) && File.ReadAllText(dstPvf) == "PVF_TEST_CONTENT_67890",
                        "launcher_copy_pvf overwrites when content differs");

                    // PVF 目录：列出所有 .pvf，默认 Script.pvf；选 111.pvf 复制过去也叫 Script.pvf；历史记录
                    string pvfDir = Path.Combine(tmpRoot, "pvfs");
                    Directory.CreateDirectory(pvfDir);
                    File.WriteAllText(Path.Combine(pvfDir, "Script.pvf"), "DIR_SCRIPT");
                    File.WriteAllText(Path.Combine(pvfDir, "111.pvf"), "DIR_111");
                    File.WriteAllText(Path.Combine(pvfDir, "note.txt"), "x");
                    disp.Dispatch("launcher_save_settings", new JArray(new JObject { { "pvf_dir", pvfDir }, { "pvf_source_path", "" } }));
                    var list = (Dictionary<string, object>)disp.Dispatch("launcher_list_pvf", new JArray(pvfDir));
                    var files = (System.Collections.IList)list["files"];
                    Assert(files.Count == 2 && StringHelper.AsText(list["selected"]).EndsWith("Script.pvf"), "launcher_list_pvf lists .pvf only, defaults to Script.pvf");
                    var cDef = (Dictionary<string, object>)disp.Dispatch("launcher_copy_pvf", new JArray(new JObject()));
                    Assert(File.ReadAllText(dstPvf) == "DIR_SCRIPT", "copy with only pvf_dir uses its Script.pvf");
                    string p111 = Path.Combine(pvfDir, "111.pvf");
                    disp.Dispatch("launcher_save_settings", new JArray(new JObject { { "pvf_dir", pvfDir }, { "pvf_source_path", p111 } }));
                    var c111 = (Dictionary<string, object>)disp.Dispatch("launcher_copy_pvf", new JArray(new JObject()));
                    Assert(File.ReadAllText(dstPvf) == "DIR_111" && !File.Exists(Path.Combine(clientDir, "111.pvf")), "selected 111.pvf is copied as client Script.pvf");
                    var hist = (System.Collections.IList)((Dictionary<string, object>)disp.Dispatch("launcher_get_settings", new JArray()))["pvf_history"];
                    Assert(hist.Count >= 2 && StringHelper.AsText(hist[0]) == p111, "pvf_history keeps recent picks, newest first");
                    File.Delete(p111);
                    bool threw = false;
                    try { disp.Dispatch("launcher_copy_pvf", new JArray(new JObject())); } catch (Exception) { threw = true; }
                    Assert(threw && File.ReadAllText(dstPvf) == "DIR_111", "missing selected PVF errors instead of silently copying another");
                }
            }
            finally
            {
                try { Directory.Delete(tmpRoot, true); } catch { }
            }
        }

        private static byte[] SubArray(byte[] src, int start, int len)
        {
            var r = new byte[len];
            Array.Copy(src, start, r, 0, len);
            return r;
        }

        private static void WriteGz(string path, byte[] data)
        {
            using (var fs = File.Create(path))
            using (var gz = new System.IO.Compression.GZipStream(fs, System.IO.Compression.CompressionMode.Compress))
                gz.Write(data, 0, data.Length);
        }

        private static void TestBackupStreamingAndCharBackupCloneApis()
        {
            string tmpRoot = Path.Combine(Path.GetTempPath(), "gm_bak_test_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpRoot);
            try
            {
                // 1. mysqldump 输出计数：括号/引号/转义在字符串里不能算元组
                string dump =
                    "-- MySQL dump 10.13\n" +
                    "/*!40101 SET NAMES binary */;\n" +
                    "CREATE TABLE `charac_info` (\n  `charac_no` int(11)\n);\n" +
                    "CREATE TABLE `empty_t` (\n  `a` int\n);\n" +
                    "INSERT INTO `charac_info` VALUES (1,'a(b),c'),(2,'it\\'s (x)'),(3,0x2829);\n" +
                    "INSERT INTO `charac_info` VALUES (4,'\\\\'),(5,NULL);\n" +
                    "-- Dump completed on 2026-12-05 23:25:28\n";
                var bytes = System.Text.Encoding.UTF8.GetBytes(dump);
                var cnt = new BackupService.DumpCounter();
                for (int i = 0; i < bytes.Length; i += 7) cnt.Feed(SubArray(bytes, i, Math.Min(7, bytes.Length - i)), Math.Min(7, bytes.Length - i));
                Assert(cnt.Tables.Count == 2 && cnt.Tables["charac_info"] == 5 && cnt.Tables["empty_t"] == 0 && cnt.EndsCompleted,
                    "BackupService DumpCounter counts tuples and end marker");

                string good = Path.Combine(tmpRoot, "taiwan_cain.sql.gz");
                WriteGz(good, bytes);
                var chk = BackupService.InspectData(good);
                Assert(chk.Complete && chk.Rows == 5 && chk.Tables == 2, "BackupService InspectData accepts finished dump");

                string cut = Path.Combine(tmpRoot, "cut.sql.gz");
                WriteGz(cut, System.Text.Encoding.UTF8.GetBytes(dump.Substring(0, dump.IndexOf("-- Dump completed"))));
                Assert(!BackupService.InspectData(cut).Complete, "BackupService InspectData flags dump without end marker");

                // 2. backup_verify 需要元数据
                using (var disp = new GmApiDispatcher(tmpRoot))
                {
                    var res = JObject.Parse(disp.DispatchJson("backup_verify", "[\"" + good.Replace("\\", "\\\\") + "\"]"));
                    Assert((bool)res["ok"] && !(bool)res["data"]["ok"] && (long)res["data"]["rows"] == 5,
                        "backup_verify reports rows and missing metadata");
                }

                // 3. CharBackup archive inspection
                string charZip = Path.Combine(tmpRoot, "101_TestHero_20261117_120000.zip");
                var archive = new CharBackupService.BackupArchive
                {
                    FormatVersion = 2,
                    SourceCno = 101,
                    SourceUid = 88,
                    SourceName = "TestHero",
                    SourceLev = 85,
                    SourceJob = "鬼剑士-剑魂",
                    CreatedAt = "2026-11-17 12:00:00",
                    Tables = new List<CharBackupService.BackedTableData>
                    {
                        new CharBackupService.BackedTableData
                        {
                            Key = "taiwan_cain.charac_info",
                            Db = "taiwan_cain",
                            Table = "charac_info",
                            KeyCol = "charac_no",
                            Columns = new List<string> { "charac_no", "charac_name" },
                            Rows = new List<List<CharBackupService.CellValue>>(),
                        },
                    },
                };
                ZipHelper.CreateSingleFileZip(charZip, "backup.json", Encoding.UTF8.GetBytes(Newtonsoft.Json.JsonConvert.SerializeObject(archive)));

                using (var disp = new GmApiDispatcher(tmpRoot))
                {
                    var insp = JObject.Parse(disp.DispatchJson("char_backup_inspect", "[\"" + charZip.Replace("\\", "\\\\") + "\"]"));
                    Assert((bool)insp["ok"] && (string)insp["data"]["source_name"] == "TestHero" && (int)insp["data"]["source_lev"] == 85,
                        "char_backup_inspect reads character backup metadata");

                    var setDet = JObject.Parse(disp.DispatchJson("set_pvf_load_detail", "[false]"));
                    Assert((bool)setDet["ok"] && !(bool)setDet["data"]["load_detail"], "set_pvf_load_detail persists toggle");

                    var impStat = JObject.Parse(disp.DispatchJson("import_pvf_status", "[]"));
                    Assert((bool)impStat["ok"] && !(bool)impStat["data"]["running"], "import_pvf_status returns idle job snapshot");

                    disp.Pvf.SetTestItems(new[]
                    {
                        new PvfItemEntry { Id = 1001, Name = "测试太刀", Category = "equipment", ItemType = 1, ItemTypeZh = "武器", Rarity = 4, MinLevel = 85, StackLimit = 1, TypeTag = "[weapon]" },
                        new PvfItemEntry { Id = 2001, Name = "测试药剂", Category = "stackable", ItemType = 2, ItemTypeZh = "消耗品", Rarity = 1, MinLevel = 1, StackLimit = 100, TypeTag = "[waste]" },
                    });
                    string csvPath = Path.Combine(tmpRoot, "pvf_export.csv");
                    var csvRes = disp.Pvf.ExportCsv("equipment", csvPath);
                    Assert(StringHelper.AsBool(csvRes["ok"]) && StringHelper.AsInt(csvRes["rows"]) == 1 && File.Exists(csvPath),
                        "PvfService ExportCsv exports filtered equipment CSV");

                    disp.Index.SetTestData(
                        new[]
                        {
                            new IndexedCharMeta { Cno = 101, Uid = 1, Name = "玩家A", Account = "acc1" },
                            new IndexedCharMeta { Cno = 102, Uid = 2, Name = "玩家B", Account = "acc2" },
                        },
                        new[]
                        {
                            new IndexedItemOccurrence { Uid = 1, Cno = 101, ItemId = 2001, Qty = 50, Loc = "inventory", Slot = 10, Part = "消耗品" },
                            new IndexedItemOccurrence { Uid = 1, Cno = 101, ItemId = 2001, Qty = 30, Loc = "cargo", Slot = 2, Part = "仓库" },
                            new IndexedItemOccurrence { Uid = 2, Cno = 102, ItemId = 1001, Qty = 1, Loc = "equipslot", Slot = 0, Part = "穿戴栏" },
                            new IndexedItemOccurrence { Uid = 2, Cno = 102, ItemId = 2001, Qty = 200, Loc = "mail", Slot = 99, Part = "邮件" },
                        });
                    var rankRes = disp.Search.SearchItem(0, null, 0, 1, 2, "qty", "descending");
                    var rankRows = rankRes["rows"] as List<Dictionary<string, object>>;
                    Assert(StringHelper.AsBool(rankRes["all_items"]) &&
                           StringHelper.AsInt(rankRes["total"]) == 3 &&
                           StringHelper.AsInt(rankRes["page_count"]) == 2 &&
                           rankRows != null && rankRows.Count == 2 &&
                           StringHelper.AsInt(rankRows[0]["cno"]) == 102 &&
                           StringHelper.AsLong(rankRows[0]["qty"]) == 200 &&
                           StringHelper.AsLong(rankRows[1]["qty"]) == 80,
                        "SearchService all-items default ranking groups, sorts by qty desc, and paginates");
                }
            }
            finally
            {
                try { Directory.Delete(tmpRoot, true); } catch { }
            }
        }

        // Minimal X.509 SubjectPublicKeyInfo DER builder for RSA test
        private static byte[] ExportSpkiPublicKeyPem(RSAParameters p)
        {
            byte[] mod = EnsurePositiveDerInt(p.Modulus);
            byte[] exp = EnsurePositiveDerInt(p.Exponent);

            var rsaSeq = new List<byte>();
            AppendDerInt(rsaSeq, mod);
            AppendDerInt(rsaSeq, exp);
            byte[] rsaSeqDer = WrapSequence(rsaSeq.ToArray());

            byte[] bitString = new byte[1 + rsaSeqDer.Length];
            bitString[0] = 0;
            Buffer.BlockCopy(rsaSeqDer, 0, bitString, 1, rsaSeqDer.Length);

            // rsaEncryption OID 1.2.840.113549.1.1.1 + NULL
            byte[] algId = { 0x30, 0x0D, 0x06, 0x09, 0x2A, 0x86, 0x48, 0x86, 0xF7, 0x0D, 0x01, 0x01, 0x01, 0x05, 0x00 };
            var inner = new List<byte>();
            inner.AddRange(algId);
            inner.Add(0x03);
            AppendDerLength(inner, bitString.Length);
            inner.AddRange(bitString);
            return WrapSequence(inner.ToArray());
        }

        private static byte[] EnsurePositiveDerInt(byte[] b)
        {
            if (b.Length > 0 && (b[0] & 0x80) != 0)
            {
                byte[] res = new byte[b.Length + 1];
                Buffer.BlockCopy(b, 0, res, 1, b.Length);
                return res;
            }
            return b;
        }

        private static void AppendDerInt(List<byte> dst, byte[] val)
        {
            dst.Add(0x02);
            AppendDerLength(dst, val.Length);
            dst.AddRange(val);
        }

        private static byte[] WrapSequence(byte[] body)
        {
            var res = new List<byte>();
            res.Add(0x30);
            AppendDerLength(res, body.Length);
            res.AddRange(body);
            return res.ToArray();
        }

        private static void AppendDerLength(List<byte> dst, int len)
        {
            if (len < 128) dst.Add((byte)len);
            else if (len < 256) { dst.Add(0x81); dst.Add((byte)len); }
            else { dst.Add(0x82); dst.Add((byte)(len >> 8)); dst.Add((byte)(len & 0xFF)); }
        }
    }
}
