using System.Buffers.Binary;
using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class ItemQuickSlotsTests
{
    internal sealed class Items : ILocalItemTemplates,ILocalInventoryDiscardCatalog
    {
        public LocalItemTemplate? Get(uint id)=>id is >=10 and <=13?PotionTests.Template(id):null;
        public LocalInventoryDiscardDefinition? GetDiscard(uint id)=>Get(id) is {} t?new(id,t.ResourceHash):null;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Item quick slots independent native reverse28 fields ACK11 and list0 inventory119",Wire);
        yield return("Item quick slots all six positions swaps split merge closed capacity and forbidden categories",Rules);
        yield return("Item quick slots SQLite rollback reopen potion debit reward merge and discard preserve one UID",Storage);
        yield return("Item quick slots real TCP move use last unit clear reverse replay rollback and reconnect",CommerceIntegrationTests.ItemQuickSlotsTcp);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Item quick slots actual PVF reported consumable490703929 and ordinary potions keep their original templates",Actual);}
    internal static LocalAssetMove Move(ushort quick,ushort bag=65,uint template=10,ushort sequence=801)
        =>new(sequence,0,quick,0,0,0,bag,template,0,uint.MaxValue,0,0);
    private static Task Wire()
    {
        var request=LocalAssetsPackets.ReadMove(Convert.FromHexString("0008000000000000000000004300398C3F1D00000000FFFFFFFF0000"));
        Check.Equal((ushort)8,request.SourceSlot);Check.Equal(0u,request.SourceInstance);Check.Equal(0u,request.Count);
        Check.Equal((ushort)67,request.DestinationSlot);Check.Equal(490703929u,request.DestinationInstance);
        Check.Bytes(Convert.FromHexString("0100080000000000004300"),LocalAssetsPackets.MoveAccepted(0,8,0,0,67));
        var row=new LocalBagItemView(8,490703929,49,0,new byte[119]);var body=LocalAssetsPackets.OrdinaryBag(0,0,[row]);
        Check.Equal((byte)0,body[0]);Check.Equal((ushort)3,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(3)));
        // Two wallet rows precede the single real item; the quick bar is list0.
        int offset=5+2*119;Check.Equal((ushort)8,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(offset)));
        Check.Equal(490703929u,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(offset+2)));
        Check.Equal(49u,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(offset+6)));
        return Task.CompletedTask;
    }
    private static async Task Rules()
    {
        var f=await PotionTests.Fixture.Create();var account=f.F.Account;var before=f.F.Assets;var source=LocalItemRules.All(before).Single(r=>r.Template.TemplateId==10);
        foreach(ushort slot in Enumerable.Range(3,6).Select(i=>(ushort)i))
        {
            var moved=LocalAssetsRules.Plan(account,before,Move(slot)).Next;
            Check.True(LocalItemRules.Same(source with {Slot=slot},LocalItemRules.All(moved).Single(r=>r.InstanceId==source.InstanceId)));
            Check.Equal(before.BagExpansion,moved.BagExpansion);Check.Equal(4,LocalItemRules.All(moved).Length);
            var changed=LocalAssetsRules.ProposedAccount(account,before,moved);
            var back=LocalAssetsRules.Plan(changed,moved,new(802,0,slot,10,0,0,65,0,0,uint.MaxValue,0,0)).Next;
            Check.True(LocalItemRules.Same(source,LocalItemRules.All(back).Single(r=>r.InstanceId==source.InstanceId)));
        }
        foreach(ushort slot in new ushort[]{0,1,2,9,64,97})Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(account,before,Move(slot)));
        var locked=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(r=>r.InstanceId==source.InstanceId?r with {Attributes=r.Attributes with {Locked=true}}:r));
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(account,locked,Move(3)));
        var material=source with {InstanceId=Guid.NewGuid(),Slot=121,Template=source.Template with {TemplateId=500,FirstBagSlot=121,LastBagSlot=176}};
        var materialBag=LocalItemRules.WithItems(before,LocalItemRules.All(before).Append(material));
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(account,materialBag,Move(3,121,500)));
        foreach(var special in new[]{source.Template with {PvfGiftItem=true},source.Template with {CashPackage=true},
            source.Template with {TemplateId=LocalCommunicatorRules.ItemId},new CommerceIntegrationTests.Items().Get(20)!})
            Check.True(!LocalItemQuickSlots.Eligible(special));
        var at3=LocalAssetsRules.Plan(account,before,Move(3)).Next;var a3=LocalAssetsRules.ProposedAccount(account,before,at3);
        var swapped=LocalAssetsRules.Plan(a3,at3,new(803,0,66,11,0,0,3,10,0,uint.MaxValue,0,0)).Next;
        Check.Equal(11u,LocalItemRules.All(swapped).Single(r=>r.Slot==3).Template.TemplateId);Check.Equal(source.InstanceId,LocalItemRules.All(swapped).Single(r=>r.Slot==66).InstanceId);
        var split=LocalAssetsRules.Plan(a3,at3,new(804,0,3,10,1,0,65,0,0,uint.MaxValue,0,0)).Next;
        Check.Equal(2u,LocalItemRules.All(split).Single(r=>r.Slot==3).Count);Check.Equal(source.InstanceId,LocalItemRules.All(split).Single(r=>r.Slot==3).InstanceId);
        Check.Equal(Guid.Empty,LocalItemRules.All(split).Single(r=>r.Slot==65).InstanceId);
        var extra=source with {InstanceId=Guid.NewGuid(),Slot=69,Count=2};var mergeBag=LocalItemRules.WithItems(at3,LocalItemRules.All(at3).Append(extra));
        var merged=LocalAssetsRules.Plan(a3,mergeBag,new(805,0,69,10,1,0,3,10,3,uint.MaxValue,0,0)).Next;
        Check.Equal(4u,LocalItemRules.All(merged).Single(r=>r.Slot==3).Count);Check.Equal(source.InstanceId,LocalItemRules.All(merged).Single(r=>r.Slot==3).InstanceId);
        var fullRows=Enumerable.Range(65,32).Select(i=>source with {InstanceId=Guid.NewGuid(),Slot=(ushort)i}).Append(source with {Slot=3});
        var full=LocalItemRules.WithItems(before,fullRows);
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(account,full,new(806,0,3,10,0,0,ushort.MaxValue,0,0,uint.MaxValue,0,0)));
    }
    private static SqliteConnection Open(string file)
    {var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=file,ForeignKeys=true,Pooling=false}.ToString());db.Open();return db;}
    private static async Task Storage()
    {
        var f=await PotionTests.Fixture.Create();var before=f.F.Assets;var source=LocalItemRules.All(before).Single(r=>r.Template.TemplateId==10);
        var plan=LocalAssetsRules.Plan(f.F.Account,before,Move(7)).Next;
        using(var discarded=await f.F.Store.PrepareAssetsAsync(f.F.Account,before,plan,default)){}
        Check.True(LocalItemRules.SameAssets(before,await f.F.Store.ReadAssetsAsync(f.F.Account,default)));
        using(var db=Open(f.F.File)){using var sql=db.CreateCommand();sql.CommandText="CREATE TRIGGER reject_quick_move BEFORE UPDATE OF slot ON local_item_assets WHEN NEW.slot=7 BEGIN SELECT RAISE(ABORT,'quick slot rollback'); END";sql.ExecuteNonQuery();}
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var write=await f.F.Store.PrepareAssetsAsync(f.F.Account,before,plan,default);write.Commit();});
        Check.True(LocalItemRules.SameAssets(before,await f.F.Store.ReadAssetsAsync(f.F.Account,default)));
        using(var db=Open(f.F.File)){using var sql=db.CreateCommand();sql.CommandText="DROP TRIGGER reject_quick_move";sql.ExecuteNonQuery();}
        using(var write=await f.F.Store.PrepareAssetsAsync(f.F.Account,before,plan,default))
        {write.Commit();f.F.Account=write.ProposedAccount;f.F.Assets=write.ProposedAssets;}
        await f.F.Reconnect(Guid.NewGuid());var loaded=LocalItemRules.All(f.F.Assets).Single(r=>r.InstanceId==source.InstanceId);
        Check.Equal((ushort)7,loaded.Slot);Check.Equal(3u,loaded.Count);
        await f.Apply(LocalPotionStatus.Used);Check.Equal(2u,f.Count(10));Check.Equal(2800u,f.F.Account.Selected!.Gameplay.Progression.Hp);
        Check.Equal((ushort)7,LocalItemRules.All(f.F.Assets).Single(r=>r.InstanceId==source.InstanceId).Slot);
        var grant=LocalAssetMutations.PlanChange(f.F.Account,f.F.Assets,[],[new(source.Template,2,new(0,0))],new(),new("quickbar-reward","synthetic","two potions"));
        using(var write=await f.F.Store.PrepareGameplayChangeAsync(f.F.Account,f.F.Assets,f.F.Account.Selected!,grant,default))
        {write.Commit();f.F.Account=write.ProposedAccount;f.F.Assets=write.ProposedAssets;}
        Check.Equal(4u,f.Count(10));Check.Equal(1,LocalItemRules.All(f.F.Assets).Count(r=>r.Template.TemplateId==10));
        var receipt=f.F.Assets.Receipts["quickbar-reward"];Check.Equal((ushort)7,receipt.Grants.Single().Slot);Check.True(LocalSharedMaterialRules.GrantSlot(source.Template,7));
        var removal=LocalInventoryDiscardRules.Plan(f.F.Account,f.F.Assets,new(807,0,0,0,[new(1,7,10,1)]),new Items());
        using(var write=await f.F.Store.PrepareGameplayChangeAsync(f.F.Account,f.F.Assets,f.F.Account.Selected!,removal,default))
        {write.Commit();f.F.Account=write.ProposedAccount;f.F.Assets=write.ProposedAssets;}
        await f.F.Reconnect(Guid.NewGuid());Check.Equal(3u,f.Count(10));Check.Equal(source.InstanceId,LocalItemRules.All(f.F.Assets).Single(r=>r.Template.TemplateId==10).InstanceId);
    }
    private static Task Actual()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var templates=new LocalPvfItemTemplates(provider);templates.Prepare([490703929,1107,1113]);
        foreach(uint id in new uint[]{490703929,1107,1113})
        {var template=templates.Get(id)!;Check.True(template is not null);Check.Equal((ushort)65,template!.FirstBagSlot);Check.Equal((ushort)120,template.LastBagSlot);Check.True(LocalItemQuickSlots.Eligible(template));}
        return Task.CompletedTask;
    }
}
