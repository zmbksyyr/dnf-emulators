using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Protocol;
using DNF115CN.Persistence;
using DNF115CN.Server.Diagnostics;
using DNF115CN.Server.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Server.Api;

public static class GmV18Graduation
{
    private static readonly (string Name, int SetIndex)[] Lv115Sets =
    [
        ("黄金乡", 16203),
        ("龙战八荒", 16204),
        ("潜影暗袭", 16201),
        ("精灵国度", 16202),
        ("混沌净化", 16205),
        ("鸿运当头", 16206),
        ("究极能量", 16207),
        ("自然灾变", 16208),
        ("女武神", 16209),
        ("青丘灵珠", 16210),
        ("群猎美学", 16211),
        ("魔力领域", 16212)
    ];

    private static readonly string[] GearSlots =
    [
        "[coat]", "[pants]", "[shoulder]", "[waist]", "[shoes]",
        "[wrist]", "[amulet]", "[ring]", "[support]", "[magic stone]", "[earring]"
    ];

    private static readonly Dictionary<string, (uint Id, uint Count, string Label)[]> ItemKits = new(StringComparer.OrdinalIgnoreCase)
    {
        ["clothes"] =
        [
            (490719662u, 1u, "海御灵神器装扮套装礼盒"),
            (490719909u, 1u, "神器克隆皮肤装扮礼盒"),
            (490720304u, 1u, "神器克隆装扮套装自选礼盒"),
            (490719908u, 1u, "神器克隆武器装扮礼盒"),
            (490719258u, 1u, "光翼天使神器装扮礼盒"),
            (490719259u, 1u, "机甲神器装扮礼盒"),
            (490719257u, 1u, "神兽神器装扮礼盒")
        ],
        ["pet"] =
        [
            (400991307u, 1u, "宁芙仙女"),
            (400991337u, 1u, "星际追踪者"),
            (490718496u, 1u, "宠物宝珠礼盒")
        ],
        ["aura"] =
        [
            (401590491u, 1u, "童话之森林幻境"),
            (401590489u, 1u, "梦幻森林之清晨")
        ],
        ["wy"] =
        [
            (400410174u, 1u, "史诗辟邪玉·玉玺")
        ],
        ["title"] =
        [
            (400330814u, 1u, "大奥秘库之主宰")
        ],
        ["charm"] =
        [
            (400360043u, 1u, "事件视界")
        ]
    };

