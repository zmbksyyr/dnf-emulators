using System;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Game.Accounts;
using DNF115CN.Game.Protocol;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Server.Diagnostics;
using DNF115CN.Server.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DNF115CN.Server.Api;

public static class GmLocalExtraApi
{
    public sealed record GraduateRequest(
        long AccountId,
        long CharacterId,
        string Mode = "all",
        string Role = "dps",
        byte UpgradeLevel = 12,
        byte AmplifyType = 0,
        byte ForgingLevel = 8);

    public sealed record CubesMaxRequest(long AccountId, long ClearAmount = 10000, long ColoredAmount = 2000, long SoulAmount = 500);

    public sealed record RegisterAccountRequest(string Account, string Password);

    private sealed record KitItem(uint Id, uint Count, string Label, string Role = "both");

    private static readonly Dictionary<string, KitItem[]> Kits = new(StringComparer.OrdinalIgnoreCase)
    {
        ["clothes"] =
        [
            new(490719662, 1, "海御灵神器装扮套装礼盒"),
            new(490719909, 1, "神器克隆皮肤装扮礼盒"),
            new(490720304, 1, "神器克隆装扮套装自选礼盒"),
            new(490719908, 1, "神器克隆武器装扮礼盒"),
            new(490719258, 1, "光翼天使神器装扮礼盒"),
            new(490719259, 1, "机甲神器装扮礼盒"),
            new(490719257, 1, "神兽神器装扮礼盒")
        ],
        ["pet"] =
        [
            new(400991307, 1, "宁芙仙女（输出毕业宠物）", "dps"),
            new(400991337, 1, "星际追踪者（辅助毕业宠物）", "buffer"),
            new(490718496, 1, "宠物宝珠礼盒")
        ],
        ["aura"] =
        [
            new(401590491, 1, "童话之森林幻境（输出光环）", "dps"),
            new(401590489, 1, "梦幻森林之清晨（辅助光环）", "buffer")
        ],
        ["wy"] =
        [
            new(400410174, 1, "史诗辟邪玉·玉玺")
        ],
        ["title"] =
        [
            new(400330814, 1, "大奥秘库之主宰（毕业称号）")
        ],
        ["charm"] =
        [
            new(400360043, 1, "事件视界（快捷栏装备）")
        ]
    };

