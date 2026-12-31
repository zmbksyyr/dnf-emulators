using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class PlayPolicyTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("GM quota page reads and restores the receipts the dungeons themselves count",Quotas);
        yield return ("GM rate settings load from the player database and scale fatigue and entry costs",Costs);
        yield return ("GM Wisdom rates move the epic and mythic intervals and stay replayable",Wisdom);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return ("GM equipment and world rates change actual PVF rolls and stay frozen for a started run",Drops);
     yield return ("GM guaranteed Wisdom epic and mythic always carry a real item",Guaranteed);}

    private static Task Costs()
    {
        string path=Path.Combine(Program.Work,$"play-policy-{Guid.NewGuid():N}.db");
        using(var db=new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            db.Open();
            using var command=db.CreateCommand();
            command.CommandText="CREATE TABLE marker(id INTEGER)";command.ExecuteNonQuery();
            Check.Equal(LocalPlayPolicy.Original,LocalPlayPolicyStore.Load(path));
            command.CommandText="""
                CREATE TABLE native_play_policy(id INTEGER PRIMARY KEY,equipment_drop_percent,world_drop_percent,fatigue_multiplier,
                    wisdom_epic_drop_percent,wisdom_mythic_drop_percent,free_entry_materials,ignore_entry_limits);
                INSERT INTO native_play_policy VALUES(1,200,300,0,400,500,1,1);
                """;
            command.ExecuteNonQuery();
        }
        var loaded=LocalPlayPolicyStore.Load(path);
        using(var db=new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            db.Open();using var command=db.CreateCommand();
            command.CommandText="UPDATE native_play_policy SET wisdom_mythic_drop_percent=10000";command.ExecuteNonQuery();
        }
        Check.Equal(LocalPlayPolicy.GuaranteedMythic,LocalPlayPolicyStore.Load(path).Mythic);
        Check.Equal(new LocalPlayPolicy(200,300,400,500,0,true,true),loaded);
        try
        {
            var now=DateTimeOffset.UtcNow;
            var full=LocalProgressionRules.RefreshFatigue(new(0,13,0,0,156,156,0,100,80),now);
            ushort After(ushort cost)=>LocalProgressionRules.ChargeFatigue(full,now,true,cost:cost).Fatigue;
            Check.Equal((ushort)(full.Fatigue-8),After(8));
            LocalPlayPolicy.Current=new(Fatigue:3);Check.Equal((ushort)(full.Fatigue-24),After(8));
            LocalPlayPolicy.Current=loaded;Check.Equal(full.Fatigue,After(8));
            // 没有材料也能入场，次数照常记账但不拦。
            var account=LocalAccountSnapshot.Empty(Guid.NewGuid());
            var assets=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,1,0,[]);
            var room=new LocalDungeonRoom(0,0,100,[]);
            var plain=new LocalDungeonDefinition(3,1,0,0,0,room){Rooms=[room],ResourceHash=new('A',64),EntryMaterialId=10,EntryMaterialCount=5};
            Check.True(LocalDungeonEntryMaterials.Pay(account,assets,plain) is not null);
            LocalPlayPolicy.Current=LocalPlayPolicy.Original;
            Check.True(LocalDungeonEntryMaterials.Pay(account,assets,plain) is null);
            var rift=plain with {EntryOptions=new([],[],0,1)};
            var spent=assets with {Receipts=assets.Receipts.Add($"rift-entry:v1:3:{LocalProgressionRules.DayKey(now)}:1",new("x","x","admitted"))};
            Check.True(LocalDungeonEntryMaterials.Pay(account,spent,rift,out var reason,now) is null);
            Check.Equal(LocalDungeonRejection.DailyEntriesExhausted,reason);
            LocalPlayPolicy.Current=new(UnlimitedEntries:true);
            LocalDungeonEntryMaterials.Pay(account,spent,rift,out reason,now);
            Check.Equal(LocalDungeonRejection.MaterialUnavailable,reason);
        }
        finally{LocalPlayPolicy.Current=LocalPlayPolicy.Original;}
        return Task.CompletedTask;
    }

    private static Task Wisdom()
    {
        int Count(byte pool,int epic,int mythic)=>Enumerable.Range(0,10_000).Count(n=>LocalWisdomRules.Pool((uint)n*100,false,epic,mythic)==pool);
        Check.Equal(1000,Count(2,100,100));Check.Equal(6,Count(3,100,100));
        Check.Equal(3000,Count(2,300,100));Check.Equal(600,Count(3,100,10000));
        Check.Equal(0,Count(2,0,0)+Count(3,0,0));
        // 史诗加到必掉时仍给神话留出原来的位置。
        Check.Equal(6,Count(3,10000,100));Check.Equal(9994,Count(2,10000,100));
        Check.Equal(10_000,Count(3,100,LocalPlayPolicy.GuaranteedMythic));Check.Equal(10_000,Count(3,10000,LocalPlayPolicy.GuaranteedMythic));
        return Task.CompletedTask;
    }

    private static Task Guaranteed()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var items=new LocalPvfItemTemplates(provider);
        var catalog=new LocalWisdomEquipmentCatalog(provider,items,new LocalOculusBossEquipmentCatalog(provider,items));catalog.Prepare();
        for(uint seed=1;seed<=500;seed++)
        {
            var mythic=catalog.Plan(seed,false,default(LocalWisdomBuff),100,LocalPlayPolicy.GuaranteedMythic);
            Check.True(mythic.Pool==3&&mythic.Reward?.Mythology is not null);
            var epic=catalog.Plan(seed,false,default(LocalWisdomBuff),LocalPlayPolicy.Maximum,100);
            Check.True(epic.Pool is 2 or 3&&epic.Reward is not null);
        }
        return Task.CompletedTask;
    }

    private static Task Drops()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var items=new LocalPvfItemTemplates(provider);
        static bool Common(LocalDungeonMonster monster)=>monster is {BlocksRoom:true,Dummy:false,Type:0,Level:>=5,AiScriptIndex:null};
        var (definition,room)=new LocalDungeonCatalog(provider).PreparedDefinitions().Where(row=>!row.DisableDrops)
            .SelectMany(row=>LocalDungeonNavigation.OrderedRooms(row).Select(room=>(row,room))).First(pair=>pair.room.Monsters.Any(Common));
        int index=room.Monsters.Select((monster,n)=>(monster,n)).First(row=>Common(row.monster)).n;
        var ordinary=new LocalDungeonDropCatalog(provider,items);ordinary.Prepare([definition]);
        var world=new LocalAwakeningMaterialDropCatalog(provider,items);world.Prepare([definition]);
        LocalDungeonState Run(uint seed,LocalPlayPolicy policy)=>new(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,2,[definition.Id],definition,seed)
            {RunId=new Guid((int)seed,1,2,3,4,5,6,7,8,9,10),Room=room,ActorFirst=402,Policy=policy};
        (int Equipment,int World) Sample(LocalPlayPolicy policy)
        {
            int equipment=0,materials=0;
            for(uint seed=1;seed<=1200;seed++)
            {
                var run=Run(seed,policy);ushort actor=checked((ushort)(LocalDungeonNavigation.ActorBase(run)+index));
                equipment+=ordinary.Roll(run,actor,room.Monsters[index]).Count(row=>row.Template is {Kind:not LocalItemKind.Stackable});
                materials+=world.Roll(run,actor,room.Monsters[index]).Length;
            }
            return (equipment,materials);
        }
        LocalPlayPolicy[] policies=[LocalPlayPolicy.Original,new(0,0),new(1000,500),new(10000,10000)];
        var rows=new (int Equipment,int World)[policies.Length];
        Parallel.For(0,policies.Length,n=>rows[n]=Sample(policies[n]));
        Console.WriteLine($"RATES dungeon={definition.Id} level={room.Monsters[index].Level} "+string.Join(" ",rows));
        Check.Equal(0,rows[1].Equipment);Check.True(rows[1].World<rows[0].World);
        Check.True(rows[2].Equipment>rows[0].Equipment*5&&rows[3].Equipment>rows[2].Equipment*3);
        Check.True(rows[2].World>rows[0].World*3&&rows[3].World>rows[2].World);
        // 开局后再改设置，本局结果不变。
        var started=Run(9,LocalPlayPolicy.Original);
        ushort first=checked((ushort)(LocalDungeonNavigation.ActorBase(started)+index));
        var before=ordinary.Roll(started,first,room.Monsters[index]);
        try
        {
            LocalPlayPolicy.Current=new(0,0);
            Check.True(before.SequenceEqual(ordinary.Roll(started,first,room.Monsters[index])));
            Check.True(new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,2,[3],definition,1).Policy.Equipment==0);
            Check.True(ordinary.Preview(definition,room,room.Monsters[index]).Items.All(row=>row.Source!="普通掉落"||items.Get(row.Item)?.Kind is null or LocalItemKind.Stackable));
        }
        finally{LocalPlayPolicy.Current=LocalPlayPolicy.Original;}
        return Task.CompletedTask;
    }

    private static Task Quotas()
    {
        var now=new DateTimeOffset(2026,10,10,12,0,0,TimeSpan.FromHours(8));
        var p=LocalOculusEntryRules.Periods(now);long day=LocalProgressionRules.DayKey(now);
        string Id()=>Guid.NewGuid().ToString("N");
        string[] keys=
        [
            $"siroco:day:{p.Day}",$"siroco:week:{p.Week}:1",$"siroco:week:{p.Week}:2:first",$"siroco:clear:v1:{Id()}",
            $"ozma-normal:day:{p.Day}",$"ozma-normal:week:{p.Week}:1",$"ozma-normal:week:{p.Week}:2",
            $"evildom-entry:{p.Week}:{p.Day}:{Id()}",
            $"crow-entry:{p.Week}:{p.Day-1}:{Id()}",$"crow-entry:{p.Week}:{p.Day}:{Id()}",$"crow-card:{p.Week}:{p.Day}:{Id()}",
            $"exile-entry:{p.Week}:{p.Day-1}:{Id()}",$"exile-entry:{p.Week}:{p.Day}:{Id()}",$"exile-card:{p.Week}:{Id()}",$"exile-boss:{p.Week}:{Id()}",
            $"rift-entry:v1:316:{day}:1",$"rift-entry:v1:316:{day-1}:1"
        ];
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,10,[])
            {Receipts=keys.ToImmutableDictionary(key=>key,key=>new LocalRewardReceipt(key,"mode=1","admitted"){Revision=10})};
        var before=LocalEntryQuotas.Read(assets,now).ToDictionary(row=>row.Key);
        void Used(string key,int daily,int? weekly,int? reward)
        {
            var row=before[key];
            Check.True((row.DailyUsed,row.WeeklyUsed,row.RewardUsed)==(daily,weekly,reward),key+" "+row.Summary);
        }
        Used("raid:siroco",1,1,null);Used("raid:ozma",1,2,null);Used("weekly:evildomwar",1,1,null);
        Used("weekly:black1",1,2,1);Used("weekly:exile",1,2,1);Used("weekly:rift",1,null,null);
        // 只重置一项时别的不动。
        var one=LocalEntryQuotas.Reset(assets,["weekly:evildomwar"],now);
        Check.True(LocalEvildomWarAdmission.Read(one,now) is {Daily:1,Weekly:1});
        Check.Equal(2,LocalEntryQuotas.Read(one,now).Count(row=>row.Key.StartsWith("raid:")&&!row.Empty));
        var all=LocalEntryQuotas.Reset(assets,before.Values.Where(row=>!row.Empty).Select(row=>row.Key),now);
        Check.True(LocalEntryQuotas.Read(all,now).All(row=>row.Empty));
        Check.True(LocalBlackCrowCounts.Read(all,now) is {DailyRemaining:1,WeeklyRemaining:2,RewardRemaining:1});
        Check.True(LocalExileCounts.Read(all,now) is {DailyUsed:0,WeeklyUsed:0,BossUsed:0});
        // 通关、入场历史和昨天的计数保留；版本递增且凭证不超过角色版本。
        Check.True(keys.Where(key=>key.Contains(":clear:")||key.Contains("-entry:"+p.Week)||key.Contains($":{day-1}:")).All(all.Receipts.ContainsKey));
        Check.True(all.Revision>10&&all.Receipts.Values.All(row=>row.Revision<=all.Revision));
        return Task.CompletedTask;
    }
}