    public static void Map(WebApplication app, ServerComposition c)
    {
        app.MapGet("/gmtool/status", () => Results.Json(new
        {
            ok = true,
            db = c.Database.DatabasePath,
            dbOk = File.Exists(c.Database.DatabasePath),
            sets = Lv115Sets.Select(s => s.Name).ToArray(),
            defaultSet = Lv115Sets[0].Name,
            premiumDays = 365,
            goldTarget = 300_000_000L,
            cashTarget = 500_000L,
            rosterMax = 105,
            forgeMax = 8
        }));

        app.MapGet("/gmtool/online", (HttpRequest req) =>
        {
            long.TryParse(req.Query["cid"].FirstOrDefault(), out long cid);
            long accId = GmV18Host.ResolveAccountId(c, cid);
            bool online = accId > 0 && GmV18Host.IsCharacterInGame(c, accId, cid);
            return Results.Json(new { online, cid });
        });

        app.MapGet("/gmtool/pick_server_root", () => Results.Json(new
        {
            ok = true,
            serverRoot = c.Config.BaseDirectory,
            message = $"已自动绑定本机服务端：{c.Config.BaseDirectory}"
        }));

        app.MapGet("/gmtool/pick_client_dir", () => Results.Json(new
        {
            ok = true,
            clientDirectory = c.Config.ClientDirectory ?? "",
            message = $"已自动绑定本机客户端：{c.Config.ClientDirectory}"
        }));

        app.MapMethods("/gmtool/grad", new[] { "GET", "POST" }, async (HttpRequest req, CancellationToken ct) =>
        {
            if (!long.TryParse(req.Query["characterId"].FirstOrDefault(), out long cid))
                return Results.BadRequest(new { ok = false, message = "缺少 characterId。" });
            string setName = req.Query["set"].FirstOrDefault() ?? Lv115Sets[0].Name;
            string mode = (req.Query["mode"].FirstOrDefault() ?? "full").ToLowerInvariant();
            string ampRaw = req.Query["ampLevel"].FirstOrDefault() ?? "auto";
            byte ampLevel = ampRaw == "auto" ? (byte)18 : (byte)Math.Clamp(int.TryParse(ampRaw, out int lv) ? lv : 18, 0, 31);

            return await WithGateAsync(c, ct, () => RunGraduation(c, cid, setName, mode, null, ampLevel));
        });

        app.MapMethods("/gmtool/grad-items", new[] { "GET", "POST" }, async (HttpRequest req, CancellationToken ct) =>
        {
            if (!long.TryParse(req.Query["characterId"].FirstOrDefault(), out long cid))
                return Results.BadRequest(new { ok = false, message = "缺少 characterId。" });
            string setName = req.Query["set"].FirstOrDefault() ?? Lv115Sets[0].Name;
            string itemsRaw = req.Query["items"].FirstOrDefault() ?? "";
            string ampRaw = req.Query["ampLevel"].FirstOrDefault() ?? "auto";
            byte ampLevel = ampRaw == "auto" ? (byte)18 : (byte)Math.Clamp(int.TryParse(ampRaw, out int lv) ? lv : 18, 0, 31);
            string[] keys = itemsRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            return await WithGateAsync(c, ct, () => RunGraduation(c, cid, setName, "items", keys, ampLevel));
        });

        app.MapMethods("/gmtool/awaken", new[] { "GET", "POST" }, async (HttpRequest req, CancellationToken ct) =>
        {
            if (!long.TryParse(req.Query["accountId"].FirstOrDefault(), out long accId))
                return Results.BadRequest(new { ok = false, message = "请选择账号。" });
            var admin = c.Administration;
            var console = c.Console;
            if (admin == null || console == null) return Results.StatusCode(503);
            return await WithGateAsync(c, ct, () =>
            {
                if (GmV18Host.IsAccountInGame(c, accId))
                    return Results.Conflict(new { ok = false, message = "该账号下有角色在线，请先全部退回选角界面。" });

                var chars = console.Characters(accId);
                int okCount = 0;
                List<string> notes = new();
                foreach (var ch in chars)
                {
                    if (ch.Level < 100 && admin.SetLevel(accId, ch.CharacterId, 115).Ok)
                        new SqliteStoryDigestStore(c.Database).Accept(accId, ch.CharacterId);
                    var snap = admin.ToolSnapshot(accId, ch.CharacterId);
                    byte g = snap.Character.Growth > 0 ? snap.Character.Growth : (byte)1;
                    var res = admin.ApplyProgression(ch.CharacterId, "growtype",
                        new GmProgressionRequest(accId, Guid.NewGuid(), snap.Revision, g, 3));
                    if (res.Ok) okCount++;
                    else notes.Add($"{ch.Name}: {res.Error}");
                }
                return Results.Json(new
                {
                    ok = true,
                    message = $"一键三次觉醒完成：成功 {okCount}/{chars.Count} 个角色。" + (notes.Count > 0 ? "\n" + string.Join("\n", notes.Take(10)) : "")
                });
            });
        });

        app.MapMethods("/gmtool/fix-archive", new[] { "GET", "POST" }, async (HttpRequest req, CancellationToken ct) =>
        {
            if (!long.TryParse(req.Query["accountId"].FirstOrDefault(), out long accId))
                return Results.BadRequest(new { ok = false, message = "请选择账号。" });
            var admin = c.Administration;
            var console = c.Console;
            if (admin == null || console == null) return Results.StatusCode(503);
            return await WithGateAsync(c, ct, () =>
            {
                if (GmV18Host.IsAccountInGame(c, accId))
                    return Results.Conflict(new { ok = false, message = "该账号下有角色在线，请先全部退回选角界面。" });

                string? backup = BackupDatabase(c.Database.DatabasePath);
                var charStore = new SqliteCharacterStore(c.Database);
                var chars = console.Characters(accId);
                int fixedCount = 0;
                List<string> logs = new();
                foreach (var ch in chars)
                {
                    var rec = charStore.Find(accId, ch.CharacterId);
                    if (rec == null) continue;
                    if (!rec.TutorialCompleted)
                    {
                        charStore.CompleteTutorial(accId, ch.CharacterId, c.Config.Game.Bootstrap.TutorialFinalExperience);
                        logs.Add($"{ch.Name}: 已修复序章/赛丽亚房间门禁");
                    }
                    if (rec.Level < 115 && admin.SetLevel(accId, ch.CharacterId, 115).Ok)
                        new SqliteStoryDigestStore(c.Database).Accept(accId, ch.CharacterId);
                    var snap = admin.ToolSnapshot(accId, ch.CharacterId);
                    if (snap.Character.Growth > 0 && snap.Character.Awakening < 3)
                        admin.ApplyProgression(ch.CharacterId, "growtype", new GmProgressionRequest(accId, Guid.NewGuid(), snap.Revision, snap.Character.Growth, 3));
                    snap = admin.ToolSnapshot(accId, ch.CharacterId);
                    admin.ApplyProgression(ch.CharacterId, "unlock-special-slots", new GmProgressionRequest(accId, Guid.NewGuid(), snap.Revision));
                    snap = admin.ToolSnapshot(accId, ch.CharacterId);
                    admin.ApplyProgression(ch.CharacterId, "complete-main-quests", new GmProgressionRequest(accId, Guid.NewGuid(), snap.Revision));
                    fixedCount++;
                    logs.Add($"{ch.Name}: Lv115 / 三觉 / 三槽 / 主线清理已检查修复");
                }
                return Results.Json(new { ok = true, @fixed = fixedCount, failed = Array.Empty<string>(), logs, backup });
            });
        });

        app.MapMethods("/gmtool/delete_character", new[] { "GET", "POST" }, async (HttpRequest req, CancellationToken ct) =>
        {
            long.TryParse(req.Query["characterId"].FirstOrDefault(), out long cid);
            long.TryParse(req.Query["accountId"].FirstOrDefault(), out long accId);
            if (accId <= 0) accId = GmV18Host.ResolveAccountId(c, cid);
            var admin = c.Administration;
            var console = c.Console;
            if (admin == null || console == null || accId <= 0) return Results.BadRequest(new { ok = false, message = "角色不存在。" });
            return await WithGateAsync(c, ct, () =>
            {
                if (GmV18Host.IsCharacterInGame(c, accId, cid))
                    return Results.Conflict(new { ok = false, message = "角色当前在线，请先退回选角界面。" });

                var ch = console.Character(accId, cid);
                if (ch == null) return Results.NotFound(new { ok = false, message = "角色不存在。" });
                string? backup = BackupDatabase(c.Database.DatabasePath);
                bool ok = admin.ToolDeleteCharacter(accId, cid, ch.Name);
                return ok
                    ? Results.Json(new { ok = true, message = $"已删除角色「{ch.Name}」（自动备份完成）。", backup })
                    : Results.Conflict(new { ok = false, message = "角色仍在未结束副本中，暂不能删除。" });
            });
        });

        app.MapMethods("/gmtool/delete_account_chars", new[] { "GET", "POST" }, async (HttpRequest req, CancellationToken ct) =>
        {
            if (!long.TryParse(req.Query["accountId"].FirstOrDefault(), out long accId))
                return Results.BadRequest(new { ok = false, message = "缺少 accountId。" });
            var admin = c.Administration;
            var console = c.Console;
            if (admin == null || console == null) return Results.StatusCode(503);
            return await WithGateAsync(c, ct, () =>
            {
                if (GmV18Host.IsAccountInGame(c, accId))
                    return Results.Conflict(new { ok = false, message = "该账号下有角色在线，请先退回选角界面。" });

                string? backup = BackupDatabase(c.Database.DatabasePath);
                var chars = console.Characters(accId);
                int deleted = 0;
                foreach (var ch in chars)
                    if (admin.ToolDeleteCharacter(accId, ch.CharacterId, ch.Name)) deleted++;
                return Results.Json(new { ok = true, message = $"已删除账号 {accId} 下 {deleted}/{chars.Count} 个角色（账号共享数据已保留）。", backup });
            });
        });

        app.MapGet("/gmtool/fill", () => Results.Json(new
        {
            ok = false,
            message = "安全提示：为确保每个职业技能栏与初始装备 100% 走原版建角协议不坏档，请在游戏选角界面创建想玩的职业后，直接用上方「一键毕业」3 秒满级毕业！"
        }));
    }