    public static void Map(RouteGroupBuilder parent, ServerComposition composition)
    {
        RouteGroupBuilder group = parent.MapGroup("/local");

        group.MapGet("/presets", () =>
        {
            var console = composition.Console;
            var resolved = Kits.ToDictionary(
                kv => kv.Key,
                kv => kv.Value.Select(item =>
                {
                    string name = console?.Names([item.Id]).GetValueOrDefault(item.Id) ?? "";
                    bool exists = !string.IsNullOrWhiteSpace(name) && name != item.Id.ToString();
                    return new
                    {
                        id = item.Id,
                        count = item.Count,
                        label = item.Label,
                        pvfName = exists ? name : item.Label,
                        role = item.Role,
                        available = exists
                    };
                }).ToArray());
            return Results.Json(new
            {
                kits = resolved,
                hasIcons = console?.HasIcons ?? false,
                iconSheets = console?.IconSheets ?? 0,
                sharedMaterialIds = SqliteAccountMaterialStore.ItemIds,
                shopExtraCount = composition.CashShopCatalog?.ExtraProductsLoaded ?? 0
            });
        });

        group.MapGet("/shop-extra", (HttpRequest request) =>
        {
            var catalog = composition.CashShopCatalog;
            if (catalog == null || catalog.ExtraProducts.Count == 0)
            {
                return Results.Json(new
                {
                    ok = true,
                    total = 0,
                    source = catalog?.ExtraProductsSource,
                    sections = Array.Empty<object>(),
                    items = Array.Empty<object>()
                });
            }

            string q = (request.Query["q"].FirstOrDefault() ?? string.Empty).Trim();
            string sectionFilter = (request.Query["section"].FirstOrDefault() ?? string.Empty).Trim();
            int page = int.TryParse(request.Query["page"].FirstOrDefault(), out int p) && p > 0 ? p : 1;
            int pageSize = int.TryParse(request.Query["pageSize"].FirstOrDefault(), out int ps) && ps > 0 ? Math.Min(ps, 200) : 50;

            var sections = catalog.ExtraProducts
                .GroupBy(x => x.Section)
                .Select(g => new { section = g.Key, count = g.Count() })
                .OrderByDescending(x => x.count)
                .ToArray();

            IEnumerable<Cn115CashShopCatalog.ExtraProductEntry> query = catalog.ExtraProducts;
            if (!string.IsNullOrEmpty(sectionFilter))
            {
                query = query.Where(x => string.Equals(x.Section, sectionFilter, StringComparison.OrdinalIgnoreCase));
            }
            if (!string.IsNullOrEmpty(q))
            {
                query = query.Where(x =>
                    x.Note.Contains(q, StringComparison.OrdinalIgnoreCase)
                    || x.Item.ToString().Contains(q, StringComparison.Ordinal)
                    || x.Commodity.ToString().Contains(q, StringComparison.Ordinal));
            }

            var filtered = query.ToList();
            var pageItems = filtered
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .Select(x => new
                {
                    commodity = x.Commodity,
                    item = x.Item,
                    count = x.Count,
                    cash = x.Cash,
                    gold = x.Gold,
                    section = x.Section,
                    note = x.Note
                })
                .ToArray();

            return Results.Json(new
            {
                ok = true,
                total = filtered.Count,
                allTotal = catalog.ExtraProducts.Count,
                page,
                pageSize,
                source = catalog.ExtraProductsSource,
                sections,
                items = pageItems
            });
        });

        group.MapPost("/accounts/register", (RegisterAccountRequest req) =>
        {
            string account = (req.Account ?? "").Trim();
            string password = req.Password ?? "";
            if (!uint.TryParse(account, out uint num) || num == 0 || num.ToString() != account)
            {
                return Results.BadRequest(new { ok = false, error = "账号须为纯非零数字，且不能以 0 开头（例如 1001）。" });
            }
            if (!AccountService.IsValidPassword(password))
            {
                return Results.BadRequest(new { ok = false, error = "密码长度须在 4–64 个字符之间。" });
            }
            LoginOutcome outcome = composition.Accounts.Register(account, password);
            return outcome == LoginOutcome.Registered
                ? Results.Json(new { ok = true, message = $"账号 {account} 注册成功，可在启动器中直接登录。" })
                : Results.Conflict(new { ok = false, error = $"账号 {account} 已存在或注册失败（{outcome}）。" });
        });

        group.MapPost("/cubes-max", (CubesMaxRequest req) =>
        {
            var admin = composition.Administration;
            if (admin == null)
                return Results.Problem("管理写入服务未启用。", null, 503);
            if (IsAccountInGame(composition, req.AccountId))
                return Results.Conflict(new { ok = false, error = "该账号下有角色在线，请先退回选角界面再修改共享晶块/灵魂。" });

            long clearAmt = Math.Clamp(req.ClearAmount, 0, 9999999);
            long coloredAmt = Math.Clamp(req.ColoredAmount, 0, 9999999);
            long soulAmt = Math.Clamp(req.SoulAmount, 0, 999999);

            int updated = 0;
            List<string> errors = new();
            IReadOnlyList<uint> ids = SqliteAccountMaterialStore.ItemIds;
            for (int i = 0; i < ids.Count; i++)
            {
                uint id = ids[i];
                long target = id == 3037 ? clearAmt : (i <= 5 ? coloredAmt : soulAmt);
                GmWriteResult res = admin.SetSharedMaterial(req.AccountId, id, target);
                if (res.Ok) updated++;
                else if (!string.IsNullOrEmpty(res.Error)) errors.Add($"#{id}: {res.Error}");
            }
            return Results.Json(new
            {
                ok = updated > 0,
                updated,
                errors,
                message = $"已一键补满 {updated} 项账号共享晶块/灵魂（下次进角色生效）。"
            });
        });

        group.MapPost("/graduate", (GraduateRequest req) =>
        {
            var admin = composition.Administration;
            var mail = composition.Mail;
            var console = composition.Console;
            if (admin == null || mail == null || console == null)
                return Results.Problem("GM 管理、邮件或物品服务未就绪。", null, 503);

            string mode = (req.Mode ?? "all").Trim().ToLowerInvariant();
            string role = string.Equals(req.Role, "buffer", StringComparison.OrdinalIgnoreCase) ? "buffer" : "dps";
            bool mailOnly = mode is "clothes" or "pet" or "aura" or "title" or "wy" or "charm";
            bool mutatesAccount = mode is "all" or "quick-start" or "resources" or "expand" or "contracts";

            if (mutatesAccount && IsAccountInGame(composition, req.AccountId))
            {
                return Results.Conflict(new
                {
                    ok = false,
                    error = "该账号下有角色在线，改账号金库/晶块/点券/契约请先将账号内所有角色退回选角界面（纯邮件礼盒发放支持在线直接领）。"
                });
            }
            bool online = IsCharacterInGame(composition, req.AccountId, req.CharacterId);
            if (online && !mailOnly)
            {
                return Results.Conflict(new
                {
                    ok = false,
                    error = "当前角色正在游戏城镇/副本中，改等级/觉醒/扩容/资源/修复请先退回选角界面（纯邮件礼盒发放支持在线直接领）。"
                });
            }

            var actions = new List<string>();
            var sentItems = new List<object>();
            var skipped = new List<string>();

            // 1. Archive Repair / Tutorial Unlock / Level 115 / 3A / Special Slots / Main Quests
            if (mode is "quick-start" or "all" or "repair")
            {
                var charStore = new SqliteCharacterStore(composition.Database);
                var current = charStore.Find(req.AccountId, req.CharacterId);
                if (current == null)
                    return Results.NotFound(new { ok = false, error = "未找到目标角色。" });

                if (!current.TutorialCompleted)
                {
                    charStore.CompleteTutorial(req.AccountId, req.CharacterId, composition.Config.Game.Bootstrap.TutorialFinalExperience);
                    actions.Add("已修复序章/赛丽亚房间门禁状态（tutorial_completed=1）");
                }

                if (mode is "quick-start" or "all" || current.Level < 2)
                {
                    int targetLevel = mode == "repair" ? Math.Max(current.Level, (byte)2) : 115;
                    if (current.Level < targetLevel)
                    {
                        var lvRes = admin.SetLevel(req.AccountId, req.CharacterId, targetLevel);
                        if (lvRes.Ok) actions.Add($"角色等级已提升至 Lv.{targetLevel}");
                        else skipped.Add($"等级提升跳过：{lvRes.Error}");
                    }
                }

                // Re-read snapshot for revision-guarded operations
                GmSnapshot snap = admin.ToolSnapshot(req.AccountId, req.CharacterId);
                if (mode is "quick-start" or "all" && snap.Character.Growth > 0 && snap.Character.Awakening < 3)
                {
                    var awRes = admin.ApplyProgression(req.CharacterId, "growtype",
                        new GmProgressionRequest(req.AccountId, Guid.NewGuid(), snap.Revision, snap.Character.Growth, 3));
                    if (awRes.Ok) actions.Add("已完成三次觉醒（服务端安全觉醒）");
                    else skipped.Add($"三觉跳过：{awRes.Error}");
                }

                snap = admin.ToolSnapshot(req.AccountId, req.CharacterId);
                var slotRes = admin.ApplyProgression(req.CharacterId, "unlock-special-slots",
                    new GmProgressionRequest(req.AccountId, Guid.NewGuid(), snap.Revision));
                if (slotRes.Ok) actions.Add("已解锁左槽 / 右槽 / 耳环三特殊装备槽");

                if (mode is "quick-start" or "all")
                {
                    snap = admin.ToolSnapshot(req.AccountId, req.CharacterId);
                    var qRes = admin.ApplyProgression(req.CharacterId, "complete-main-quests",
                        new GmProgressionRequest(req.AccountId, Guid.NewGuid(), snap.Revision));
                    if (qRes.Ok) actions.Add("已自动清理当前等级段历史主线任务");
                }
            }

            // 2. Resources (Gold + CERA + Cubes/Souls)
            if (mode is "resources" or "quick-start" or "all")
            {
                var goldRes = admin.SetGold(req.AccountId, req.CharacterId, 300_000_000L);
                if (goldRes.Ok) actions.Add("金币已补足至 3 亿");

                var cashRes = admin.CreditCash(req.AccountId, 500_000, Guid.NewGuid());
                if (cashRes.Ok) actions.Add("账号点券已充值 +500,000");

                IReadOnlyList<uint> ids = SqliteAccountMaterialStore.ItemIds;
                int matOk = 0;
                for (int i = 0; i < ids.Count; i++)
                {
                    uint id = ids[i];
                    long target = id == 3037 ? 10_000 : (i <= 5 ? 2_000 : 500);
                    if (admin.SetSharedMaterial(req.AccountId, id, target).Ok) matOk++;
                }
                if (matOk > 0) actions.Add($"已补满 {matOk} 项账号共享小晶块/灵魂");
            }

            // 3. Storage Expansion (Personal Cargo + Account Cargo)
            if (mode is "expand" or "quick-start" or "all")
            {
                if (admin.Storage is { } storage)
                {
                    var stSnap = storage.Read(req.AccountId, req.CharacterId);
                    var pCargo = admin.ApplyStorage(req.AccountId, "capacity",
                        new GmStorageRequest(req.CharacterId, Guid.NewGuid(), stSnap.Revision, Space: 2, Capacity: 264));
                    if (pCargo.Ok) actions.Add("个人金库已扩容至 264 格");
                    else skipped.Add($"个人金库扩容：{pCargo.Error}");

                    stSnap = storage.Read(req.AccountId, req.CharacterId);
                    var p2Cargo = admin.ApplyStorage(req.AccountId, "capacity",
                        new GmStorageRequest(req.CharacterId, Guid.NewGuid(), stSnap.Revision, Space: 49, Capacity: 264));
                    if (p2Cargo.Ok) actions.Add("个人金库2已扩容至 264 格");
                    else skipped.Add($"个人金库2扩容：{p2Cargo.Error}");

                    ushort maxAccountCap = storage.Rules?.Tiers.Count > 0 ? storage.Rules.Tiers.Max(t => t.Capacity) : (ushort)0;
                    if (maxAccountCap > 0)
                    {
                        stSnap = storage.Read(req.AccountId, req.CharacterId);
                        var aCargo = admin.ApplyStorage(req.AccountId, "capacity",
                            new GmStorageRequest(req.CharacterId, Guid.NewGuid(), stSnap.Revision, Space: 12, Capacity: maxAccountCap));
                        if (aCargo.Ok) actions.Add($"账号金库已扩容至 {maxAccountCap} 格");
                        else skipped.Add($"账号金库扩容：{aCargo.Error}");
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

            // 4. Black Diamond / Contracts
            if (mode is "contracts" or "all")
            {
                GmSnapshot snap = admin.ToolSnapshot(req.AccountId, req.CharacterId);
                try
                {
                    admin.ToolApply(req.CharacterId, "black-diamond",
                        new GmToolEdit(req.AccountId, Guid.NewGuid(), snap.Revision, Value: 365));
                    actions.Add("已激活 365 天黑钻特权");
                }
                catch (Exception ex)
                {
                    skipped.Add($"黑钻特权：{ex.Message}");
                }

                try
                {
                    byte[] contractTypes = composition.CashShopCatalog?.PremiumEffects?.KnownContractTypes ?? [PvfCubeContractCatalog.PremiumType];
                    long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    var grants = contractTypes.Select(t => new PremiumGrant(t, 365L * 86400L)).ToArray();
                    if (grants.Length > 0)
                    {
                        new SqlitePremiumStore(composition.Database).Extend(req.AccountId, grants, now);
                        actions.Add($"已激活商城契约 ×{grants.Length} 项（365 天）");
                    }
                }
                catch (Exception ex)
                {
                    skipped.Add($"商城契约：{ex.Message}");
                }
            }

            // 5. Mail Kits (Clothes / Pet / Aura / Title / Wy / Charm)
            string[] mailModes = mode == "all"
                ? ["clothes", "pet", "aura", "title", "wy", "charm"]
                : (Kits.ContainsKey(mode) ? [mode] : Array.Empty<string>());

            foreach (string kitKey in mailModes)
            {
                foreach (KitItem item in Kits[kitKey])
                {
                    if (item.Role != "both" && !string.Equals(item.Role, role, StringComparison.OrdinalIgnoreCase))
                        continue;

                    string pvfName = console.Names([item.Id]).GetValueOrDefault(item.Id) ?? "";
                    bool exists = !string.IsNullOrWhiteSpace(pvfName) && pvfName != item.Id.ToString();
                    if (!exists)
                    {
                        skipped.Add($"当前 PVF 未收录 #{item.Id}（{item.Label}）");
                        continue;
                    }

                    try
                    {
                        bool ok = mail.Send(
                            req.AccountId,
                            req.CharacterId,
                            Guid.NewGuid(),
                            [new GmMailItem(item.Id, item.Count, null, 0, 0, 0)]);

                        if (ok)
                        {
                            sentItems.Add(new { id = item.Id, name = pvfName, count = item.Count });
                        }
                        else
                        {
                            skipped.Add($"邮件发送失败 #{item.Id}（{pvfName}）");
                        }
                    }
                    catch (Exception ex) when (ex is System.IO.InvalidDataException or ArgumentException or KeyNotFoundException)
                    {
                        skipped.Add($"邮件发送跳过 #{item.Id}（{pvfName}）：{GmV18Host.FormatMailError(ex)}");
                    }
                }
            }

            composition.Log.Write(LogLevel.Info, "GM",
                $"Local graduate account={req.AccountId} char={req.CharacterId} mode={mode} role={role} actions={actions.Count} mail={sentItems.Count}");

            return Results.Json(new
            {
                ok = true,
                mode,
                role,
                actions,
                sentItems,
                skipped,
                notice = mailOnly
                    ? $"已发送 {sentItems.Count} 封礼盒邮件，角色在线可直接打开游戏邮箱领取！"
                    : "已完成写入与发件！改等级/觉醒/扩容项在重新进入角色后生效，邮件礼盒直接进游戏邮箱领取。"
            });
        });
    }

    private static bool IsCharacterInGame(ServerComposition c, long accountId, long characterId) =>
        c.Sessions.All().Any(s =>
            s.AttachedConnections > 0 &&
            s.AccountId == accountId &&
            s.SelectedCharacterId == characterId);

    private static bool IsAccountInGame(ServerComposition c, long accountId) =>
        c.Sessions.All().Any(s =>
            s.AttachedConnections > 0 &&
            s.AccountId == accountId &&
            s.SelectedCharacterId.HasValue);
}
