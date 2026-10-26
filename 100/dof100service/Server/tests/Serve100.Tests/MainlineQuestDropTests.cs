using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MainlineQuestDropTests
{
    private const uint Item=10164820,Code=900;
    private static readonly ushort[] Supported=[3229,3233,3284,3291,3293,3297,3453,3459,3481,3489,3524,3545,3594,3597,3632,3635,3661,3668,3669,3710,3735,3747,6925];
    private static readonly ushort[] SideSupported=[12184,12191,12192,12193,12194,12195,13607,13611,13612,5651,5652,5653,5654,6053,6056,6059,7342];
    private static LocalItemTemplate Template(uint id=Item,uint stack=100)=>new(id,LocalItemKind.Stackable,177,232,ushort.MaxValue,stack,0,1,ushort.MaxValue,new('C',64));
    private static string Text(byte kind=1,byte rate=100,uint count=2,int cap=2)=>LocalGameplayRulesTests.MeetNpc.Replace("normal","epic")
        .Replace("meet npc","seeking").Replace("100\n[/int data]",$"{Item} 2\n[/int data]")
        +(kind==1?$"[monster reward item]\n{Code} 14 -1 {Item} {count} {rate} {cap}\n[/monster reward item]\n"
        :$"[enemy reward item]\n{Code} {kind} 14 -1 {Item} {count} {rate} {cap}\n[/enemy reward item]\n");
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Mainline quest drops parse complete bounded source rows and retain source kinds for all supported mainline collections",Grammar);
        yield return("Mainline quest drops preserve deterministic trials caps active hash and source kind",Planning);
        foreach(byte kind in new byte[]{1,2,3})
        {
            byte source=kind;
            yield return($"Mainline quest drops kind{kind} commit item death and completion once with rollback and permanent replay",()=>Transaction(source));
        }
        yield return("Monster quest material grant and ground equipment share death without blocking pickup",()=>QuestAndGroundPickup(1));
        yield return("Passive quest material grant and ground equipment share death without blocking pickup",()=>QuestAndGroundPickup(3));
        yield return("Legacy passive ground receipt keeps its frozen alias and quest grants while allowing one pickup",()=>QuestAndGroundPickup(3,true));
        yield return("Mainline quest drops repeated passive template v2 preserves hunt counts and once-per-room receipts",()=>Transaction(3,true));
        yield return("Mainline quest drops repeated passive full bag does not consume the room template opportunity",()=>FullBag(true));
        yield return("Mainline quest drops Host projects committed absolute inventory and idempotent replay",Projection);
        yield return("Mainline quest drops full quest bag rejects death atomically and retry retains original trials",()=>FullBag());
        yield return("Mainline dungeon collection claim debits materials atomically and rejects wrong sources missing items and stale runs",DungeonClaim);
        yield return("Multi-dungeon collection claim accepts its local source and preserves atomic debit rollback and replay",()=>DungeonClaim(true));
        yield return("PVF ordinary side collection quests retain their monster item sources",SideGrammar);
        yield return("Harlem collection quest item cores keep the native quest subtype and reject altered ownership",HarlemCollectionTemplate);
        yield return("Mission collection admission preserves daily repeat and event boundaries",MissionGrammar);
        yield return("Mission collection quest item cores reject altered container use and duplicate fields",MissionTemplates);
        yield return("Mission death material and completion retain rollback reopen and permanent replay",()=>Transaction(1,mission:true));
        yield return("PVF selected ordinary difficulty reaches collection death transaction without changing its rate",OrdinaryDifficultyCollection);
        yield return("Mission collection selected maze reaches its existing death and permanent material receipt",MissionCollectionMaze);
        yield return("Collection difficulty preserves PVF pairs and excludes lower unrelated and disabled sources",CollectionDifficulties);
        yield return("Legacy quest drop receipts retain frozen v1 draws and exact difficulty rules",LegacyDropReceipts);
        yield return("Achievement collection on a designated difficulty commits without clear card rewards",()=>Transaction(1,awakening:true));
        yield return("Daily collection periods preserve unfinished progress and never reopen on a backward clock",DailyPeriods);
        yield return("Daily collection death and claims persist once per day across rollback reopen and next-day acceptance",DailyClaims);
        yield return("Quest rune reward acquisition preserves intact cores and rejects altered use or ownership metadata",DailyRuneRewards);
        yield return("Collection selectable rewards preserve original wire row indexes and branch qualification",SelectionRows);
        yield return("Collection selectable reward claims debit once and preserve choice across rollback reopen and replay",SelectionClaims);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("All actual non-event quest source declarations retain every row rate quantity cap and prepared quest item",ActualCompleteSourceCoverage);
        yield return("Actual6405 collection sources and fixed selectable talisman rewards prepare intact",ActualSelectionQuest);
        yield return("Actual3229 collection25 belongs to dungeon31 and permits its completed dungeon claim qualification",()=>ActualCollection(3229,25,31));
        yield return("Actual3233 spider legs30 belong to dungeon32 and permit its completed dungeon claim qualification",()=>ActualCollection(3233,30,32));
        yield return("Actual six mining collection quests accept both PVF alternative dungeons without mixing source rows",ActualAlternativeDungeons);
        yield return("Actual5654 acceptance chalice and six blood sources retain their declared dungeon and completion materials",ActualAcceptanceCollection);
        yield return("Actual mission collection sources preserve per-monster rows duplicates rates and quest materials",ActualMissions);
        yield return("All sixty actual legacy awakening collection resources preserve minimum difficulty and empty awards",ActualLegacyAwakeningDrops);
        yield return("Actual seven daily collections retain PVF source rates quantities limits and prepared materials",ActualDailyCollections);
    }
    private static Task ActualAcceptanceCollection()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var index=provider.ReadIndex("quest",1024*1024).Entries;
        var q=LocalQuestCatalog.Parse(5654,provider.ReadText(index[5654],1024*1024));
        Check.True(q.UnsupportedReason is null);Check.Equal("side",q.Grade);
        Check.Equal(new LocalQuestItemRequirement(4365,1),q.AcceptItems.Single());
        Check.True(q.Materials.SequenceEqual(new LocalQuestItemRequirement[]{new(4365,1),new(4366,4)}));
        Check.True(q.DestinationDungeons.SequenceEqual(new[]{11006}));
        Check.Equal(6,q.DropRules.Length);
        Check.True(q.DropRules.Select(r=>r.Code).ToHashSet().SetEquals(new uint[]{56004,56421,56420,56126,56423,56007}));
        Check.True(q.DropRules.All(r=>r.EnemyKind==1&&r.Dungeon==-1&&r.Difficulty==-1&&r.Template==4366&&r.Count==1&&r.Rate==100&&r.MaximumHeld==4));
        var itemIndex=provider.ReadIndex("stackable",1024*1024).Entries;
        foreach(uint id in new uint[]{4365,4366})
        {
            var template=LocalPvfItemTemplates.Parse(id,false,provider.ReadText(itemIndex[id],1024*1024),new('C',64));
            Check.True(template is {FirstBagSlot:177,LastBagSlot:232,Kind:LocalItemKind.Stackable,ResourceExpiration:null});
        }
        // Only the objective/drop eligibility is under test. This synthetic
        // destination does not claim that the old map has a playable entry.
        var run=LocalDungeonState.Empty with {Definition=new(11006,1,0,0,0,new(0,0,1,[]))};
        LocalQuestsRules.RequireDungeonObjective(q,run);
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireDungeonObjective(q with {AcceptItems=[]},run));
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireDungeonObjective(q,run with {Definition=run.Definition! with {Id=14}}));
        return Task.CompletedTask;
    }
    private static Task ActualAlternativeDungeons()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var index=provider.ReadIndex("quest",1024*1024).Entries;
        foreach(ushort id in new ushort[]{12184,12191,12192,12193,12194,12195})
        {
            var quest=LocalQuestCatalog.Parse(id,provider.ReadText(index[id],1024*1024));
            Check.True(quest.DestinationDungeons.Order().SequenceEqual(new[]{100000176,100000177}));
            foreach(uint dungeon in new uint[]{100000176,100000177})
            {
                var room=new LocalDungeonRoom(0,0,1,[]);
                var run=LocalDungeonState.Empty with {Definition=new(dungeon,1,0,0,0,room)};
                Check.True(quest.Materials.All(m=>quest.DropRules.Any(r=>r.Template==m.Template&&r.Dungeon==dungeon)));
                LocalQuestsRules.RequireDungeonObjective(quest,run);
                Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireDungeonObjective(quest,run with {Definition=run.Definition! with {Id=100000214}}));
                Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireDungeonObjective(quest with {DropRules=quest.DropRules.Where(r=>r.Dungeon!=dungeon).ToImmutableArray()},run));
                Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireDungeonObjective(quest with {Materials=quest.Materials.Add(new(999999,1))},run));
                // A source in the other dungeon at difficulty0 cannot combine
                // with a current-dungeon row that only allows difficulty1.
                var crossed=quest with {DropRules=quest.DropRules.Select(r=>r with {Difficulty=r.Dungeon==dungeon?1:0}).ToImmutableArray()};
                Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireDungeonObjective(crossed,run));
            }
        }
        return Task.CompletedTask;
    }
    private static Task ActualCollection(ushort id,uint count,uint dungeon)
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        string path=provider.ReadIndex("quest",1024*1024).Entries[id];
        var quest=LocalQuestCatalog.Parse(id,provider.ReadText(path,1024*1024));
        Check.Equal(LocalQuestKind.Seeking,quest.Kind);Check.Equal(count,quest.Materials.Single().Count);
        if(id==3229)Check.Equal(Item,quest.Materials.Single().Template);
        Check.True(quest.UnsupportedReason is null);
        var room=new LocalDungeonRoom(0,0,1,[]);
        var run=LocalDungeonState.Empty with {Definition=new(dungeon,1,0,0,0,room)};
        LocalQuestsRules.RequireDungeonObjective(quest,run);
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireDungeonObjective(quest,run with {Definition=run.Definition! with {Id=3}}));
        return Task.CompletedTask;
    }
    private static Task DungeonClaim()=>DungeonClaim(false);
    private static async Task DungeonClaim(bool alternativeDungeon)
    {
        var f=await Fixture.Create(alternativeDungeon:alternativeDungeon);
        LocalQuestsExecutor Executor(LocalQuestDefinition? q=null)=>new(f.Store,q is null?f.Quests:new LocalGameplayRulesTests.QuestCatalog(q),
            new LocalGameplayRulesTests.ProgressionCatalog(),id=>id==Item?Template():null,new FoundationExecutor());
        var request=new LocalQuestCompleteCommand(f.Quest.Id);
        var missing=await Executor().ExecuteAsync(request,f.Context(),default);
        Check.True(missing.Prepared is null);Check.Equal(LocalGameplayStatus.Rejected,((LocalGameplayOutcome)missing.Outcome!).Result);
        await f.Kill();var account=f.Account;var assets=f.Assets;var run=f.Run;
        var callback=await Executor().ExecuteAsync(new LocalQuestTriggerCommand(f.Quest.Id,0,0),f.Context(),default);
        Check.True(callback.Prepared is null);Check.Equal(LocalGameplayStatus.Progressed,((LocalGameplayOutcome)callback.Outcome!).Result);
        Check.Equal(account.Selected!.Revision,((LocalGameplayOutcome)callback.Outcome!).Account.Selected!.Revision);
        foreach(var q in new[]{f.Quest with {Kind=LocalQuestKind.SeekAndMeetNpc},f.Quest with {Grade="normal"},
            f.Quest with {DropRules=[]},f.Quest with {Materials=f.Quest.Materials.Add(new(Item+1,1))},
            f.Quest with {DropRules=f.Quest.DropRules.Select(r=>r with {Dungeon=99}).ToImmutableArray()},
            f.Quest with {DropRules=f.Quest.DropRules.Select(r=>r with {Difficulty=2}).ToImmutableArray()}})
        {
            var rejected=await Executor(q).ExecuteAsync(request,f.Context(),default);
            Check.True(rejected.Prepared is null);Check.Equal(LocalGameplayStatus.Rejected,((LocalGameplayOutcome)rejected.Outcome!).Result);
        }
        var preview=await Executor().ExecuteAsync(request,f.Context(),default);Check.True(preview.Prepared is not null);preview.Prepared!.Dispose();
        Check.True(LocalItemRules.SameAssets(assets,await f.Store.ReadAssetsAsync(account,default)));
        f.Sql("CREATE TRIGGER reject_collection_claim BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'collection rollback'); END");
        try
        {
            var failed=await Executor().ExecuteAsync(request,f.Context(),default);Check.True(failed.Prepared is null);
            Check.Equal(LocalGameplayStatus.PersistenceFailure,((LocalGameplayOutcome)failed.Outcome!).Result);
            Check.True(LocalItemRules.SameAssets(assets,await f.Store.ReadAssetsAsync(account,default)));
        }
        finally{f.Sql("DROP TRIGGER reject_collection_claim");}
        var effect=await Executor().ExecuteAsync(request,f.Context(),default);Check.True(effect.Prepared is not null);
        using(effect.Prepared!)
        {
            Check.True(effect.Prepared!.Commit() is null);var result=(LocalGameplayOutcome)effect.Prepared.Success.Outcome!;
            Check.Equal(LocalGameplayStatus.Completed,result.Result);f.Account=result.Account;f.Assets=result.Assets!;
        }
        Check.True(f.Assets.Items.IsEmpty);Check.Equal((byte)1,f.Account.Selected!.Gameplay.Quests.Cleared[f.Quest.Id]);
        var receipt=f.Assets.Receipts["quest:"+f.Quest.Id];
        Check.Equal(run.RunId,JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(receipt.Result)!.DungeonRunId);
        var replay=await Executor().ExecuteAsync(request,f.Context(),default);Check.True(replay.Prepared is null);
        Check.Equal(LocalGameplayStatus.Completed,((LocalGameplayOutcome)replay.Outcome!).Result);
        f.Run=f.Run with {RunId=Guid.NewGuid()};var stale=await Executor().ExecuteAsync(request,f.Context(),default);
        Check.Equal(LocalGameplayStatus.Rejected,((LocalGameplayOutcome)stale.Outcome!).Result);
        // Reopening durable state in town preserves the one permanent claim.
        f.Account=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
        replay=await Executor().ExecuteAsync(request,f.Context(false),default);Check.True(replay.Prepared is null);
        Check.Equal(LocalGameplayStatus.Completed,((LocalGameplayOutcome)replay.Outcome!).Result);
        Check.Equal(receipt.Result,f.Assets.Receipts[receipt.Key].Result);
    }
    public static void ActualResources(ILocalQuestCatalog quests,ILocalItemTemplates items)
    {
        foreach(ushort id in Supported)
        {
            var q=quests.Get(id)!;Check.True(q is {UnsupportedReason:null,Kind:LocalQuestKind.Seeking,Grade:"epic"},$"mainline drop quest{id}");
            Check.True(!q.DropRules.IsDefaultOrEmpty&&(id==3735?q.DropRules.All(r=>r.EnemyKind==3):q.DropRules.Any(r=>r.EnemyKind==1)));
            foreach(var row in q.DropRules)
            {
                var item=items.Get(row.Template)!;
                Check.True(item is {Kind:LocalItemKind.Stackable,FirstBagSlot:177,LastBagSlot:232,ResourceExpiration:null}&&LocalItemRules.ValidTemplate(item));
                Check.True(q.Materials.Any(m=>m.Template==row.Template));
            }
        }
        Check.True(quests.Get(3735)!.DropRules.Select(r=>r.Code).ToHashSet().SetEquals(new uint[]{16111,16112}));
        Check.True(quests.Get(3545)!.DropRules.Any(r=>r.EnemyKind==3));
        Check.True(quests.Get(3291)!.DropRules.Select(r=>r.Rate).ToHashSet().SetEquals(new byte[]{70,80,100}));
        Check.True(quests.Get(3481)!.DropRules.Any(r=>r.Count==2));
        Check.True(quests.Get(3747)!.DropRules.Any(r=>r.Rate==50));
        foreach(ushort id in SideSupported)
        {
            var q=quests.Get(id)!;Check.True(q is {UnsupportedReason:null,Kind:LocalQuestKind.Seeking,Grade:"side"},$"ordinary side drop quest{id}");
            Check.True(!q.DropRules.IsDefaultOrEmpty);
            foreach(var row in q.DropRules)
            {
                var item=items.Get(row.Template)!;
                Check.True(item is {Kind:LocalItemKind.Stackable,FirstBagSlot:177,LastBagSlot:232,ResourceExpiration:null}&&LocalItemRules.ValidTemplate(item));
            }
        }
    }
    private static Task SideGrammar()
    {
        var text=Text().Replace("`[epic]`","`[side]`",StringComparison.Ordinal);
        var q=LocalQuestCatalog.Parse(12184,text);Check.Equal(LocalQuestKind.Seeking,q.Kind);Check.Equal("side",q.Grade);
        Check.Equal(1,q.DropRules.Length);return Task.CompletedTask;
    }
    private static Task HarlemCollectionTemplate()
    {
        const string text="[name]\n`collection`\n[flavor text]\n`collection`\n[grade]\n1\n[rarity]\n1\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[trade]`\n[minimum level]\n1\n[weight]\n10\n[price]\n0\n[icon]\n`Item\\stackable\\quest.img` 103\n[stackable type]\n`[quest]` 2\n[move wav]\n`PAPER_TOUCH`\n";
        var template=LocalPvfItemTemplates.Parse(10306388,false,text,new('C',64));
        Check.Equal(LocalItemKind.Stackable,template.Kind);Check.Equal((ushort)177,template.FirstBagSlot);
        Check.Equal((ushort)232,template.LastBagSlot);Check.Equal(uint.MaxValue,template.StackLimit);
        foreach(string invalid in new[]{text.Replace("`[quest]` 2","`[quest]` 1",StringComparison.Ordinal),
            text.Replace("`[trade]`","`[account]`",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(10306388,false,invalid,new('C',64)));
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(10306388,true,text,new('C',64)));
        return Task.CompletedTask;
    }
    private static Task Grammar()
    {
        foreach(ushort id in Supported)Check.Equal(1,LocalQuestCatalog.Parse(id,Text()).DropRules.Length);
        foreach(byte kind in new byte[]{1,2,3})Check.Equal(kind,LocalQuestCatalog.Parse(3545,Text(kind)).DropRules.Single().EnemyKind);
        var q=LocalQuestCatalog.Parse(3229,Text(rate:50,count:3,cap:-1));
        Check.Equal((byte)50,q.DropRules[0].Rate);Check.Equal(3U,q.DropRules[0].Count);Check.Equal(-1,q.DropRules[0].MaximumHeld);
        foreach(string invalid in new[]{Text(rate:101),Text(count:0),Text(cap:-2),Text(4),Text().Replace("900 14","0 14"),
            Text().Replace("14 -1","14 5"),Text().Replace("2 100 2","2 100"),Text().Replace("[/monster reward item]",""),
            Text()+"[monster reward item]\n900 14 -1 10164820 1 100 2\n[/monster reward item]\n"})
            Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(3229,invalid));
        Check.Equal((byte)3,LocalQuestCatalog.Parse(3735,Text(3)).DropRules.Single().EnemyKind);
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(100,Text()));
        return Task.CompletedTask;
    }
    private sealed class Experience:ILocalDungeonExperienceCatalog
    {public string Hash=>new('E',64);public uint Reward(uint monster,uint player,uint type,decimal multiplier)=>25;}
    private sealed class Fixture
    {
        public string File="";public SqliteStateStore Store=null!;public LocalAccountSnapshot Account=null!;public LocalAssetsSnapshot Assets=null!;
        public LocalDungeonState Run=null!;public LocalQuestDefinition Quest=null!;public LocalGameplayRulesTests.QuestCatalog Quests=null!;
        public bool Repeated;public LocalDungeonDeathCommand Report=null!;public LocalDungeonCombatExecutor Combat=null!;
        public string Key=>Repeated?LocalDungeonCombatRules.PassiveQuestDropKey(Run,Run.Room!,Code):Report.ActorKey==Code?LocalDungeonCombatRules.PassiveKey(Run,Run.Room!,Code):LocalDungeonCombatRules.DeathKey(Run,Run.Room!,402);
        public CommandContext Context(bool inDungeon=true)=>new(Account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),Account).Add(typeof(LocalAssetsSnapshot),Assets)
            .Add(typeof(LocalDungeonState),inDungeon?Run:LocalDungeonState.Empty)));
        public async Task Save(LocalCharacter c,LocalAssetsSnapshot assets)
        {using var write=await Store.PrepareGameplayChangeAsync(Account,Assets,c,assets,default);write.Commit();Account=write.ProposedAccount;Assets=write.ProposedAssets;}
        public void Sql(string text)
        {using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=File,Pooling=false}.ToString());db.Open();using var cmd=db.CreateCommand();cmd.CommandText=text;cmd.ExecuteNonQuery();}
        public async Task<LocalDungeonCombatOutcome> Kill()
        {
            var effect=await Combat.ExecuteAsync(Report,Context(),default);Check.True(effect.Prepared is not null);
            using(effect.Prepared!){Check.True(effect.Prepared!.Commit() is null);var result=(LocalDungeonCombatOutcome)effect.Prepared.Success.Outcome!;
                Account=result.Account;Assets=result.Assets!;Run=result.Run;return result;}
        }
        public static async Task<Fixture> Create(byte kind=1,byte rate=100,int cap=2,bool repeated=false,bool alternativeDungeon=false,bool mission=false,bool awakening=false,bool daily=false,bool selection=false)
        {
            var f=new Fixture{Repeated=repeated,File=Path.Combine(Program.Work,"MAINLINE-DROP-"+Guid.NewGuid().ToString("N")+".db")};
            f.Store=new(f.File);await f.Store.InitializeLocalEntryAsync(default);
            using(var w=await f.Store.PrepareLoginAsync(Guid.NewGuid(),default)){w.Commit();f.Account=w.Proposed;}
            using(var w=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList},false,default)){w.Commit();f.Account=w.Proposed;}
            var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with {Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true)};
            using(var w=await f.Store.PrepareCreateAsync(f.Account,"QUESTDROP",template,1,default)){w.Commit();f.Account=w.Proposed;}
            using(var w=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.Selected,Selected=f.Account.Characters.Single()},false,default)){w.Commit();f.Account=w.Proposed;}
            using(var w=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.TownReady},false,default)){w.Commit();f.Account=w.Proposed;}
            string text=Text(kind,rate,cap:cap);
            if(selection)text=SelectionText();
            if(mission)text=text.Replace("`[epic]`","`[mission]`",StringComparison.Ordinal);
            if(daily)text=text.Replace("`[epic]`","`[daily mission]`",StringComparison.Ordinal)+"[reward type]\n`[item]`\n[reward int data]\n0 0\n[/reward int data]\n";
            if(awakening)text=text.Replace("`[epic]`","`[achievement]`",StringComparison.Ordinal)
                .Replace("900 14 -1","900 14 2",StringComparison.Ordinal)+"[dungeon info]\n14 2\n[/dungeon info]\n";
            if(alternativeDungeon)text=text.Replace("[/monster reward item]",$"901 15 -1 {Item} 2 100 2\n[/monster reward item]\n[dungeon info]\n14 -1 15 -1\n[/dungeon info]",StringComparison.Ordinal);
            f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);f.Quest=LocalQuestCatalog.Parse(selection?(ushort)6405:daily?(ushort)4099:awakening?(ushort)158:mission?(ushort)7921:repeated?(ushort)3735:kind==3?(ushort)3545:(ushort)3229,text);
            var hunt=LocalQuestCatalog.Parse(100,LocalGameplayRulesTests.MeetNpc.Replace("meet npc","hunt enemy").Replace("100\n[/int data]","14 -1 900 3 1\n[/int data]"));
            f.Quests=new(repeated?[f.Quest,hunt]:[f.Quest]){Award=0};var accepted=LocalQuestsRules.Accept(f.Account.Selected!,f.Assets,f.Quest,f.Quests);
            if(repeated)accepted=LocalQuestsRules.Accept(accepted,f.Assets,hunt,f.Quests);
            await f.Save(accepted,f.Assets);
            var room=new LocalDungeonRoom(0,0,100,[new(kind==3?901U:Code,1,3){AiScriptIndex=kind==2?(byte)0:null}])
                {PassiveObjectCodes=repeated?[Code,901,Code]:kind==3?[Code]:[]};
            var definition=new LocalDungeonDefinition(14,1,1,0,0,room){Rooms=[room],ResourceHash=new('A',64)};
            if(awakening)definition=definition with {Difficulty=2,UsesOrdinaryRewards=false};
            f.Run=new(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,20,[14U],definition)
                {RunId=Guid.NewGuid(),Room=room,RewardLevel=1,StartedAtTimestamp=Stopwatch.GetTimestamp(),InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
            ushort actor=kind==3?(ushort)Code:(ushort)402,owner=kind==3?ushort.MaxValue:f.Account.Selected.Id;
            byte[] body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),owner);
            f.Report=new(actor,owner,body.ToImmutableArray());f.Combat=new(f.Store,f.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Experience(),new FoundationExecutor(),true,questItems:id=>id==Item?Template():null);
            return f;
        }
    }
    // Raw119/Detail may intentionally be default in a grant plan. Compare the
    // frozen draw and grant policy fields; assigned asset identities are verified after COMMIT.
    private static string PlanProof(LocalQuestDropPlan plan)=>JsonSerializer.Serialize(new
        {plan.Receipt,Grants=plan.Grants.Select(g=>new {g.Template,g.Count,g.Attributes})});
    private static async Task Planning()
    {
        var f=await Fixture.Create(rate:50);var plan=LocalQuestDrops.Plan(f.Account,f.Assets,f.Run,f.Key,Code,1,f.Quests,_=>Template());
        Check.Equal(PlanProof(plan),PlanProof(LocalQuestDrops.Plan(f.Account,f.Assets,f.Run,f.Key,Code,1,f.Quests,_=>Template())));
        foreach(var source in new (uint Code,byte Kind)[]{(Code,2),(Code,3),(Code+1,1)})
            Check.True(LocalQuestDrops.Plan(f.Account,f.Assets,f.Run,f.Key,source.Code,source.Kind,f.Quests,_=>Template()).Receipt is null);
        Check.True(LocalQuestDrops.Plan(f.Account,f.Assets,f.Run with {Definition=f.Run.Definition! with {Id=15}},f.Key,Code,1,f.Quests,_=>Template()).Receipt is null);
        var wildcard=f.Quest with {DestinationDungeons=[14],DropRules=f.Quest.DropRules.Select(r=>r with {Dungeon=-1}).ToImmutableArray()};
        var wildcardCatalog=new LocalGameplayRulesTests.QuestCatalog(wildcard);
        Check.True(LocalQuestDrops.HasSource(f.Account.Selected!,wildcardCatalog,14,Code,1,0));
        Check.True(!LocalQuestDrops.HasSource(f.Account.Selected!,wildcardCatalog,15,Code,1,0));
        Check.True(LocalQuestDrops.Plan(f.Account,f.Assets,f.Run with {Definition=f.Run.Definition! with {Id=15}},f.Key,Code,1,wildcardCatalog,_=>Template()).Receipt is null);
        foreach(var definition in new[]{f.Run.Definition! with {DisableDrops=true},f.Run.Definition! with {UsesOrdinaryRewards=false}})
        {
            var restricted=f.Run with {Definition=definition};
            var blocked=LocalQuestDrops.Plan(f.Account,f.Assets,restricted,f.Key,Code,1,f.Quests,_=>Template());
            Check.True(blocked.Grants.IsEmpty&&blocked.Receipt is null);
        }
        var changed=new LocalGameplayRulesTests.QuestCatalog(f.Quest with {Hash=new('D',64)});
        Check.True(LocalQuestDrops.Plan(f.Account,f.Assets,f.Run,f.Key,Code,1,changed,_=>Template()).Receipt is null);
        Check.True(LocalQuestDrops.Plan(f.Account,f.Assets,f.Run,f.Key,Code,1,f.Quests,_=>Template(),repeatedPassive:true).Receipt is null);
        var noQuest=await Fixture.Create(3,repeated:true);
        await noQuest.Save(noQuest.Account.Selected! with {Gameplay=noQuest.Account.Selected.Gameplay with {Quests=noQuest.Account.Selected.Gameplay.Quests with {Active=noQuest.Account.Selected.Gameplay.Quests.Active.Remove(noQuest.Quest.Id)}}},noQuest.Assets);
        var denied=await noQuest.Combat.ExecuteAsync(noQuest.Report,noQuest.Context(),default);
        Check.True(denied.Prepared is null);Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)denied.Outcome!).Result);
        Check.True(noQuest.Assets.Receipts.IsEmpty&&noQuest.Run.DeadPassiveObjects.IsEmpty);
        var sure=await Fixture.Create();Check.Throws<InvalidDataException>(()=>LocalQuestDrops.Plan(sure.Account,sure.Assets,sure.Run,sure.Key,Code,1,sure.Quests,null));
        Check.Throws<InvalidDataException>(()=>LocalQuestDrops.Plan(sure.Account,sure.Assets,sure.Run,sure.Key,Code,1,sure.Quests,_=>Template(Item+1)));
        var cap=await Fixture.Create(cap:1);var limited=LocalQuestDrops.Plan(cap.Account,cap.Assets,cap.Run,cap.Key,Code,1,cap.Quests,_=>Template());
        Check.Equal(1U,limited.Grants.Single().Count);Check.Equal(2U,limited.Receipt!.Rolls.Single().Rolled);
        await cap.Save(cap.Account.Selected!,LocalAssetsRules.PlanChange(cap.Account,cap.Assets,[],limited.Grants,new()));
        Check.True(LocalQuestDrops.Plan(cap.Account,cap.Assets,cap.Run,cap.Key,Code,1,cap.Quests,_=>Template()).Grants.IsEmpty);
    }
    private static async Task Transaction(byte kind,bool repeated=false,bool mission=false,bool awakening=false)
    {
        var f=await Fixture.Create(kind,repeated:repeated,mission:mission,awakening:awakening);long before=f.Assets.Revision;
        if(kind==3)
        {
            var duplicateRoom=f.Run.Room! with {PassiveObjectCodes=[Code,Code]};
            Check.True(!LocalDungeonCombatRules.UniquePassive(f.Run with {Room=duplicateRoom,Definition=f.Run.Definition! with {Start=duplicateRoom,Rooms=[duplicateRoom]}},duplicateRoom,Code));
        }
        f.Sql("CREATE TRIGGER reject_quest_drop BEFORE UPDATE OF receipts_json ON local_entry_characters WHEN NEW.receipts_json<>OLD.receipts_json BEGIN SELECT RAISE(ABORT,'quest drop rollback'); END;");
        var failed=await f.Combat.ExecuteAsync(f.Report,f.Context(),default);Check.True(failed.Prepared is null);Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)failed.Outcome!).Result);
        var after=await f.Store.ReadAssetsAsync(f.Account,default);Check.Equal(before,after.Revision);Check.True(after.Items.IsEmpty&&after.Receipts.IsEmpty);
        Check.Equal(0UL,(await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Selected!.Gameplay.Progression.Experience);
        Check.True(f.Run.DeadActors.IsEmpty&&f.Run.DeadPassiveObjects.IsEmpty);
        f.Sql("DROP TRIGGER reject_quest_drop");
        // Disposing a valid preparation must not publish either item or death fact.
        var preview=await f.Combat.ExecuteAsync(f.Report,f.Context(),default);Check.True(preview.Prepared is not null);preview.Prepared!.Dispose();
        Check.Equal(before,(await f.Store.ReadAssetsAsync(f.Account,default)).Revision);
        var outcome=await f.Kill();Check.True(outcome.QuestItemsChanged&&outcome.QuestChanged);Check.Equal(kind!=3,f.Run.DungeonCleared);
        var item=f.Assets.Items.Single();Check.Equal(2U,item.Count);Check.True(item.InstanceId!=Guid.Empty&&item.Slot==177);
        Check.Equal(0U,LocalQuestsRules.Remaining(f.Account.Selected!,f.Assets,f.Quest,f.Quests));
        Check.Equal(1,f.Assets.Receipts.Count);var receipt=f.Assets.Receipts[f.Key];Check.Equal(item.InstanceId,receipt.Grants.Single().InstanceId);
        if(repeated)
        {
            Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[100].Remaining[0]);
            var source=JsonSerializer.Deserialize<LocalDungeonPassiveQuestDropInput>(receipt.Input)!;Check.True(source.Ordinals.SequenceEqual(new[]{0,2}));
            Check.Equal(LocalDungeonCombatRules.PassiveQuestDropVersion,source.Event.Version);
            Check.Equal(LocalDungeonCombatStatus.Replay,LocalDungeonCombatRules.ReadCommittedPassiveQuestDrop(f.Account,f.Assets,f.Run,f.Run.Room!,Code).Result);
            var changedRoom=f.Run.Room! with {PassiveObjectCodes=[Code,Code]};
            var changedRun=f.Run with {Room=changedRoom,Definition=f.Run.Definition! with {Start=changedRoom,Rooms=[changedRoom]}};
            Check.Throws<InvalidDataException>(()=>LocalDungeonCombatRules.ReadCommittedPassiveQuestDrop(f.Account,f.Assets,changedRun,changedRoom,Code));
        }
        else if(kind==3)Check.Equal(LocalDungeonCombatStatus.Replay,LocalDungeonCombatRules.ReadCommittedPassiveDeath(f.Account,f.Assets,f.Run,f.Run.Room!,Code)!.Result);
        var replay=await f.Combat.ExecuteAsync(f.Report,f.Context(),default);Check.True(replay.Prepared is null);
        Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)replay.Outcome!).Result);Check.True(((LocalDungeonCombatOutcome)replay.Outcome!).QuestItemsChanged);
        Check.Equal(f.Assets.Revision,(await f.Store.ReadAssetsAsync(f.Account,default)).Revision);
        byte[] changed=f.Report.CompleteBody.ToArray();changed[^1]=1;
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)(await f.Combat.ExecuteAsync(f.Report with {CompleteBody=changed.ToImmutableArray()},f.Context(),default)).Outcome!).Result);
        LocalQuestDropReceipt drops=kind==3?JsonSerializer.Deserialize<LocalDungeonPassiveDeathReceiptResult>(receipt.Result)!.QuestDrop!
            :LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,f.Run.Room!,402).QuestDrop!;
        LocalQuestDrops.ValidateReceipt(drops,receipt,f.Run,f.Key,Code,kind);
        foreach(var definition in new[]{f.Run.Definition! with {DisableDrops=true},f.Run.Definition! with {UsesOrdinaryMonsterDrops=false},f.Run.Definition! with {UsesOrdinaryRewards=false,Difficulty=0}})
            Check.Throws<InvalidDataException>(()=>LocalQuestDrops.ValidateReceipt(drops,receipt,f.Run with {Definition=definition},f.Key,Code,kind));
        Check.Throws<InvalidDataException>(()=>LocalQuestDrops.ValidateReceipt(drops with {Rolls=drops.Rolls.SetItem(0,drops.Rolls[0] with {Granted=1})},receipt,f.Run,f.Key,Code,kind));
        var reopen=new SqliteStateStore(f.File);var saved=await reopen.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);var savedItems=await reopen.ReadAssetsAsync(saved,default);
        Check.Equal(item.InstanceId,savedItems.Items.Single().InstanceId);Check.Equal(receipt.Result,savedItems.Receipts[f.Key].Result);
        var quests=new LocalQuestsExecutor(f.Store,f.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),id=>id==Item?Template():null,new FoundationExecutor());
        var complete=await quests.ExecuteAsync(new LocalQuestCompleteCommand(f.Quest.Id),f.Context(false),default);Check.True(complete.Prepared is not null);
        using(complete.Prepared!){Check.True(complete.Prepared!.Commit() is null);var result=(LocalGameplayOutcome)complete.Prepared.Success.Outcome!;
            Check.Equal(LocalGameplayStatus.Completed,result.Result);f.Account=result.Account;f.Assets=result.Assets!;}
        Check.True(f.Assets.Items.IsEmpty);Check.Equal((byte)1,f.Account.Selected!.Gameplay.Quests.Cleared[f.Quest.Id]);
        if(mission||awakening)Check.True(LocalQuestsRules.AcceptanceIssue(f.Account.Selected,f.Quest,f.Quests) is not null);
        var repeat=await quests.ExecuteAsync(new LocalQuestCompleteCommand(f.Quest.Id),f.Context(false),default);Check.True(repeat.Prepared is null);Check.True(((LocalGameplayOutcome)repeat.Outcome!).Assets!.Items.IsEmpty);
        // The permanent death receipt remains valid after its required items are consumed.
        LocalQuestDrops.ValidateReceipt(drops,f.Assets.Receipts[f.Key],f.Run,f.Key,Code,kind);
    }
    private static async Task Projection()
    {
        var f=await Fixture.Create();var accepted=await f.Kill();long revision=f.Assets.Revision;
        await using var owner=new GameSession(8,new FoundationExecutor());var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(frame,_)=>{frames.Add(PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        await LocalDungeonCombatModule.ProjectDeathAsync(accepted,f.Quests,context,91,default);
        Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{38,37,561,21,356,13,488}));
        Check.Bytes(LocalServerNoticePackets.Announcement($"获得任务道具 {Item} x 2"),frames[^1].Body);
        byte[] bag=frames[^2].Body;Check.Equal(362,bag.Length);Check.Equal((ushort)3,BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(3)));
        Check.Equal((ushort)177,BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(243)));
        Check.Equal(Item,BinaryPrimitives.ReadUInt32LittleEndian(bag.AsSpan(245)));Check.Equal(2U,BinaryPrimitives.ReadUInt32LittleEndian(bag.AsSpan(249)));
        var replay=(LocalDungeonCombatOutcome)(await f.Combat.ExecuteAsync(f.Report,f.Context(),default)).Outcome!;frames.Clear();
        await LocalDungeonCombatModule.ProjectDeathAsync(replay,f.Quests,context,92,default);
        Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{38,13,561,21,356}));Check.Bytes(bag,frames[1].Body);
        Check.Equal(revision,(await f.Store.ReadAssetsAsync(f.Account,default)).Revision);
        var fault=new IOException("quest-drop projection failed after commit");
        var failing=new RouteContext(owner,(_,_)=>ValueTask.FromException(fault),(_,_)=>ValueTask.CompletedTask);
        await Check.ThrowsAsync<IOException>(async()=>await LocalDungeonCombatModule.ProjectDeathAsync(accepted,f.Quests,failing,93,default));
        var persisted=await f.Store.ReadAssetsAsync(f.Account,default);Check.Equal(revision,persisted.Revision);Check.Equal(2U,persisted.Items.Single().Count);
    }
    private static async Task FullBag(bool repeated=false)
    {
        var f=await Fixture.Create(repeated?(byte)3:(byte)1,repeated:repeated);byte kind=repeated?(byte)3:(byte)1;var filler=Template(Item+1,1);
        uint capacity=checked((uint)(LocalItemRules.BagLastSlot(filler,f.Assets)-filler.FirstBagSlot+1));
        await f.Save(f.Account.Selected!,LocalAssetsRules.PlanChange(f.Account,f.Assets,[],[new(filler,capacity,new(0,0))],new()));
        Check.Equal((int)capacity,f.Assets.Items.Length);long revision=f.Assets.Revision;
        string original=PlanProof(LocalQuestDrops.Plan(f.Account,f.Assets,f.Run,f.Key,Code,kind,f.Quests,_=>Template(),repeatedPassive:repeated));
        var failure=await f.Combat.ExecuteAsync(f.Report,f.Context(),default);Check.True(failure.Prepared is null);Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)failure.Outcome!).Result);
        Check.Equal(revision,(await f.Store.ReadAssetsAsync(f.Account,default)).Revision);Check.True(f.Run.DeadActors.IsEmpty&&f.Run.DeadPassiveObjects.IsEmpty&&f.Assets.Receipts.IsEmpty);
        await f.Save(f.Account.Selected!,LocalAssetsRules.PlanChange(f.Account,f.Assets,[new(f.Assets.Items[0].InstanceId,1)],[],new()));
        Check.Equal(original,PlanProof(LocalQuestDrops.Plan(f.Account,f.Assets,f.Run,f.Key,Code,kind,f.Quests,_=>Template(),repeatedPassive:repeated)));
        await f.Kill();Check.Equal(2U,f.Assets.Items.Single(i=>i.Template.TemplateId==Item).Count);Check.Equal((int)capacity,f.Assets.Items.Length);
    }
}
