using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class GranForestTests
{
    private sealed class GhentTowns(int gate=183):ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>town==40&&area==7;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>AllowsPosition(to.Town,to.Area,level,to.X,to.Y);
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
        public int? DungeonGate(ushort town,ushort area)=>town==40&&area==7?gate:null;
    }
    private static Task GhentEntryLoop()=>FarmingEntryLoop(100000002,183,12121,96,[0,1]);
    private static Task MemoryLandEntryLoop()=>FarmingEntryLoop(100000177,184,12143,98,[1,2]);
    private static async Task FarmingChallengeEntryLoops()
    {
        foreach(uint id in LocalFarmingDungeonRules.ChallengeIds)
            await FarmingEntryLoop(id,LocalFarmingDungeonRules.Gate(id),id==100000214?(ushort)12121:(ushort)12143,100,[4,4],true);
    }
    private static async Task FarmingChallengeLowFameSelector()
    {
        foreach(uint id in LocalFarmingDungeonRules.ChallengeIds)
            await FarmingEntryLoop(id,LocalFarmingDungeonRules.Gate(id),id==100000214?(ushort)12121:(ushort)12143,100,[4,4],true,9884,true);
    }
    private static async Task LosChestFarmingEntryLoops()
    {
        await FarmingEntryLoop(100000176,184,12143,98,[1,2]);
        foreach(uint dungeon in new uint[]{100000178,100000179,100000180,100000181})
            await FarmingEntryLoop(dungeon,184,12143,100,[2,3]);
    }
    private static async Task FarmingEntryLoop(uint dungeonId,int gate,ushort requiredQuest,byte minimumLevel,byte[] difficulties,
        bool challenge=false,long? fameOverride=null,bool selectorOnly=false)
    {
        const string world="[dungeon]\n100000002 [is clear quest] 12121\n[/dungeon]\n";
        const string guide="[dungeon info]\n[dungeon index]\n100000002\n[difficulty]\n0\n[necessary questindex]\n12121\n[fatigue]\n8\n[/dungeon info]\n"
            +"[dungeon info]\n[dungeon index]\n100000002\n[difficulty]\n1\n[necessary questindex]\n12121\n[fatigue]\n8\n[/dungeon info]\n";
        const string dungeon="[minimum required level]\n96\n[basis level]\n135\n[difficulty level]\n1 1 0 0 0\n[use fatigue only start dungeon]\n8\n[/use fatigue only start dungeon]\n"
            +"[maze info]\n[size]\n2 1\n[greed]\n`BBEE`\n[map specification]\n`map` 0 0 100 `boss` 1 0 101\n[/map specification]\n[start map]\n0 0\n[/start map]\n[boss map]\n1 0\n[/boss map]\n";
        bool locked=challenge&&dungeonId is 100000199 or 100000209 or 100000210 or 100000211;
        ushort guideQuest=locked||dungeonId is >=100000178 and <=100000181?(ushort)12185:requiredQuest;
        uint guideId=challenge?dungeonId:LocalDungeonSpecialRewardRules.CounterDungeon(dungeonId);
        string actualWorld=world.Replace("100000002",dungeonId.ToString(),StringComparison.Ordinal).Replace("12121",requiredQuest.ToString(),StringComparison.Ordinal);
        if(locked)actualWorld+=$"[lock dungeon]\n{dungeonId} 12185\n[/lock dungeon]\n";
        string actualGuide=guide.Replace("[difficulty]\n1","[difficulty]\n"+difficulties[1],StringComparison.Ordinal)
            .Replace("[difficulty]\n0","[difficulty]\n"+difficulties[0],StringComparison.Ordinal)
            .Replace("100000002",guideId.ToString(),StringComparison.Ordinal).Replace("12121",guideQuest.ToString(),StringComparison.Ordinal);
        string actualDungeon=dungeon.Replace("\n96\n","\n"+minimumLevel+"\n",StringComparison.Ordinal);
        actualDungeon=actualDungeon.Replace("1 1 0 0 0",string.Join(" ",Enumerable.Range(0,5).Select(i=>difficulties.Contains((byte)i)?1:0)),StringComparison.Ordinal);
        if(challenge)
        {
            actualGuide="";
            actualDungeon=actualDungeon.Replace("0 0 0 0 1","1 1 0 0 0",StringComparison.Ordinal)
                +"[challenge dungeon]\n[limit party count]\n1\n[select dungeon normal disable]\n1\n[enter limit anti evil]\n"
                +"[flexible difficulty table]\n[difficulty]\n4\n[monsterapc diff table list]\n`one.tbl` `two.tbl` `` `` ``\n[/monsterapc diff table list]\n[/flexible difficulty table]\n";
        }
        var catalog=LocalDungeonCatalog.ParseFarmingResources(actualWorld,actualGuide,actualDungeon,id=>id==100?"":"[monster]\n51 1 0 100 200 0 1 1 `[fixed]` `[boss]`\n[/monster]\n",_=>true,dungeonId,gate);
        for(int choice=0;choice<difficulties.Length;choice++)
        {
            byte difficulty=difficulties[choice];ushort stage=challenge?(ushort)(choice+1):(ushort)0;
            RollbackAssetsStore? faults=null;
            await using var f=await Fixture.Create(new GhentTowns(gate),catalog,assetsFactory:s=>faults=new(s));
            var seeded=await SeedSky(f.Store,LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.SetItem(requiredQuest,1).SetItem(guideQuest,1)});
            var assets=await f.Store.ReadAssetsAsync(seeded,default);
            var preparedCharacter=seeded.Selected! with {Level=100};
            if(challenge)preparedCharacter=preparedCharacter with
            {
                Stats=preparedCharacter.Stats with
                {
                    Values=preparedCharacter.Stats.Values.SetItem("fame",fameOverride??10000)
                }
            };
            if(challenge&&fameOverride is {} fame&&fame<LocalFarmingDungeonRules.ChallengeFameRequirement)
            {
                var nativeSelection=catalog.GetForCharacter(gate,dungeonId,preparedCharacter,0,[],difficulty,(uint)0,stage);
                Check.True(nativeSelection is not null,
                    "Low-fame challenge must remain selectable so the native client check can run");
            }
            using(var write=await f.Store.PrepareGameplayChangeAsync(seeded,assets,preparedCharacter,assets,default))
            {write.Commit();seeded=write.ProposedAccount;}
            ushort id=seeded.Selected!.Id;await f.Store.ReleaseOwnerAsync(seeded.OwnerGuid,default);
            using var socket=await f.Open();await LocalEntryTests.List(socket);await Ready(socket,3);
            await LocalEntryTests.Send(socket,15,new byte[4],80);await LocalEntryTests.ReadExpected(socket,1,15,80);
            await LocalEntryTests.ReadExpected(socket,0,36,80);
            var selectorPermissions=await LocalEntryTests.ReadExpected(socket,0,5,80);
            if(challenge)
            {
                // The low-fame challenge remains native-selectable so the
                // client can run its PVF anti-evil/fame check. The permission
                // bit does not grant entry; C16 remains authoritative.
                var expected=new byte[7];
                BinaryPrimitives.WriteUInt16LittleEndian(expected,(ushort)1);
                BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(2),dungeonId);
                expected[6]=1;
                Check.Bytes(expected,selectorPermissions.Body);
            }
            await LocalEntryTests.ReadExpected(socket,0,27,80);
            byte[] body=Convert.FromHexString("02E1F5050100000000FFFF00000000000000000000");body[4]=difficulty;
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(5),stage);
            BinaryPrimitives.WriteUInt32LittleEndian(body,dungeonId);
            var before=f.Account;ushort fatigue=before.Selected!.Gameplay.Progression.Fatigue;
            if(selectorOnly)
            {
                await LocalEntryTests.Send(socket,16,body,81);
                Check.Bytes([0,4,0,0],(await LocalEntryTests.ReadExpected(socket,1,16,81)).Body);
                if(challenge&&fameOverride is {} lowFame&&lowFame<LocalFarmingDungeonRules.ChallengeFameRequirement)
                {
                    var notice=await LocalEntryTests.ReadExpected(socket,0,LocalServerNoticePackets.Opcode,81);
                    Check.Bytes(LocalServerNoticePackets.Announcement(
                        $"名望不足，挑战模式需要名望{LocalFarmingDungeonRules.ChallengeFameRequirement}。"),notice.Body);
                }
                Check.Equal(before,f.Account);Check.True(f.Owner.Snapshot.Get<LocalDungeonActorSpace>() is null);
                return;
            }
            if(challenge)
            {
                byte[] invalidStage=body.ToArray();BinaryPrimitives.WriteUInt16LittleEndian(invalidStage.AsSpan(5),3);
                await LocalEntryTests.Send(socket,16,invalidStage,81);
                Check.Bytes([0,4,0,0],(await LocalEntryTests.ReadExpected(socket,1,16,81)).Body);
                Check.Equal(before,f.Account);Check.True(f.Owner.Snapshot.Get<LocalDungeonActorSpace>() is null);
            }
            faults!.FailNextCommit=true;
            await LocalEntryTests.Send(socket,16,body,81);Check.Bytes([0,4,0,0],(await LocalEntryTests.ReadExpected(socket,1,16,81)).Body);
            Check.Equal(before,f.Account);Check.True(f.Owner.Snapshot.Get<LocalDungeonActorSpace>() is null);
            await LocalEntryTests.Send(socket,16,body,82);
            foreach(var (cls,op) in new (byte,ushort)[]{(0,9),(1,16),(0,5),(0,2),(0,2),(0,28),(0,29),(0,36),(0,2),(0,9),(0,120)})
            {
                var packet=await LocalEntryTests.ReadExpected(socket,cls,op,82);
                if(op==28){Check.Equal(dungeonId,BinaryPrimitives.ReadUInt32LittleEndian(packet.Body));Check.Equal(difficulty,packet.Body[4]);
                    Check.Equal(stage,BinaryPrimitives.ReadUInt16LittleEndian(packet.Body.AsSpan(5)));}
            }
            var run=f.Owner.Snapshot.Get<LocalDungeonState>()!;Check.Equal(difficulty,run.Definition!.Difficulty);
            Check.Equal(stage,run.Definition.ChallengeStage);
            if(challenge)
            {
                byte[] conflict=body.ToArray();BinaryPrimitives.WriteUInt16LittleEndian(conflict.AsSpan(5),(ushort)(stage==1?2:1));
                await LocalEntryTests.Send(socket,16,conflict,83);
                Check.Bytes([0,4,0,0],(await LocalEntryTests.ReadExpected(socket,1,16,83)).Body);
                Check.Equal(run,f.Owner.Snapshot.Get<LocalDungeonState>()!);
            }
            Check.Equal((ushort)(fatigue-8),f.Account.Selected!.Gameplay.Progression.Fatigue);long revision=f.Account.Selected.Revision;
            await LocalEntryTests.Send(socket,16,body,83);await LocalEntryTests.ReadExpected(socket,1,16,83);
            Check.Equal(run,f.Owner.Snapshot.Get<LocalDungeonState>()!);Check.Equal(revision,f.Account.Selected.Revision);
            await LocalEntryTests.Send(socket,37,new byte[8],84);await Until(socket,0,3);
            byte[] move=new byte[64];move[0]=1;
            await LocalEntryTests.Send(socket,45,move,85);await LocalEntryTests.ReadExpected(socket,1,45,85);
            await LocalEntryTests.ReadExpected(socket,0,29,85);await LocalEntryTests.ReadExpected(socket,0,36,85);
            Check.Equal((ushort)(fatigue-8),f.Account.Selected.Gameplay.Progression.Fatigue);Check.Equal(revision,f.Account.Selected.Revision);
            await LocalEntryTests.Send(socket,37,new byte[8],86);await Until(socket,0,3);
            Check.Equal((byte)135,f.Owner.Snapshot.Get<LocalDungeonState>()!.Room!.Monsters.Single().Level);
            socket.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
            using var reconnect=await f.Open();await LocalEntryTests.List(reconnect,90);await Ready(reconnect,91);
            Check.Equal((ushort)(fatigue-8),f.Account.Selected!.Gameplay.Progression.Fatigue);
            Check.Equal((ushort)40,f.Account.Selected.Town);Check.Equal((ushort)7,f.Account.Selected.Area);
            Check.True(f.Owner.Snapshot.Get<LocalDungeonState>() is null or {Phase:LocalDungeonPhase.Idle});
        }
    }
}
