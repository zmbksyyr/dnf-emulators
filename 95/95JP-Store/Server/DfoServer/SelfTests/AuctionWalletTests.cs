using System.Net;
using DfoServer.Development.Auction;
using DfoServer.Game.Session;
using DfoServer.Network;
using DfoServer.Network.Handlers;
using DfoServer.Network.Projection;
using DfoServer.Network.Projection.Inventory;
using DfoServer.Network.Protocol;
using DfoServer.Game.Accounts;
using DfoServer.Game.Auction;
using DfoServer.Game.Auth;
using DfoServer.Game.Characters;
using DfoServer.Game.Currency;
using DfoServer.Game.Inventory.Models;
using DfoServer.Game.Inventory.Services;
using DfoServer.GameWorld.Characters;
using DfoServer.GameWorld.Towns;
using DfoServer.Infrastructure;
using DfoServer.Network.Builders;
using DfoServer.Persistence;
using Microsoft.Data.Sqlite;
using static DfoServer.Testing.TestCheck;

namespace DfoServer;

internal static class AuctionWalletTests
{
    public static async Task Run(TownCatalog towns, CharacterCatalog characters, ItemResources items, SkillLearningCatalog skills)
    {
        int checks = Count;
        string root = Path.Combine(Path.GetTempPath(), "S5A9-auction-coins-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await RunInDatabase(Path.Combine(root, "game.db"), towns, characters, items, skills);
        }
        finally
        {
            TestFiles.DeleteDirectory(root, recursive: true);
        }
        Console.WriteLine($"PASS {Count - checks} auction wallet assertions");
    }