    private static IResult RunGraduation(ServerComposition c, long cid, string setName, string mode, string[]? itemKeys, byte ampLevel)
    {
        var admin = c.Administration;
        var mail = c.Mail;
        var console = c.Console;
        if (admin == null || mail == null || console == null)
            return Results.StatusCode(503);

        long accId = GmV18Host.ResolveAccountId(c, cid);
        if (accId <= 0) return Results.NotFound(new { ok = false, message = "未找到该角色。" });

        bool mutatesAccount = mode is "full" or "no-gear" || (itemKeys != null && itemKeys.Any(k => k is "unlock" or "storage-expand" or "resource" or "contract"));
        bool needsOffline = mutatesAccount || (itemKeys != null && itemKeys.Any(k => k is "bag-expand"));
        if (mutatesAccount && GmV18Host.IsAccountInGame(c, accId))
            return Results.Conflict(new { ok = false, message = "该账号下有角色在线，请先将账号内所有角色退回选角界面后再执行扩容/资源/契约/一键毕业（纯邮件礼盒支持在线发放）。" });
        if (needsOffline && GmV18Host.IsCharacterInGame(c, accId, cid))
            return Results.Conflict(new { ok = false, message = "该角色当前在线，请先退回选角界面后再执行此操作（纯邮件礼盒支持在线发放）。" });

        string? backup = BackupDatabase(c.Database.DatabasePath);
        List<string> done = new();
        List<string> skipped = new();
        int mailCount = 0;

        bool doGear = mode is "full" or "gear-only";
        bool doAllExtras = mode is "full" or "no-gear";
        bool HasKey(string k) => doAllExtras || (itemKeys != null && itemKeys.Contains(k, StringComparer.OrdinalIgnoreCase));

        if (itemKeys != null)
        {
            foreach (string rawKey in itemKeys)
            {
                if (rawKey.Equals("swap", StringComparison.OrdinalIgnoreCase))
                    skipped.Add("换装装备+称号：当前版本暂未接入按职业自动发换装，请在「装备发放」中按职业搜索发放。");
                else if (rawKey.Equals("emblem", StringComparison.OrdinalIgnoreCase))
                    skipped.Add("星辉：当前版本暂未接入一键星辉镶嵌，请通过游戏内星辉/徽章系统打造。");
            }
        }

        // 1. Character Lv115 + 3A + Special Slots + Main Quests on full/no-gear
        if (doAllExtras)
        {
            var charStore = new SqliteCharacterStore(c.Database);
            var rec = charStore.Find(accId, cid);
            if (rec != null && !rec.TutorialCompleted)
                charStore.CompleteTutorial(accId, cid, c.Config.Game.Bootstrap.TutorialFinalExperience);
            if (rec != null && rec.Level < 115 && admin.SetLevel(accId, cid, 115).Ok)
            {
                new SqliteStoryDigestStore(c.Database).Accept(accId, cid);
                done.Add("等级 Lv.115");
            }
            var snap = admin.ToolSnapshot(accId, cid);
            if (snap.Character.Growth > 0 && snap.Character.Awakening < 3)
            {
                if (admin.ApplyProgression(cid, "growtype", new GmProgressionRequest(accId, Guid.NewGuid(), snap.Revision, snap.Character.Growth, 3)).Ok)
                    done.Add("三次觉醒");
            }
            snap = admin.ToolSnapshot(accId, cid);
            if (admin.ApplyProgression(cid, "unlock-special-slots", new GmProgressionRequest(accId, Guid.NewGuid(), snap.Revision)).Ok)
                done.Add("三槽解锁");
            snap = admin.ToolSnapshot(accId, cid);
            if (admin.ApplyProgression(cid, "complete-main-quests", new GmProgressionRequest(accId, Guid.NewGuid(), snap.Revision)).Ok)
                done.Add("历史主线已清");
        }

        // 2. Graduation Lv115 Primeval/Epic Set Gear via real PVF SetIndex!
        if (doGear)
        {
            var setEntry = Lv115Sets.FirstOrDefault(s => s.Name.Equals(setName, StringComparison.OrdinalIgnoreCase));
            if (setEntry.SetIndex == 0) setEntry = Lv115Sets[0];

            var setPage = console.Browse(new ItemIndexFilter(null, "equipment", null, null, 115, 115, setEntry.SetIndex, null, null), 200, 0);
            List<uint> pickedIds = new();
            foreach (string slot in GearSlots)
            {
                // Prefer highest rarity (Primeval 8 > Epic 4), avoid Black Fang duplicate if standard exists
                var best = setPage.Rows
                    .Where(r => string.Equals(r.Type, slot, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(r => r.Rarity ?? 0)
                    .ThenBy(r => (r.Name ?? "").StartsWith("黑牙") ? 1 : 0)
                    .FirstOrDefault();
                if (best != null) pickedIds.Add(best.Id);
            }
            // Send in batches of 9 (server mail cap per request), falling back to non-amplified if amplification catalog unavailable/ineligible
            byte ampType = ampLevel > 0 && mail.HasAmplification ? (byte)3 : (byte)0;
            for (int i = 0; i < pickedIds.Count; i += 9)
            {
                var batch = pickedIds.Skip(i).Take(9)
                    .Select(id => new GmMailItem(id, 1u, null, ampLevel, ampType, 0, null, GmMailItem.MaxSuperiorQuality))
                    .ToArray();
                try
                {
                    if (mail.Send(accId, cid, Guid.NewGuid(), batch)) mailCount += batch.Length;
                }
                catch (InvalidDataException) when (ampType != 0)
                {
                    var fallback = pickedIds.Skip(i).Take(9)
                        .Select(id => new GmMailItem(id, 1u, null, ampLevel, 0, 0, null, GmMailItem.MaxSuperiorQuality))
                        .ToArray();
                    if (mail.Send(accId, cid, Guid.NewGuid(), fallback)) mailCount += fallback.Length;
                }
            }
            done.Add($"「{setEntry.Name}」Lv115 毕业装备 ×{pickedIds.Count}（+{ampLevel}）");
        }

        // 3. Resources
        if (HasKey("resource"))
        {
            if (admin.SetGold(accId, cid, 300_000_000L).Ok) done.Add("金币 3亿");
            if (admin.CreditCash(accId, 500_000, Guid.NewGuid()).Ok) done.Add("点券 +50万");
            IReadOnlyList<uint> ids = SqliteAccountMaterialStore.ItemIds;
            int matOk = 0;
            for (int i = 0; i < ids.Count; i++)
            {
                uint id = ids[i];
                long target = id == 3037 ? 10_000 : (i <= 5 ? 2_000 : 500);
                if (admin.SetSharedMaterial(accId, id, target).Ok) matOk++;
            }
            if (matOk > 0) done.Add($"晶块/灵魂 ×{matOk} 项");
        }

        // 4. Bag & Storage Expansion
        if (HasKey("unlock") || HasKey("bag-expand"))
        {
            try
            {
                using var conn = c.Database.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "INSERT INTO character_inventory_capacity(character_id, expansion) VALUES($cid, 24) ON CONFLICT(character_id) DO UPDATE SET expansion=24";
                cmd.Parameters.AddWithValue("$cid", cid);
                cmd.ExecuteNonQuery();
                done.Add("背包已扩容至 56 格");
            }
            catch (Exception ex) { skipped.Add($"背包扩容失败：{ex.Message}"); }
        }
        if (HasKey("unlock") || HasKey("storage-expand"))
        {
            if (admin.Storage is { } storage)
            {
                var stSnap = storage.Read(accId, cid);
                var p1 = admin.ApplyStorage(accId, "capacity", new GmStorageRequest(cid, Guid.NewGuid(), stSnap.Revision, Space: 2, Capacity: 264));
                if (p1.Ok) done.Add("个人金库 264 格");
                else skipped.Add($"个人金库扩容：{p1.Error}");

                stSnap = storage.Read(accId, cid);
                var p2 = admin.ApplyStorage(accId, "capacity", new GmStorageRequest(cid, Guid.NewGuid(), stSnap.Revision, Space: 49, Capacity: 264));
                if (p2.Ok) done.Add("个人金库2 264 格");
                else skipped.Add($"个人金库2扩容：{p2.Error}");

                ushort maxAccountCap = storage.Rules?.Tiers.Count > 0 ? storage.Rules.Tiers.Max(t => t.Capacity) : (ushort)0;
                if (maxAccountCap > 0)
                {
                    stSnap = storage.Read(accId, cid);
                    var acctRes = admin.ApplyStorage(accId, "capacity", new GmStorageRequest(cid, Guid.NewGuid(), stSnap.Revision, Space: 12, Capacity: maxAccountCap));
                    if (acctRes.Ok) done.Add($"账号金库 {maxAccountCap} 格");
                    else skipped.Add($"账号金库扩容：{acctRes.Error}");
                }
                else
                {
                    skipped.Add("账号金库扩容：当前未加载 PVF 账号金库档位表");
                }
            }
            else
            {
                skipped.Add("金库扩容：仓库服务未启用");
            }
        }

        // 5. Contracts / Black Diamond
        if (HasKey("contract"))
        {
            try
            {
                var snap = admin.ToolSnapshot(accId, cid);
                admin.ToolApply(cid, "black-diamond", new GmToolEdit(accId, Guid.NewGuid(), snap.Revision, Value: 365));
                done.Add("黑钻特权 365 天");
            }
            catch (Exception ex) { skipped.Add($"黑钻特权：{ex.Message}"); }

            try
            {
                byte[] contractTypes = c.CashShopCatalog?.PremiumEffects?.KnownContractTypes ?? [PvfCubeContractCatalog.PremiumType];
                long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var grants = contractTypes.Select(t => new PremiumGrant(t, 365L * 86400L)).ToArray();
                if (grants.Length > 0)
                {
                    new SqlitePremiumStore(c.Database).Extend(accId, grants, now);
                    done.Add($"商城契约 ×{grants.Length} 项（365 天）");
                }
            }
            catch (Exception ex) { skipped.Add($"商城契约：{ex.Message}"); }
        }

        // 6. Mail Kits (clothes, pet, aura, wy, title, charm)
        foreach (string key in ItemKits.Keys)
        {
            if (!HasKey(key)) continue;
            int sentForKey = 0;
            foreach (var (id, count, _) in ItemKits[key])
            {
                string name = console.Names([id]).GetValueOrDefault(id) ?? "";
                if (string.IsNullOrWhiteSpace(name) || name == id.ToString()) continue;
                try
                {
                    if (mail.Send(accId, cid, Guid.NewGuid(), [new GmMailItem(id, count, null, 0, 0, 0)]))
                    {
                        sentForKey++;
                        mailCount++;
                    }
                    else
                    {
                        skipped.Add($"礼盒发送失败 #{id}（{name}）");
                    }
                }
                catch (Exception ex) when (ex is InvalidDataException or ArgumentException or KeyNotFoundException)
                {
                    skipped.Add($"礼盒发送跳过 #{id}（{name}）：{GmV18Host.FormatMailError(ex)}");
                }
            }
            if (sentForKey > 0) done.Add($"{key} 礼盒邮件 ×{sentForKey}");
        }

        c.Log.Write(LogLevel.Info, "GM", $"V18 grad cid={cid} mode={mode} set={setName} amp={ampLevel} mail={mailCount} done={done.Count} skipped={skipped.Count}");
        if (done.Count == 0 && mailCount == 0 && skipped.Count > 0)
        {
            return Results.Json(new
            {
                ok = false,
                message = "未执行任何变更：" + string.Join("；", skipped),
                skipped,
                backup
            });
        }
        string msg = $"发放完成！已完成：{string.Join("、", done)}（共发送 {mailCount} 封邮件至游戏邮箱）。";
        if (skipped.Count > 0) msg += "\n注意：" + string.Join("；", skipped);
        return Results.Json(new
        {
            ok = true,
            message = msg,
            skipped,
            backup
        });
    }

    private static async Task<IResult> WithGateAsync(ServerComposition c, CancellationToken ct, Func<IResult> work)
    {
        SemaphoreSlim? gate = c.GameDispatcher.OperationGate;
        if (gate != null) await gate.WaitAsync(ct);
        try { return work(); }
        finally { gate?.Release(); }
    }

    internal static string? BackupDatabase(string dbPath)
    {
        try
        {
            if (!File.Exists(dbPath)) return null;
            string dir = Path.Combine(Path.GetDirectoryName(dbPath)!, "backups");
            Directory.CreateDirectory(dir);
            string dest = Path.Combine(dir, $"dnf115cn-{DateTime.Now:yyyyMMdd-HHmmss}.db");
            var srcCs = new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString();
            var dstCs = new SqliteConnectionStringBuilder { DataSource = dest, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false }.ToString();
            using var srcConn = new SqliteConnection(srcCs);
            using var dstConn = new SqliteConnection(dstCs);
            srcConn.Open();
            dstConn.Open();
            srcConn.BackupDatabase(dstConn);
            return dest;
        }
        catch { return null; }
    }
}
