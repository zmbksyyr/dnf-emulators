using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    public static IEnumerable<(string,Func<Task>)> FarmingCountCases()
    {
        yield return("Farming daily reward identities retain legacy JSON and bind Dark Temple aliases to one counter",FarmingCountIdentities);
        yield return("Farming shared daily receipts count both Dark Temple aliases and reject cross-dungeon or broken source facts",FarmingSharedReceipts);
        yield return("Farming daily count projection sends five canonical rows without writing and rejects alias or duplicate rows",FarmingCountProjection);
        yield return("Farming native1734 five-row snapshot and native12 names preserve independent byte vectors",FarmingCountWire);
        yield return("Black Crow daily four independent PVF cards share difficulty and refresh on reset",BlackCrowDailyCards);
    }

    private static async Task BlackCrowDailyCards()
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
            Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var f=await Seed("black-crow-four-cards");var clock=new SpecialClock();var gold=new CardRewards(37);
        var special=new LocalGhentSpecialRewardCatalog(resources,new LocalPvfItemTemplates(resources));
        uint[] ids=[100000522,100000523,100000524,100000525];
        var definitions=ids.Select(id=>f.Run.Definition! with {Id=id,SelectableDifficulties=[0,2]}).ToArray();
        special.Prepare(definitions);
        var counts=new LocalDungeonSpecialRewardCountExecutor(f.Store,special,new FoundationExecutor(),clock);
        async Task<byte[]> Remaining()
        {
            var effect=await counts.ExecuteAsync(new LocalDungeonSpecialRewardCountCommand(),f.Context,default);
            var rows=((LocalDungeonSpecialRewardCountOutcome)effect.Outcome!).Rows;
            return LocalDungeonSpecialRewardPackets.Remaining(rows.Select(r=>(r.Dungeon,r.Remaining)).ToArray());
        }
        var expected=Convert.FromHexString("040AE3F505010BE3F505010CE3F505010DE3F50501");
        Check.Bytes(expected,await Remaining());
        foreach(uint weekly in LocalBlackCrowCounts.Dungeons)Check.True(!LocalDungeonSpecialRewardRules.Supported(weekly));
        for(int round=0;round<=ids.Length;round++)
        {
            int index=round%ids.Length;bool repeat=round==ids.Length;
            var def=definitions[index] with {Difficulty=repeat||index%2==1?(byte)2:(byte)0};
            f.Settlement=null;f.Pending=LocalDungeonPendingConfirmationState.Empty;
            f.Run=new(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,162,[def.Id],def,(uint)round)
                {RunId=Guid.NewGuid(),ActorFirst=checked((ushort)(402+round*4)),Room=def.Start,RewardLevel=1,
                    StartedAtTimestamp=System.Diagnostics.Stopwatch.GetTimestamp(),Visited=[((byte)0,(byte)0)],
                    InitializedRooms=[((byte)0,(byte)0)]};
            ushort boss=checked((ushort)(f.Run.ActorFirst+1));
            await Kill(f,f.Run.ActorFirst);await Kill(f,boss);
            await Execute(f,Confirmation(boss,f.Account.Selected.Id));
            await Execute(f,Play(),rewards:gold,specialRewards:special,timeProvider:clock);
            var frozen=LocalDungeonSettlementRules.ReadResult(f.Assets,f.Run,LocalDungeonSettlementRules.ReadEntry(f.Account,f.Assets,f.Run));
            var plan=frozen.SpecialReward!;
            Check.Equal(def.Id,plan.DungeonId);Check.Equal((byte)1,plan.Limit);Check.Equal(repeat?(byte)0:(byte)1,plan.Ordinal);
            if(repeat)Check.True(plan.Items.IsEmpty);
            else Check.True(plan.Items.Any(i=>i.Template.TemplateId is 10319615 or 490023247));
            Check.Bytes(expected,await Remaining());
            await Execute(f,new LocalDungeonCardLayoutCommand(),rewards:gold,specialRewards:special,timeProvider:clock);
            await Execute(f,Free(),rewards:gold,specialRewards:special,timeProvider:clock);
            var receipt=f.Assets.Receipts[LocalDungeonSettlementRules.FreeCardKey(f.Run)];
            LocalDungeonSpecialRewardRules.ValidateGrants(plan,receipt.Grants);
            expected[(index+1)*5]=0;
            Check.Bytes(expected,await Remaining());
            long revision=f.Assets.Revision;
            await Execute(f,Free(true),rewards:gold,specialRewards:special,timeProvider:clock);
            Check.Equal(revision,f.Assets.Revision);
        }
        clock.Now=clock.Now.AddDays(1);
        Check.Bytes(Convert.FromHexString("040AE3F505010BE3F505010CE3F505010DE3F50501"),await Remaining());
    }

    private static Task FarmingCountIdentities()
    {
        foreach(var (dungeon,policy) in new (uint,string)[]
        {
            (100000002,"LocalGhentResourceSpecial/v1"),(100000176,"LocalMineOfAbyssResourceSpecial/v1"),
            (100000177,"LocalMemoryLandResourceSpecial/v1"),(100000178,"LocalCryptOfPainResourceSpecial/v1"),
            (100000179,"LocalDarkTempleResourceSpecial/v1"),(100000180,"LocalDarkTempleResourceSpecial/v1"),
            (100000181,"LocalDarkTempleResourceSpecial/v1")
        })
        {
            Check.True(LocalDungeonSpecialRewardRules.Supported(dungeon));
            Check.Equal(policy,LocalDungeonSpecialRewardRules.PolicyFor(dungeon));
            var plan=FarmingRulePlan(dungeon,1);LocalDungeonSpecialRewardRules.Validate(plan);
            Check.Equal(dungeon,LocalDungeonSpecialRewardRules.Dungeon(plan));
        }
        foreach(uint unsupported in new uint[]{0,100000175,100000182,uint.MaxValue})
        {
            Check.True(!LocalDungeonSpecialRewardRules.Supported(unsupported));
            Check.Throws<InvalidDataException>(()=>LocalDungeonSpecialRewardRules.CounterDungeon(unsupported));
        }
        var ghent=new LocalDungeonSpecialRewardPlan("LocalGhentResourceSpecial/v1",new('E',64),20261016,6,0,0,[]);
        string legacy=JsonSerializer.Serialize(ghent);
        Check.True(!legacy.Contains("DungeonId",StringComparison.Ordinal));
        Check.Equal(100000002U,LocalDungeonSpecialRewardRules.Dungeon(JsonSerializer.Deserialize<LocalDungeonSpecialRewardPlan>(legacy)!));
        Check.Equal(legacy,JsonSerializer.Serialize(JsonSerializer.Deserialize<LocalDungeonSpecialRewardPlan>(legacy)));
        var memory=FarmingRulePlan(100000177,1);
        Check.True(JsonSerializer.Serialize(memory).Contains("\"DungeonId\":100000177",StringComparison.Ordinal));
        Check.Equal("dungeon-special:100000002:20261016:1",LocalDungeonSpecialRewardRules.Key(20261016,1));
        Check.Equal("dungeon-special:100000177:20261016:1",LocalDungeonSpecialRewardRules.Key(20261016,1,100000177));
        foreach(uint dungeon in new uint[]{100000179,100000180,100000181})
        {
            Check.Equal(100000179U,LocalDungeonSpecialRewardRules.CounterDungeon(dungeon));
            Check.Equal("dungeon-special:100000179:20261016:1",LocalDungeonSpecialRewardRules.Key(20261016,1,dungeon));
        }
        Check.Throws<InvalidDataException>(()=>LocalDungeonSpecialRewardRules.Validate(memory with {DungeonId=100000179}));
        return Task.CompletedTask;
    }

    private static LocalDungeonSpecialRewardPlan FarmingRulePlan(uint dungeon,byte ordinal)
    {
        uint counter=LocalDungeonSpecialRewardRules.CounterDungeon(dungeon);
        byte limit=counter==100000002?(byte)6:counter is 100000176 or 100000177?(byte)3:(byte)2;
        var grant=LocalGiftBoxRules.Grant(SpecialMaterial(10313057),1,DateTimeOffset.Parse("2026-10-16T13:00:00Z"));
        return new(LocalDungeonSpecialRewardRules.PolicyFor(dungeon),new('E',64),20261016,limit,ordinal,10313358,
            [new(grant.Template,grant.Count,grant.Attributes,grant.Raw119,[])])
            {DungeonId=dungeon==100000002?0:dungeon};
    }

    private static LocalAssetsSnapshot AddFarmingRuleReceipt(LocalAssetsSnapshot assets,uint dungeon,byte ordinal)
    {
        var run=LocalDungeonState.Empty with {Owner=assets.Owner,Epoch=assets.Epoch,CharacterId=assets.CharacterId,RunId=Guid.NewGuid()};
        var plan=FarmingRulePlan(dungeon,ordinal);
        var free=LocalDungeonSettlementRules.FreeCardReceipt(run,new("LocalGuideGold/v1",new('D',64),37),plan) with
        {
            Revision=ordinal,
            Grants=[new(Guid.NewGuid(),10313057,0,121,1)]
        };
        string counter=LocalDungeonSpecialRewardRules.Key(plan.Day,ordinal,dungeon);
        return assets with {Receipts=assets.Receipts.Add(free.Key,free).Add(counter,free with {Key=counter})};
    }

    private static Task FarmingSharedReceipts()
    {
        var empty=new LocalAssetsSnapshot(Guid.NewGuid(),1,7,10,[]);
        var first=AddFarmingRuleReceipt(empty,100000180,1);
        foreach(uint dungeon in new uint[]{100000179,100000180,100000181})
            Check.Equal((byte)1,LocalDungeonSpecialRewardRules.Used(first,20261016,dungeon));
        var both=AddFarmingRuleReceipt(first,100000181,2);
        foreach(uint dungeon in new uint[]{100000179,100000180,100000181})
        {
            Check.Equal((byte)2,LocalDungeonSpecialRewardRules.Used(both,20261016,dungeon));
            Check.Equal((byte)0,LocalDungeonSpecialRewardRules.Used(both,20261017,dungeon));
        }
        foreach(uint dungeon in new uint[]{100000002,100000176,100000177,100000178})
            Check.Equal((byte)0,LocalDungeonSpecialRewardRules.Used(both,20261016,dungeon));
        string key=LocalDungeonSpecialRewardRules.Key(20261016,1,100000179);
        var receipt=both.Receipts[key];
        var input=JsonSerializer.Deserialize<LocalDungeonFreeCardReceiptInput>(receipt.Input)!;
        string freeKey=LocalDungeonSettlementRules.FreeCardKey(LocalDungeonState.Empty with
            {Owner=input.Owner,Epoch=input.Epoch,CharacterId=input.CharacterId,RunId=input.RunId});
        var crossed=receipt with {Input=JsonSerializer.Serialize(input with {SpecialReward=FarmingRulePlan(100000176,1)})};
        var forged=both with {Receipts=both.Receipts.SetItem(key,crossed).SetItem(freeKey,crossed with {Key=freeKey})};
        Check.Throws<InvalidDataException>(()=>LocalDungeonSpecialRewardRules.Used(forged,20261016,100000180));
        Check.Throws<InvalidDataException>(()=>LocalDungeonSpecialRewardRules.Used(both with {Receipts=both.Receipts.Remove(freeKey)},20261016,100000181));
        Check.Throws<InvalidDataException>(()=>LocalDungeonSpecialRewardRules.Used(both with {Receipts=both.Receipts.Remove(key)},20261016,100000179));
        Check.Throws<InvalidDataException>(()=>LocalDungeonSpecialRewardRules.Used(both with
            {Receipts=both.Receipts.SetItem(key,receipt with {Grants=[]})},20261016,100000179));
        return Task.CompletedTask;
    }

    private sealed class FarmingCountCatalog(ImmutableArray<LocalDungeonSpecialRewardLimit> limits) : ILocalDungeonSpecialRewardCatalog
    {
        public byte GhentDailyLimit=>limits.FirstOrDefault(row=>row.Dungeon==100000002)?.Limit??0;
        public ImmutableArray<LocalDungeonSpecialRewardLimit> DailyLimits=>limits;
        public LocalDungeonSpecialRewardPlan? Plan(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,DateTimeOffset now)
            =>throw new InvalidOperationException("Count projection must not plan a reward");
    }
    private static async Task FarmingCountProjection()
    {
        var f=await Seed("farming-five-counts");var clock=new SpecialClock();
        ImmutableArray<LocalDungeonSpecialRewardLimit> limits=[new(100000179,2),new(100000177,3),new(100000002,6),new(100000178,2),new(100000176,3)];
        var executor=new LocalDungeonSpecialRewardCountExecutor(f.Store,new FarmingCountCatalog(limits),new FoundationExecutor(),clock);
        string before=JsonSerializer.Serialize(f.Assets);
        Sql(f.Path,"CREATE TRIGGER farming_count_readonly BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'count projection wrote'); END");
        var effect=await executor.ExecuteAsync(new LocalDungeonSpecialRewardCountCommand(),f.Context,default);
        Check.True(effect.Prepared is null);Check.True(effect.Outcome!.StateChanges.IsEmpty);
        var count=(LocalDungeonSpecialRewardCountOutcome)effect.Outcome;
        Check.True(count.Rows.Select(row=>row.Dungeon).SequenceEqual(new uint[]{100000002,100000176,100000177,100000178,100000179}));
        Check.True(count.Rows.Select(row=>row.Remaining).SequenceEqual(new byte[]{6,3,3,2,2}));
        Check.Equal(before,JsonSerializer.Serialize(await f.Store.ReadAssetsAsync(f.Account,default)));
        foreach(var invalid in new ImmutableArray<LocalDungeonSpecialRewardLimit>[]
        {
            [new(100000179,2),new(100000180,2)],[new(100000180,2)],[new(100000181,2)],
            [new(100000176,3),new(100000176,3)],[..limits,new(100000182,2)],
            [new(100000176,0)],[new(100000178,33)]
        })
            await Check.ThrowsAsync<InvalidDataException>(async()=>await new LocalDungeonSpecialRewardCountExecutor(f.Store,
                new FarmingCountCatalog(invalid),new FoundationExecutor(),clock)
                .ExecuteAsync(new LocalDungeonSpecialRewardCountCommand(),f.Context,default));
    }

    private static Task FarmingCountWire()
    {
        Check.Bytes(Convert.FromHexString("0502E1F50506B0E1F50503B1E1F50503B2E1F50502B3E1F50502"),
            LocalDungeonSpecialRewardPackets.Remaining([(100000002,6),(100000176,3),(100000177,3),(100000178,2),(100000179,2)]));
        Check.Bytes(Convert.FromHexString("0202E1F50506B1E1F50503"),LocalDungeonSpecialRewardPackets.Remaining([(100000002,6),(100000177,3)]));
        Check.Bytes(Convert.FromHexString("000000001B000000CEDEB5D7BFD3B5C0B5D8CFC2B3C7BDB1C0F8BBB9CAA332B4CEA1A300000000"),
            LocalDungeonSpecialRewardPackets.RemainingMessage(100000176,2));
        Check.Bytes(Convert.FromHexString("000000001D000000CDB4BFE0B5D8CFC2CAD2B5D8CFC2B3C7BDB1C0F8BBB9CAA332B4CEA1A300000000"),
            LocalDungeonSpecialRewardPackets.RemainingMessage(100000178,2));
        foreach(uint dungeon in new uint[]{100000179,100000180,100000181})
            Check.Bytes(Convert.FromHexString("000000001B000000B0B5BADAC9F1B5EEB5D8CFC2B3C7BDB1C0F8BBB9CAA332B4CEA1A300000000"),
                LocalDungeonSpecialRewardPackets.RemainingMessage(dungeon,2));
        foreach(var (dungeon,name) in new (uint,string)[]{(100000002,"根特皇宫"),(100000176,"无底坑道"),
            (100000177,"记忆之地"),(100000178,"痛苦地下室"),(100000179,"暗黑神殿"),(100000180,"暗黑神殿"),(100000181,"暗黑神殿"),
            (100000522,"荆棘乐园"),(100000523,"德洛斯矿山外围"),(100000524,"远古墓地"),(100000525,"绝望摇篮")})
            foreach(byte remaining in new byte[]{1,0})
            {
                var reader=new PacketReader(LocalDungeonSpecialRewardPackets.RemainingMessage(dungeon,remaining));
                Check.Equal((byte)0,reader.U8());Check.Equal((ushort)0,reader.U16());Check.Equal((byte)0,reader.U8());
                Check.Equal($"{name}地下城奖励还剩{remaining}次。",System.Text.Encoding.GetEncoding(936).GetString(reader.Block(200)));
                Check.Equal(0U,reader.U32());reader.End();
            }
        foreach(var invalid in new (uint Dungeon,byte Remaining)[][]
        {
            [],[(100000180,2)],[(100000181,2)],[(100000179,2),(100000179,1)],[(100000176,33)],
            [(100000002,6),(100000176,3),(100000177,3),(100000178,2),(100000179,2),(100000180,2)]
        })Check.Throws<ProtocolException>(()=>LocalDungeonSpecialRewardPackets.Remaining(invalid));
        Check.Throws<ProtocolException>(()=>LocalDungeonSpecialRewardPackets.RemainingMessage(100000182,2));
        Check.Throws<ProtocolException>(()=>LocalDungeonSpecialRewardPackets.RemainingMessage(100000178,33));
        return Task.CompletedTask;
    }
}