    static async Task RunInDatabase(string path, TownCatalog towns, CharacterCatalog characters,
        ItemResources items, SkillLearningCatalog skills)
    {
        int[] ids = [3033, 3034, 3035, 3036, 3037, 3262, 10100115, 10100116, 10099773, 10099774, 10099775, 10158124];
        var repo = new CharacterRepository(path);
        var service = new AuctionService(repo, new AuctionCategoryResolver(items.Items), items.Items, items.EpicPieces,
            AuctionPackets.ItemEntrySnapshot, AuctionPackets.ItemCoreFromEntry, items.GoldLimits);
        var owners = new AccountOwners();
        using var seller = owners.Acquire("auction-wallet-seller", () => { });
        using var buyer = owners.Acquire("auction-wallet-buyer", () => { });
        Character Make(AccountOwners.Lease owner, string name)
        {
            new AuthenticationService(new AuthenticationRepository(path)).Create(owner.Account, "fixture-only");
            var profile = CharacterCreation.Prepare(name, characters.Get(0), towns.InitialReturn, towns.InitialReturn, skills.Get);
            var actor = repo.Create(owner, profile with { Inventory = InventorySnapshot.Empty with { Gold = 10000000 } });
            var wallet = actor.Inventory.AccountWallet;
            foreach (int id in ids) wallet = wallet.Set(CurrencyWallet.RewardKind(id)!.Value, 50000);
            return repo.CommitInventory(owner, actor, new(actor.Inventory, actor.Inventory with { AccountWallet = wallet }, "trial"));
        }
        var s = Make(seller, "WalletS");
        var b = Make(buyer, "WalletB");
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        AuctionRegisterRequest ask = new(0, 36, 358, 3037, 2000, 90, 100, 100, 6);
        for (int i = 0; i < ids.Length; i++)
        {
            var check = service.PlanRegister(s, ask with { SourceSlot = (ushort)(354 + i), ItemTemplateId = ids[i] }, now);
            That(i < 6 ? check.Options is not null : check.Error == AuctionRegisterError.ItemNotTradable,
                $"晶体可交易，账号绑定灵魂拒绝 {ids[i]} {check.Error}");
        }
        foreach (var bad in new[] { ask with { SourceSlot = 357 }, ask with { SourceList = 1 },
            ask with { ItemCount = 50001 }, ask with { ItemCount = 0 }, ask with { ItemCount = -1 },
            ask with { BuyoutPrice = 2000000 }, ask with { StartingPrice = 110 } })
            That(service.PlanRegister(s, bad, now).Options is null, "非法晶体挂牌必须拒绝");
        That(service.PlanRegister(s, ask with { SourceList = 0 }, now).Options is not null,
            "主背包中的固定晶体槽也可上架");
        var poor = s with { Inventory = s.Inventory with { Gold = AuctionService.ListingDepositGold - 1 } };
        That(service.PlanRegister(poor, ask, now).Error == AuctionRegisterError.InsufficientGold,
            "保证金不足不能扣减晶体");
        const CurrencyKind clear = CurrencyKind.ClearCube;
        That(AuctionWalletItems.Adjust(CurrencyWallet.Set(s.Inventory, clear, int.MaxValue), clear, 1, 0) is null,
            "余额溢出必须拒绝");
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Pooling = false, ForeignKeys = true
        }.ToString());
        db.Open();
        long Query(string sql)
        {
            using var operation = new SqliteCommand(sql, db);
            return Convert.ToInt64(operation.ExecuteScalar());
        }
        void FailOnce(string table, Action run)
        {
            Query($"CREATE TRIGGER test_auction_fail BEFORE INSERT ON {table} BEGIN SELECT RAISE(ABORT, 'wallet rollback'); END");
            bool failed = false;
            try { run(); }
            catch (SqliteException error) when (error.SqliteErrorCode == 19 && error.Message.Contains("wallet rollback")) { failed = true; }
            finally { Query("DROP TRIGGER test_auction_fail"); }
            That(failed, "必须真正触发受控写入故障 " + table);
        }
        void Balance(AccountOwners.Lease owner, Character actor, long cubes, long gold)
        {
            var cold = repo.LoadCharacter(owner, actor.Slot);
            foreach (var inv in new[] { actor.Inventory, cold.Inventory })
                That(inv.Gold == gold && CurrencyWallet.Get(inv, clear) == cubes &&
                    !inv.Items.Any(item => ids.Contains(item.Core.ItemId)), $"金币和晶体核对 {inv.Gold}/{CurrencyWallet.Get(inv, clear)} 预期 {gold}/{cubes}");
        }
        AuctionListing Sell(int amount)
        {
            var plan = service.PlanRegister(s, ask with { ItemCount = amount }, now);
            var result = service.Register(seller, s, plan.Options!);
            s = result.Character ?? throw new InvalidOperationException("上架失败 " + result.Error);
            return service.SellerListings(s.Id, now, false).MaxBy(x => x.ListingId)!;
        }
        FailOnce("auction_listings", () => Sell(2000));
        Balance(seller, s, 50000, 10000000);
        That(service.SellerListings(s.Id, now, false).IsEmpty, "上架失败不遗留挂牌");
        var row = Sell(2000);
        Balance(seller, s, 48000, 9990000);
        var quote = service.ResolveAverageKey(3037, now, false, out var tiers);
        var bytes = AuctionPackets.AveragePriceReply(0, quote.Key, AuctionAveragePriceReply.Default, tiers);
        That(quote.Key == 100 && BitConverter.ToInt32(bytes, 10) == 100 && BitConverter.ToInt32(bytes, 34) == 2000 &&
            bytes[14..34].All(x => x == 0) && bytes[38..].All(x => x == 0), "一口价和件数单档零填充");
        var partial = service.PlanBuyApiece(b, row, new(100, 750, row.ListingId, (uint)row.ExpiresAtUnix, 3037), now + 1);
        That(partial.Options is not null, "拆购规划 " + partial.Error);
        var bought = service.Buy(buyer, b, partial.Options!);
        b = bought.Character ?? throw new InvalidOperationException("拆购 " + bought.Error + bought.Detail);
        Balance(buyer, b, 50750, 9925000);
        That(service.Buy(buyer, b, partial.Options!).Character is null, "不能重复拆购");
        row = service.FindListing(row.ListingId)!;
        That(row.ItemCount == 1250 && Query("SELECT SUM(gold) FROM mailbox_messages") == 71250,
            "拆购余量和卖方税后货款");
        var whole = service.PlanBuy(b, row, new(0, 100, row.ListingId, (uint)row.ExpiresAtUnix, 3037), now + 2);
        That(whole.Options is not null, "整购规划 " + whole.Error);
        FailOnce("mailbox_messages", () => service.Buy(buyer, b, whole.Options!));
        Balance(buyer, b, 50750, 9925000);
        That(service.FindListing(row.ListingId) is { State: AuctionListingState.Active, ItemCount: 1250 },
            "卖方邮件写入故障回滚整笔交易");
        bought = service.Buy(buyer, b, whole.Options!);
        b = bought.Character ?? throw new InvalidOperationException("整购 " + bought.Error + bought.Detail);
        That(service.Buy(buyer, b, whole.Options!).Character is null, "不能重复整购");
        Balance(buyer, b, 52000, 9800000);
        That(Query("SELECT SUM(gold) FROM mailbox_messages") == 200000 &&
            Query("SELECT COUNT(*) FROM mailbox_messages") == 2 && Query("SELECT COUNT(*) FROM mailbox_attachments") == 0 &&
            repo.LoadMailbox(buyer, b.Id, now + 3).Entries.IsEmpty, "手续费和保证金核对，买家无实物邮件");

        var pending = Sell(2000);
        Sell(3000);
        var split = service.PlanBuyApiece(b, pending, new(100, 750, pending.ListingId, (uint)pending.ExpiresAtUnix, 3037), now + 3);
        b = service.Buy(buyer, b, split.Options!).Character!;
        Balance(buyer, b, 52750, 9725000);
        pending = service.FindListing(pending.ListingId)!;
        var grouped = service.ResolveAverageKey(3037, now + 3, false, out var combined);
        var groupedReply = AuctionPackets.AveragePriceReply(0, grouped.Key, AuctionAveragePriceReply.Default, combined);
        That(combined.Length == 1 && BitConverter.ToInt32(groupedReply, 34) == 4250, "同一价格按剩余件数合并");
        var expiry = service.PlanExpire(s, pending.ExpiresAtUnix + 1);
        That(expiry.Rows.Length == 2 && expiry.Rows.All(x => x.Mail is null && x.WalletRefund == clear),
            "两笔到期晶体均规划直退");
        var cancel = service.PlanCancel(s, pending, new(0, pending.ListingId, pending.ExpiresAtUnix), now + 4);
        That(cancel.Options is { Mail: null, WalletRefund: clear }, "撤单直退 " + cancel.Error);
        var wrong = cancel.Options! with { WalletRefund = CurrencyKind.RedCube };
        That(service.Cancel(seller, s, wrong).Character is null, "提交时拒绝退款到错误品种");
        s = service.Cancel(seller, s, cancel.Options!).Character!;
        Balance(seller, s, 44250, 9970000);
        That(service.Cancel(seller, s, cancel.Options!).Character is null, "重复撤单拒绝");
        var settled = service.SettleExpired(seller, s, expiry);
        That(settled.SettledCount == 1 && settled.UpdatedSeller is not null, "已撤单不重复退还");
        s = settled.UpdatedSeller!;
        That(service.SettleExpired(seller, s, expiry).SettledCount == 0, "到期直退幂等");
        Balance(seller, s, 47250, 9980000);
        That(Query("SELECT COUNT(*) FROM mailbox_messages") == 3 &&
            Query("SELECT COUNT(*) FROM mailbox_attachments") == 0 && Query("SELECT SUM(gold) FROM mailbox_messages") == 271250,
            "撤单和到期不生成晶体邮件，保证金只退到期部分");
        var stats = new CharacterStatComputer(characters);
        var projection = new InventoryProjection(stats, new TownProjection(towns, stats, null, items.EpicPieces), items.EpicPieces);
        var off = AuctionProbe.Parse("off");
        // 通过实际命令处理器核对响应和虚拟槽刷新。
        {
            var root = Path.GetDirectoryName(path)!;
            using var log = new ServerLog(Path.Combine(root, "Logs"));
            var handler = new AuctionHandler(items.Items, service, projection, () => off.NextSearch(),
                () => off.NextAverage(), panel => off.NextMyList(panel), log, new OnlineSessionDirectory());
            var commands = new GameCommandRegistry();
            handler.Register(commands);
            commands.Seal();
            var sales = new GameSession(repo, towns, seller);
            var purchases = new GameSession(repo, towns, buyer);
            sales.Select(s.Slot);
            sales.MarkReady();
            purchases.Select(b.Slot);
            purchases.MarkReady();
            async Task Dispatch(ushort code, byte[] body, int expected, bool buying = false)
            {
                var owner = buying ? buyer : seller;
                var session = buying ? purchases : sales;
                using var stop = new CancellationTokenSource();
                using var stream = new MemoryStream();
                var sent = new List<(ushort Code, byte[] Data, string Action)>();
                await using var sender = new GameConnectionSender(owner, stream, stop, 0,
                    (_, opcode, _, data, action) => sent.Add((opcode, data.ToArray(), action)));
                var context = new GameConnectionContext(new(1, IPAddress.Loopback, stream, stop), owner, session, sender);
                var status = await commands.DispatchAsync(context, new Packet(1, code, body));
                That(status == CommandResult.Handled && sent.Any(p => p.Code == code && p.Data[0] == 1),
                    $"拍卖应答 {code} {string.Join(',', sent.Select(p => p.Action))}");
                if (code == 182)
                {
                    var panel = sent.First(p => p.Code == 182).Data;
                    That(BitConverter.ToInt32(panel, 2) == 100 && BitConverter.ToInt32(panel, 10) == 100 &&
                        BitConverter.ToInt32(panel, 34) == expected, "真实 182 回包档位方向");
                    return;
                }
                byte[] entry = [.. BitConverter.GetBytes((short)358), .. BitConverter.GetBytes(3037), .. BitConverter.GetBytes(expected)];
                That(CurrencyWallet.Get(session.Selected!.Inventory, clear) == expected &&
                    sent.Any(p => p.Code is 13 or 14 && p.Data.AsSpan().IndexOf(entry) >= 0),
                    $"应答后刷新 358 槽 {code} {expected} {string.Join(',', sent.Select(p => p.Action))}");
                if (buying) That(sent.All(p => p.Code != 13), "成交仅刷新晶体，不重发金币整列");
            }
            static byte[] Int(int x) => BitConverter.GetBytes(x);
            byte[] register = [0, 36, 102, 1, .. Int(3037), .. Int(2000), .. Int(90), .. Int(100), .. Int(100), .. Int(6)];
            AuctionListing Active() => service.SellerListings(s.Id, now, false).Single();
            await Dispatch(183, register, 45250);
            await Dispatch(182, [0, .. Int(3037)], 2000);
            row = Active();
            await Dispatch(184, [0, .. Int(row.ListingId), .. Int((int)row.ExpiresAtUnix)], 47250);
            await Dispatch(183, register, 45250);
            row = Active();
            byte[] key = [.. Int(row.ListingId), .. Int((int)row.ExpiresAtUnix), .. new byte[13], .. Int(3037)];
            await Dispatch(334, [.. Int(100), .. Int(750), .. key], 53500, true);
            await Dispatch(182, [0, .. Int(3037)], 1250);
            await Dispatch(185, [0, .. Int(100), .. key], 54750, true);
            Balance(buyer, purchases.Selected!, 54750, 9525000);
            await Dispatch(183, register, 43250);
            row = Active();
            Query($"UPDATE auction_listings SET expires_at_unix={now - 1},posted_at_unix={now - 21601} WHERE listing_id={row.ListingId}");
            await Dispatch(188, [0], 45250);
            Balance(seller, sales.Selected!, 45250, 9960000);

            // 有效拍卖优惠券仅减免手续费，实收保证金全额退还。
            Query($"UPDATE account_wallets SET premium_contracts='{{\"29\":{now + 3600}}}' WHERE account='auction-wallet-seller'");
            s = repo.LoadCharacter(seller, s.Slot);
            b = repo.LoadCharacter(buyer, b.Slot);
            row = Sell(2000);
            var discount = service.PlanBuy(b, row, new(0, 100, row.ListingId, (uint)row.ExpiresAtUnix, 3037), now + 5);
            That(discount.Options is { SellerProceeds: 194000 }, "持券成交收 3% 手续费");
            b = service.Buy(buyer, b, discount.Options!).Character!;
            Balance(buyer, b, 56750, 9325000);
            That(Query($"SELECT gold FROM mailbox_messages WHERE delivery_key='auction:gold:{row.ListingId}'") == 204000,
                "持券实收与保证金同封邮件到账");
        }
    }
}
