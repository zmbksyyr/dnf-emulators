using System.Buffers.Binary;
using DfoServer.Game.Accounts;
using DfoServer.Game.Joust;
using DfoServer.GameWorld.Joust;
using DfoServer.Persistence;
using DfoServer.Game.Inventory.Models;
using DfoServer.Testing.Inventory;
using static DfoServer.Testing.TcpPeer;
using static DfoServer.Testing.TestCheck;

namespace DfoServer.Testing;

internal static class JoustTcpTests
{
    public static async Task RunAsync(ServerOptions source, string root, TcpTestResources resources)
    {
        var catalog = JoustCatalog.Load(resources.Archive)
            ?? throw new InvalidDataException("马战TCP回归需要包含chn_joust.evt的PVF");
        byte firstRider = catalog.Riders[0].Id;
        byte secondRider = catalog.Riders[1].Id;
        // 固定可控时钟：起点落在投注期内（每小时第 10 分钟），推进 1 小时即可触发整点结算。
        var clock = new DailyBoosterTestClock(new(2026, 12, 5, 10, 10, 0, TimeSpan.FromHours(8)));
        await using var fixture = new TcpTestFixture(source, Path.Combine(root, "joust"), resources: resources, clock: clock);
        var repository = new CharacterRepository(fixture.Database);
        var owners = new AccountOwners();
        using (var owner = owners.Acquire(fixture.Options.DevelopmentAccount, () => { }))
        {
            var knight = repository.Create(owner, new("JoustKnight", resources.Towns.Room, resources.Towns.InitialReturn)
                { Level = 50, AcceptedStoryLevel = 1, Skills = resources.Characters.Get(0).Skills });
            repository.Create(owner, new("JoustNovice", resources.Towns.Room, resources.Towns.InitialReturn)
                { Level = 1, AcceptedStoryLevel = 1, Skills = resources.Characters.Get(0).Skills });
            // 下注现在真实扣除骑士币，给测试角色预置 10000 枚（两笔下注共 150）。
            var grant = DfoServer.Game.Inventory.Services.InventoryRewardGrantService.TryGrantBatch(
                knight, [new(JoustCatalog.KnightCoinId, 10000)], resources.ItemResources.Items, resources.ItemResources.GoldLimits,
                resources.ItemResources.EpicPieces, DateTimeOffset.UtcNow);
            That(grant.Accepted, "马战测试角色预置骑士币成功");
            DfoServer.Game.Inventory.Services.InventoryService.Commit(repository, owner, knight, grant);
        }
        await fixture.StartAsync();
        using (var peer = Open(fixture))
        {
            peer.Select(0);
            // 1293 查询：成功不发 ACK，直接推奖池+名单（S4A21 抓包线序：先 1246 后 1245）。
            peer.Send(1293);
            var pool = peer.Expect(0, 1246);
            That(pool.Body.Length == 46 && U32(pool.Body, 2) == 0, "op1246 奖池 46 字节且本人下注为 0");
            ushort round = BinaryPrimitives.ReadUInt16LittleEndian(pool.Body);
            var roster = peer.Expect(0, 1245);
            That(roster.Body.Length == 90 && BinaryPrimitives.ReadUInt16LittleEndian(roster.Body) == round,
                "op1245 骑士名单 90 字节且回合一致");
            for (int at = 0; at < 8; at++)
            {
                int offset = 2 + at * 11;
                That(roster.Body[offset] <= 12 && roster.Body[offset + 10] is 0 or 1,
                    "骑士记录编号与状态字段合法");
            }

            var timeline = JoustTimeline.At(clock.GetUtcNow());
            if (timeline.Phase == JoustPhase.Betting)
            {
                // 9 字节下注体
                peer.Send(1294, Betting(firstRider, 0, 100));
                var betAck = peer.Expect(1, 1294);
                Bytes(betAck.Body, [1, 0, 0, 0, 0], "马战下注 ACK 固定 {1,0,0,0,0}");
                var coinRefresh = peer.Expect(0, 14);
                That(coinRefresh.Body.Length > 0, "下注后推送物品栏刷新（扣币表现）");
                var refreshedPool = peer.Expect(0, 1246);
                That(refreshedPool.Body.Length == 46 && U32(refreshedPool.Body, 2) == 100, "下注后 op1246 本人下注额 100");
                var refreshed = peer.Expect(0, 1245);
                That(refreshed.Body.Length == 90, "下注后推送骑士名单");
                // 22 字节形状（13 字节原生前缀 + 9 字节业务）
                peer.Send(1294, Prefixed(firstRider, 5, 50));
                var secondAck = peer.Expect(1, 1294);
                That(secondAck.Body.SequenceEqual(new byte[] { 1, 0, 0, 0, 0 }), "22字节下注 ACK 0 实际 " + Convert.ToHexString(secondAck.Body));
                peer.Expect(0, 14);
                peer.Expect(0, 1246);
                peer.Expect(0, 1245);
                peer.Barrier();
                That(fixture.Query(
                        "SELECT round,knight,amount,pending FROM character_joust WHERE character_id=(SELECT id FROM characters WHERE name='JoustKnight')")
                    is [[long storedRound, long storedKnight, long storedAmount, long storedPending]] &&
                    (int)storedRound == round && storedKnight == firstRider && storedAmount == 150 && storedPending == 1,
                    "两笔下注按角色落库且回合/骑士/总额/待结算一致");
                using (var owner = owners.Acquire(fixture.Options.DevelopmentAccount, () => { }))
                {
                    var stored = repository.LoadCharacter(owner, 0);
                    long coins = stored.Inventory.Items.Where(item => item.Core.ItemId == JoustCatalog.KnightCoinId)
                        .Sum(item => (long)item.Core.Value);
                    That(coins == 10000 - 150, "下注真实扣除骑士币，余 " + coins + " 枚");
                }
                // 非法下注：金额 0
                peer.Send(1294, Betting(secondRider, 0, 0));
                peer.Expect(1, 1294, [1, 6, 0, 0, 0]);
                peer.Barrier();
                // 每个骑士各投 100（共 800）：保证冠军必定有本角色支援，结算必有奖励邮件。
                var riderIds = new List<byte>();
                for (int slotIndex = 0; slotIndex < 8; slotIndex++) riderIds.Add(pool.Body[6 + slotIndex * 5]);
                foreach (byte rider in riderIds)
                {
                    peer.Send(1294, Betting(rider, 0, 100));
                    peer.Expect(1, 1294, [1, 0, 0, 0, 0]);
                    peer.Expect(0, 14);
                    peer.Expect(0, 1246);
                    peer.Expect(0, 1245);
                }
                // 整点结算：时钟推进 1 小时后打开窗口 → 先邮件到达提醒(99)，再推送新回合奖池/名单。
                clock.Advance(TimeSpan.FromHours(2));
                peer.Send(1293);
                var mailAlarm = peer.Expect(0, 0x0063);
                That(mailAlarm.Body.Length == 2, "整点结算后推送邮件到达提醒");
                peer.Expect(0, 1246);
                peer.Expect(0, 1245);
                peer.Barrier();
                That(fixture.Query(
                        "SELECT round,winner,payout,pending FROM character_joust WHERE character_id=(SELECT id FROM characters WHERE name='JoustKnight')")
                    is [[long settledRound, long winner, long payout, long settledPending]] &&
                    (int)settledRound == round && winner is >= 0 && winner <= 12 && payout > 0 && settledPending == 0,
                    "整点回合切换后自动结算：冠军/赔付已落库且待结算清零");
                That(fixture.Query("SELECT COUNT(*) FROM mailbox_messages WHERE delivery_key LIKE 'event-joust:%'") is [[1L]],
                    "结算奖励已通过系统邮件投递");
                // 卖出骑士币：每枚返还 1000 无色小晶块（3037），不返还金币。
                InventoryItem coinStack;
                uint goldBefore;
                long crystalsBefore;
                var crystalKind = DfoServer.Game.Currency.CurrencyWallet.RewardKind(3037)
                    ?? throw new InvalidDataException("无色小晶块不是钱包货币");
                using (var owner = owners.Acquire(fixture.Options.DevelopmentAccount, () => { }))
                {
                    var live = repository.LoadCharacter(owner, 0);
                    coinStack = live.Inventory.Items.First(item => item.Core.ItemId == JoustCatalog.KnightCoinId);
                    goldBefore = checked((uint)live.Inventory.Gold);
                    crystalsBefore = live.Inventory.AccountWallet.Get(crystalKind);
                }
                int coinCountBefore = coinStack.Core.Value;
                peer.Send(22, Build(w =>
                {
                    w.Write((byte)0); w.Write(coinStack.Position.Index); w.Write(10); w.Write(1); w.Write(2);
                    w.Write(unchecked(2 * (coinStack.Position.Index + 10) + 1));
                }));
                peer.Expect(1, 22, Build(w =>
                {
                    w.Write((byte)1); w.Write(goldBefore); w.Write((byte)0); w.Write(coinStack.Position.Index); w.Write(10);
                }));
                peer.Expect(0, 14);
                peer.Barrier();
                using (var owner = owners.Acquire(fixture.Options.DevelopmentAccount, () => { }))
                {
                    var sold = repository.LoadCharacter(owner, 0);
                    long crystals = sold.Inventory.AccountWallet.Get(crystalKind);
                    int coins = sold.Inventory.Items.Where(item => item.Core.ItemId == JoustCatalog.KnightCoinId).Sum(item => item.Core.Value);
                    That(crystals == crystalsBefore + 9000, "卖出 10 枚骑士币返还 9000 无色小晶块（实际 " + crystals + "）");
                    That(coins == coinCountBefore - 10, "卖出后骑士币减少 10 枚（实际 " + coins + "）");
                }
            }
            else
            {
                peer.Send(1294, Betting(firstRider, 0, 100));
                peer.Expect(1, 1294, [1, 6, 0, 0, 0]);
                peer.Barrier();
            }
            // 1295 战绩：u32 0 + 固定 500 条；结算后首条为刚结算回合的冠军记录。
            peer.Send(1295);
            var history = peer.Expect(1, 1295);
            That(history.Body.Length == 5 + 500 * 7 && history.Body[0] == 1 && U32(history.Body, 1) == 0,
                "op1295 固定 500 条战绩占位且头字节成功标志");
            That(U16(history.Body, 5) == round && history.Body[7] <= 12,
                "过往战绩首条记录刚结算回合与冠军");
            peer.Barrier();
        }
        // 低等级角色下注被拒
        using (var peer = Open(fixture))
        {
            peer.Select(1);
            peer.Send(1294, Betting(firstRider, 0, 100));
            var rejected = peer.Expect(1, 1294);
            Bytes(rejected.Body, [1, 6, 0, 0, 0], "等级不足下注被拒");
            peer.Barrier();
        }
        await fixture.StopAsync();
        That(fixture.Query("PRAGMA integrity_check") is [["ok"]] &&
            fixture.Query("PRAGMA foreign_key_check").Length == 0, "马战回归后数据库完整");
    }

    static byte[] Betting(byte knight, uint slot, uint amount)
    {
        var body = new byte[9];
        body[0] = knight;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(1), slot);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(5), amount);
        return body;
    }

    static byte[] Prefixed(byte knight, uint slot, uint amount)
    {
        var prefix = new byte[13];
        var business = Betting(knight, slot, amount);
        var body = new byte[22];
        prefix.CopyTo(body, 0);
        business.CopyTo(body, 13);
        return body;
    }
}
