using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using Serve100.Protocol;
using Fixture=Serve100.Tests.QuestCinematicTests.Fixture;

namespace Serve100.Tests;

internal static class LostLandChestTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Lost Land chest PVF weights select exact boundaries and preserve empty tails",Pools);
        yield return("Lost Land chest C39 checks stamp capacity guardian and permanent bag grants across retries",Chests);
        yield return("Lost Land chest full bag sends the entire roll to mail and claims it once",()=>Mail(false));
        yield return("Lost Land chest full mailbox preserves rewards until space is available after reconnect",()=>Mail(true));
    }
    private const string Dungeon="""
        [special passive object item]
        0 -1 2 10092844 125 10093343 250
        1 -1 1 10092845 10000
        2 -1 1 10092846 2000
        3 -1 1 10092847 10000
        4 -1 1 100321908 10000
        5 -1 1 10092849 10000
        6 -1 1 10092850 10000
        7 -1 1 10092851 2000
        8 -1 1 10092852 5500
        [/special passive object item]
        """;
    internal static readonly LocalLostLandChest Table=LocalPvfItemTemplates.ParseLostLandChests(Dungeon);
    private sealed class Roll(int value):Random
    {
        public override int Next(int maxValue){Check.Equal(10000,maxValue);return value;}
    }
    private static Task Pools()
    {
        Check.True(Table.Draw(37224,new Roll(124)).SequenceEqual([10092844U,10092845U,10092846U]));
        Check.True(Table.Draw(37271,new Roll(125)).SequenceEqual([10093343U,10092845U,10092846U]));
        Check.True(Table.Draw(37224,new Roll(375)).SequenceEqual([10092845U,10092846U]));
        Check.True(Table.Draw(37279,new Roll(5500)).SequenceEqual([10092847U,100321908U,10092849U,10092850U]));
        var changed=LocalPvfItemTemplates.ParseLostLandChests(Dungeon.Replace("10092844 125","90000001 126"));
        Check.True(changed.TemplateIds.Contains(90000001U)&&!changed.TemplateIds.Contains(10092844U));
        Check.Equal(90000001U,changed.Draw(37224,new Roll(125))[0]);
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.ParseLostLandChests(Dungeon.Replace("8 -1 1 10092852 5500","")));
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.ParseLostLandChests(Dungeon.Replace("10092844 125","10092844 10000")));
        return Task.CompletedTask;
    }
    public static async Task ActualPvf()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var items=new LocalPvfItemTemplates(pvf);
        // 与 dist/Server/config/local.json 相同，允许已归档的商店材料参与扣费。图纸入口仍限本版原生索引。
        bool strict=ResourcePins.Strict;
        try{ResourcePins.Strict=false;items.PrepareLostLand();items.PrepareDrawings();}finally{ResourcePins.Strict=strict;}
        Check.Equal(10099,items.DrawingCatalog.Count);
        Check.Equal(9150,items.DrawingCatalog.Count(r=>r.Status is "ordinary" or "inherit"));
        Check.Equal(2,items.DrawingCatalog.Count(r=>r.Status=="equipment-count"));
        Check.Equal(0,items.DrawingCatalog.Count(r=>r.Status=="invalid"));
        Check.Equal(items.DrawingCatalog.Count,items.DrawingCatalog.Select(r=>r.Paper).Distinct().Count());
        foreach(var row in items.DrawingCatalog)
        {
            var recipe=items.DrawingRecipe(row.Paper);
            Check.Equal(row.Status is "ordinary" or "inherit",recipe is not null);
            Check.Equal(recipe is null,items.DrawingRejection(row.Paper) is not null);
            if(recipe is null)continue;
            Check.Equal(row.Product,recipe.Product);
            Check.True(items.Get(recipe.Paper) is {Kind:LocalItemKind.Stackable}&&items.Get(recipe.Product) is not null);
            Check.True(recipe.Materials.Concat(recipe.Failure).All(m=>m.Count>0&&(m.Id==0||items.Get(m.Id) is not null)));
        }
        foreach(uint id in Enumerable.Range(10308624,62).Select(i=>(uint)i).Append(490021979u))
        {
            var drawing=items.DrawingRecipe(id)!;
            Check.True(drawing.Materials.SequenceEqual([(10158964u,10u),(10307438u,100u)]));
            Check.True(items.Get(drawing.Source) is {Kind:LocalItemKind.Weapon,MinimumLevel:95});
            Check.True(items.Get(drawing.Product) is {Kind:LocalItemKind.Weapon,MinimumLevel:95,InitialSealed:false});
            Check.True(items.DrawingNotice(id) is {BroadcastCompound:false});
        }
        Check.True(items.DrawingRecipe(10308631) is {Source:101030820,Product:101030833});
        await NativeWeaponDrawing(items);
        await DrawingCatalogTests.Replay(items);
        foreach(uint id in Enumerable.Range(10092904,9).Select(i=>(uint)i))
        {
            var expected=LostLandShopTests.Jewelry(id)!;
            var recipe=items.DrawingRecipe(id)!;
            Check.True(recipe.Product==expected.Product&&recipe.Materials.SequenceEqual(expected.Materials));
            Check.True(items.DrawingNotice(id) is {UpgradeThreshold:10,BroadcastCompound:false});
        }
        var table=items.LostLandChests;
        Check.Equal(37,table.TemplateIds.Count());
        foreach(uint id in table.TemplateIds)Check.True(items.Get(id) is not null);
        Check.True(table.Draw(37224,new Roll(0)).SequenceEqual([10092844U,10092844U,10093342U]));
        Check.True(table.Draw(37224,new Roll(9999)).SequenceEqual([10093456U]));
        Check.True(table.Draw(37279,new Roll(0)).SequenceEqual([10092850U,100321908U,10093470U,10093456U,10093456U,10093473U]));
        Check.True(table.Draw(37279,new Roll(9999)).SequenceEqual([10093456U,10092856U,10092856U,10093341U]));
    }
    private static async Task NativeWeaponDrawing(LocalPvfItemTemplates items)
    {
        var f=await LocalGmGameTests.New("hope-weapon");
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        string path=Path.Combine(Program.Work,"hope-weapon-"+Guid.NewGuid().ToString("N"),"players.sqlite3");
        await SqliteStateStore.CreatePlayersAsync(path,f.Path,null,default);
        f.Store=SqliteStateStore.OpenPlayers(path,Path.GetDirectoryName(path)!);
        await f.Store.InitializeLocalEntryAsync(default);
        using(var login=await f.Store.PrepareLoginAsync(Guid.NewGuid(),default))
        {login.Commit();f.Account=login.Proposed;}
        using(var select=await f.Store.PrepareSaveAsync(f.Account,f.Account with
            {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single()},false,default))
        {select.Commit();f.Account=select.Proposed;}
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
        var recipe=items.DrawingRecipe(10308631)!;
        var now=DateTimeOffset.UtcNow;
        LocalAssetGrant Grant(uint id,uint count)=>LocalGiftBoxRules.Grant(items.Get(id)!,count,now);
        await f.Save(f.Account.Selected!,LocalAssetMutations.PlanGrant(f.Account,f.Assets,Grant(recipe.Paper,1),
            new(items.Get(recipe.Source)!,1,new(12345,44)),Grant(10158964,10),Grant(10307438,100)));
        var before=f.Assets;
        var source=before.Weapons.Single(w=>w.Weapon.TemplateId==recipe.Source);
        var slot=before.Items.Single(i=>i.Template.TemplateId==recipe.Paper).Slot;
        object? Sql(string text)
        {
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());
            db.Open();using var command=db.CreateCommand();command.CommandText=text;return command.ExecuteScalar();
        }
        Sql($"INSERT INTO native_item_origin(character_id,list,slot,template,instance,source_box,no_disjoint,no_cargo) "+
            $"SELECT character_id,list,slot,template,'{source.Weapon.InstanceId:N}',10308631,0,0 FROM native_item "+
            $"WHERE list=0 AND slot={source.Slot} AND template={recipe.Source}");
        var (next,result)=LocalDrawingCraft.PlanEquipmentAssembly(f.Account,before,null,slot,recipe,items.Get,now);
        await Check.ThrowsAsync<InvalidDataException>(async()=>
        {
            using var invalid=await f.Store.PrepareGameplayChangeAsync(f.Account,before,f.Account.Selected!,next,default);
        });
        using(var write=await f.Store.PrepareEquipmentAssemblyAsync(f.Account,before,next,new(slot,items.DrawingRecipe,items.Get,now,result.Roll),default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Equal(1L,(long)Sql("SELECT COUNT(*) FROM native_item i JOIN native_item_origin o USING(character_id,list,slot,template) "+
            $"WHERE i.list=0 AND i.slot={source.Slot} AND i.template={recipe.Product} AND o.instance='{result.Equipment:N}' AND o.source_box=10308631")!);
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
    }
    private static readonly DateTimeOffset Now=new(2026,12,22,12,0,0,TimeSpan.FromHours(8));
    private static LocalItemTemplate Template(uint id)=>id is 100321908 or 100321909 or 100300143
        ?new(id,LocalItemKind.Equipment,9,64,21,1,35,1,ushort.MaxValue,new('B',64)){WornSlotIsNative=true}
        :new(id,LocalItemKind.Stackable,104,135,ushort.MaxValue,999,0,1,ushort.MaxValue,new('B',64));

    private static LocalDungeonDeathCommand Chest(uint code,ushort stamp=77)
    {
        var bytes=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(bytes,code);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4),ushort.MaxValue);
        bytes[37]=1;BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(39),stamp);
        var report=LocalDungeonPackets.ReadDeathReport(bytes);
        return new(report.ActorKey,report.ReportedOwnerKey,report.CompleteBody);
    }
    private static async Task Write(Fixture f,LocalCharacter character,LocalAssetsSnapshot next,bool discard=false)
    {
        using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,character,next,default);
        LocalCommerceExecutor.ValidatePrepared(f.Account,f.Assets,character,next,write.ProposedAccount,write.ProposedAssets);
        if(discard)return;
        write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
    }
    private static async Task<(Fixture,LocalLostLandRun)> Enter()
    {
        var f=await Fixture.Create("chest");
        await f.Save(f.Account.Selected! with {Level=25});await f.Position(40,0,845,155);
        var id=Guid.NewGuid();
        var entry=LocalLostLandAdmission.PlanEntry(f.Account,f.Assets,id,Now,new(LocalChannelKind.Town,true),true);
        await Write(f,f.Account.Selected!,entry);
        var run=LocalLostLandAdmission.Open(f.Account,f.Assets,id);
        return(f,run.Load(f.Account,run.Visit));
    }
    private static LocalLostLandRun Go(Fixture f,LocalLostLandRun run,uint target)
    {
        var reached=new HashSet<uint>{run.Room.MapId};
        var queue=new Queue<LocalLostLandRun>();queue.Enqueue(run);
        while(queue.TryDequeue(out var here))
        {
            if(here.Room.MapId==target)return here;
            foreach(var exit in here.Exits)
            {
                if(!reached.Add(exit.MapId))continue;
                var next=here.Move(f.Account,here.Visit,new(exit.X,exit.Y));
                queue.Enqueue(next.Load(f.Account,next.Visit));
            }
        }
        throw new InvalidDataException("Test chest unreachable");
    }

    private static async Task Chests()
    {
        var (f,run)=await Enter();
        LocalLostLandChestPlan Open(LocalDungeonDeathCommand command)
            =>Table.Plan(f.Account,f.Assets,run,command,Template,Now);
        var small=Chest(37224);
        Check.Throws<InvalidDataException>(()=>Open(small));
        run=Go(f,run,11214);
        Check.Throws<InvalidDataException>(()=>Open(small with {ReportedOwnerKey=1}));
        Check.Throws<InvalidDataException>(()=>Open(small with {CompleteBody=small.CompleteBody.SetItem(37,0)}));
        Check.Throws<InvalidDataException>(()=>Open(small with {CompleteBody=small.CompleteBody.SetItem(18,1)}));
        Check.Throws<InvalidDataException>(()=>Open(small with {ActorKey=37279}));
        Check.Throws<InvalidDataException>(()=>Table.Plan(f.Account,f.Assets,run,small,_=>null,Now));
        var plan=Open(small);Check.True(!plan.Replay&&plan.MailId==0);
        await Write(f,plan.Character,plan.Assets,discard:true);
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.Store.ReadAssetsAsync(f.Account,default)));
        var retry=Open(small);Check.True(LocalItemRules.SameAssets(plan.Assets,retry.Assets));
        // The random stamp is not a loot seed.
        Check.Equal(plan.Assets.Receipts.Values.Single(r=>r.Revision==0).Result,
            Open(Chest(37224,78)).Assets.Receipts.Values.Single(r=>r.Revision==0).Result);
        await Write(f,retry.Character,retry.Assets);
        var receipt=f.Assets.Receipts.Values.Single(row=>row.Revision==f.Assets.Revision);
        Check.True(receipt.Grants.Sum(row=>(long)row.Granted) is >=1 and <=3);
        run=Go(f,Go(f,run,11200),11214);
        Check.True(Open(small).Replay);
        var second=Open(Chest(37224,78));await Write(f,second.Character,second.Assets);
        Check.True(Open(Chest(37224,78)).Replay);
        Check.Throws<InvalidDataException>(()=>Open(Chest(37224,79)));
        foreach(var (map,guardian,code) in new[]{(11251u,59812u,37271u),(11219u,69646u,37279u)})
        {
            run=Go(f,run,map);
            Check.Throws<InvalidDataException>(()=>Open(Chest(code)));
            run=run.Defeat(f.Account,run.Visit,run.Living.Single(pair=>pair.Value.Code==guardian).Key);
            var guarded=Open(Chest(code));await Write(f,guarded.Character,guarded.Assets);
            Check.True(Open(Chest(code)).Replay);
            Check.Throws<InvalidDataException>(()=>Open(Chest(code,123)));
            long count=f.Assets.Receipts.Values.Single(row=>row.Revision==f.Assets.Revision).Grants.Sum(row=>(long)row.Granted);
            Check.True(code==37279?count is >=4 and <=6:count is >=1 and <=3);
        }
    }

    private sealed class ChestClock:TimeProvider
    {
        public override DateTimeOffset GetUtcNow()=>Now;
    }
    private static async Task ApplyMail(Fixture f,LocalLostLandRun? run)
    {
        var executor=new LocalLostLandExecutor(f.Store,f.Catalog,Template,Table,new FoundationExecutor(),new ChestClock());
        var modules=ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),f.Account)
            .Add(typeof(LocalAssetsSnapshot),f.Assets).Add(typeof(LocalChannelState),new LocalChannelState(LocalChannelKind.Town));
        if(run is not null)
        {
            var dungeon=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Assets.CharacterId,
                LocalDungeonPhase.Ready,-1,[4000],new(4000,25,0,9,0,run.Room)){RunId=run.Visit.RunId,Room=run.Room};
            modules=modules.Add(typeof(LocalDungeonState),dungeon).Add(typeof(LocalLostLandSession),new LocalLostLandSession(run));
        }
        var request=new LocalLostLandRequest(run is null?new LocalLostLandCountCommand():Chest(37224),run?.Visit);
        var effect=await executor.ExecuteAsync(request,new(f.Account.OwnerGuid,new(true,0,null,modules)),default);
        using var prepared=effect.Prepared;
        Check.True(prepared is not null,(effect.Outcome as LocalLostLandOutcome)?.Reason??"Missing chest transaction");
        var outcome=(LocalLostLandOutcome)prepared!.Success.Outcome!;
        Check.True(prepared.Commit() is null);
        f.Account=outcome.Account;f.Assets=outcome.Assets!;
    }
    private static async Task Mail(bool full)
    {
        var (f,run)=await Enter();
        run=Go(f,run,11214);
        var packed=LocalAssetMutations.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(Template(90771),32*999,new(0,0)));
        await Write(f,f.Account.Selected!,packed);
        if(full)
        {
            var c=f.Account.Selected!;var box=c.Gameplay.Mailbox;
            for(int i=0;i<100;i++)
                box=LocalMailboxRules.Deliver(c.Id,box,"fixture-"+i,new("test","title","text",0,[]),1).Next;
            await Write(f,c with {Gameplay=c.Gameplay with {Mailbox=box}},f.Assets);
        }
        var plan=Table.Plan(f.Account,f.Assets,run,Chest(37224),Template,Now);
        Check.Equal(full,plan.Queued);Check.Equal(!full,plan.MailId>0);
        Check.True(plan.Assets.Items.All(i=>i.Template.TemplateId==90771));
        await Write(f,plan.Character,plan.Assets,discard:true);
        Check.Equal(full?100:0,(await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Selected!.Gameplay.Mailbox.Mails.Length);
        await ApplyMail(f,run);
        Check.True(Table.Plan(f.Account,f.Assets,run,Chest(37224),Template,Now).Replay);
        Check.True(f.Assets.Receipts.Values.Single(r=>r.Revision==f.Assets.Revision).Grants.IsEmpty);
        await f.Reconnect(Guid.NewGuid());
        if(full)
        {
            Check.True(LocalLostLandChest.RetryMail(f.Account,f.Assets,Now) is null);
            var c=f.Account.Selected!;var box=c.Gameplay.Mailbox;
            var freed=LocalMailboxRules.Change(box,[box.Mails[0].MailId],0);
            await Write(f,c with {Gameplay=c.Gameplay with {Mailbox=freed}},f.Assets);
            plan=LocalLostLandChest.RetryMail(f.Account,f.Assets,Now)!;
            Check.True(plan.MailId>0&&!plan.Queued);
            await ApplyMail(f,null);
        }
        var mail=f.Account.Selected!.Gameplay.Mailbox.Mails.Single(m=>m.MailId==plan.MailId);
        Check.True(mail.Attachments.Length is >=1 and <=3);
        Check.True(mail.Attachments.All(a=>a.Asset.InstanceId!=Guid.Empty));
        Check.True(LocalLostLandChest.RetryMail(f.Account,f.Assets,Now) is null);
        var free=LocalAssetMutations.PlanChange(f.Account,f.Assets,
            f.Assets.Items.Select(row=>new LocalAssetDebit(row.InstanceId,row.Count,row)).ToImmutableArray(),[],new());
        await Write(f,f.Account.Selected!,free);
        var ids=mail.Attachments.Select(a=>a.ClaimId).ToImmutableArray();
        var (claim,assets)=LocalMailboxRules.ClaimIntoInventory(f.Account,f.Assets,ids);
        var recipient=f.Account.Selected!;
        await Write(f,recipient with {Gameplay=recipient.Gameplay with {Mailbox=claim.Mailbox}},assets);
        Check.Equal(mail.Attachments.Sum(a=>(long)a.Asset.Count),f.Assets.Items.Sum(i=>(long)i.Count));
        Check.Throws<InvalidDataException>(()=>LocalMailboxRules.ClaimIntoInventory(f.Account,f.Assets,ids));
        await f.Reconnect(Guid.NewGuid());
        Check.True(LocalLostLandChest.RetryMail(f.Account,f.Assets,Now) is null);
    }
}
