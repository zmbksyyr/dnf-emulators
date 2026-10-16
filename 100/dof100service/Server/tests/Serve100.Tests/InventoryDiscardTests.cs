using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class InventoryDiscardTests
{
    internal sealed class Items : ILocalItemTemplates,ILocalInventoryDiscardCatalog
    {
        public LocalItemTemplate? Get(uint id)=>new CommerceIntegrationTests.Items().Get(id);
        public LocalInventoryDiscardDefinition? GetDiscard(uint id)=>Get(id) is {} item?new(id,item.ResourceHash):null;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Inventory discard independent native18 protobuf request and deletion callback",Wire);
        yield return("Inventory discard resource restrictions do not authorize quest cash or locked lifecycle",ResourceRules);
        yield return("Inventory discard exact UID partial stack batch rollback and reconnect",Storage);
        yield return("Inventory discard real TCP18 Fate wrapper replay rejection SQL rollback and reconnect",CommerceIntegrationTests.InventoryDiscardTcp);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Inventory discard actual PVF rusty shoulder katana and ordinary potion permissions",Actual);}
    private static Task Wire()
    {
        byte[] body=Convert.FromHexString("1200000010001A0C0801102B18CFD5E9BE012001200000");
        var request=LocalInventoryDiscardPackets.Read(body);Check.Equal(0u,request.List);Check.Equal(0u,request.Context);Check.Equal((byte)0,request.State);
        Check.Equal(new LocalDiscardRow(1,43,400190159,1),request.Rows.Single());
        Check.Bytes(Convert.FromHexString("010C00000008001206082B100118011800"),LocalInventoryDiscardPackets.Accepted(request.Rows));
        Check.Bytes(Convert.FromHexString("0000000400000008001800"),LocalInventoryDiscardPackets.Rejected());
        for(int i=0;i<body.Length;i++){byte[] shortBody=body[..i];Check.Throws<ProtocolException>(()=>LocalInventoryDiscardPackets.Read(shortBody));}
        foreach(string hex in new[]{"040000001000200000","1000000010001A0A0801102B18CFD5E9BE01200000",
            "1000000010001A0A0801102B180120012001200000","130000001080001A0C0801102B18CFD5E9BE012001200000",
            "1200000010001A0C0801102B18FFD5E9BE112001200000"})
            Check.Throws<ProtocolException>(()=>LocalInventoryDiscardPackets.Read(Convert.FromHexString(hex)));
        foreach(string protobuf in new[]{"100010001A0C0801102B18CFD5E9BE0120012000",
            "10001A0E08010801102B18CFD5E9BE0120012000","100028001A0C0801102B18CFD5E9BE0120012000",
            "10001A0E0801102B18CFD5E9BE01200128002000","1080"})
        {
            byte[] bytes=Convert.FromHexString(protobuf),frame=new byte[bytes.Length+5];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(frame,(uint)bytes.Length);bytes.CopyTo(frame,4);
            Check.Throws<ProtocolException>(()=>LocalInventoryDiscardPackets.Read(frame));
        }
        return Task.CompletedTask;
    }
    private static Task ResourceRules()
    {
        var template=new Items().Get(20)!;const string plain="[attach type]\n`[free]`\n";
        Check.Equal(new LocalInventoryDiscardDefinition(20,template.ResourceHash),LocalPvfInventoryDiscard.Parse(template,plain)!);
        foreach(string restriction in new[]{"[cant delete]\n1","[drop permission]\n0","[quest]\n1","[lock]\n1","[usable period]\n1"})
            Check.True(LocalPvfInventoryDiscard.Parse(template,plain+restriction) is null);
        Check.True(LocalPvfInventoryDiscard.Parse(template,"[attach type]\n`[sealing]`\n") is null);
        Check.True(LocalPvfInventoryDiscard.Parse(template with {PvfGiftItem=true},plain) is null);
        Check.True(LocalPvfInventoryDiscard.Parse(template with {RelativeLifetimeSeconds=60},plain) is null);
        Check.True(LocalPvfInventoryDiscard.Parse(new Items().Get(10)! with {FirstBagSlot=177,LastBagSlot=232},plain) is null);
        return Task.CompletedTask;
    }
    private static async Task Storage()
    {
        var f=await QuestCinematicTests.Fixture.Create("inventory-discard");var items=new Items();
        var seeded=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[
            new(items.Get(10)!,5,new(0,0)),new(items.Get(20)!,1,new(123,10))],new(Gold:500));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seeded,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var before=f.Assets;var stack=LocalItemRules.All(before).Single(r=>r.Template.TemplateId==10);var weapon=LocalItemRules.All(before).Single(r=>r.Template.TemplateId==20);
        LocalInventoryDiscardCommand Request(params LocalInventoryDiscardLine[] rows)=>new(1,0,0,0,rows.ToImmutableArray());
        var command=Request(new(1,stack.Slot,10,2),new(1,weapon.Slot,20,1));
        var plan=LocalInventoryDiscardRules.Plan(f.Account,before,command,items);var remaining=LocalItemRules.All(plan).Single();
        Check.Equal(stack.InstanceId,remaining.InstanceId);Check.Equal(3u,remaining.Count);Check.Equal(stack.Attributes,remaining.Attributes);
        Check.Bytes(stack.Raw119.ToArray(),remaining.Raw119.ToArray());Check.Equal(before.Gold,plan.Gold);Check.Equal(before.Cera,plan.Cera);
        foreach(var invalid in new[]{command with {List=3},command with {State=1},command with {Context=1},command with {Rows=default},
            Request(new LocalInventoryDiscardLine(2,stack.Slot,10,1)),Request(new LocalInventoryDiscardLine(1,stack.Slot,11,1)),Request(new LocalInventoryDiscardLine(1,stack.Slot,10,6)),
            Request(new(1,stack.Slot,10,1),new(1,stack.Slot,10,1)),Request(new(1,stack.Slot,10,2),new(1,64,20,1))})
            Check.Throws<InvalidDataException>(()=>LocalInventoryDiscardRules.Plan(f.Account,before,invalid,items));
        var locked=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(r=>r.InstanceId==weapon.InstanceId?r with {Attributes=r.Attributes with {Locked=true}}:r));
        Check.Throws<InvalidDataException>(()=>LocalInventoryDiscardRules.Plan(f.Account,locked,command,items));
        var moved=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(r=>r.InstanceId==weapon.InstanceId?r with {Location=3,Slot=12}:r));
        Check.Throws<InvalidDataException>(()=>LocalInventoryDiscardRules.Plan(f.Account,moved,command,items));
        var executor=new LocalCommerceExecutor(f.Store,CommerceTests.FixtureCatalog(),items,new FoundationExecutor());
        var abandoned=await executor.ExecuteAsync(command,f.Context(),default);using(abandoned.Prepared){}
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        using(var db=CommerceOpen(f.File))
        {using var sql=db.CreateCommand();sql.CommandText="CREATE TRIGGER reject_discard BEFORE DELETE ON local_weapon_assets BEGIN SELECT RAISE(ABORT,'discard rollback'); END";sql.ExecuteNonQuery();}
        var failed=await executor.ExecuteAsync(command,f.Context(),default);Check.Equal(LocalCommerceStatus.PersistenceFailure,((LocalCommerceOutcome)failed.Outcome!).Result);
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        using(var db=CommerceOpen(f.File)){using var sql=db.CreateCommand();sql.CommandText="DROP TRIGGER reject_discard";sql.ExecuteNonQuery();}
        var effect=await executor.ExecuteAsync(command,f.Context(),default);using(var prepared=effect.Prepared)
        {
            Check.True(prepared is not null);Check.True(prepared!.Commit() is null);var result=(LocalCommerceOutcome)prepared.Success.Outcome!;
            Check.Equal(LocalCommerceStatus.InventoryDiscarded,result.Result);f.Account=result.Account;f.Assets=result.Assets!;
        }
        Check.Equal(before.Gold,f.Assets.Gold);Check.Equal(0,f.Assets.Receipts.Count-before.Receipts.Count);
        var old=f.Account;await f.Reconnect(Guid.NewGuid());Check.Equal(3u,LocalItemRules.All(f.Assets).Single().Count);Check.Equal(stack.InstanceId,LocalItemRules.All(f.Assets).Single().InstanceId);
        var stale=await executor.ExecuteAsync(command,f.Context(old),default);Check.Equal(LocalCommerceStatus.LeaseLost,((LocalCommerceOutcome)stale.Outcome!).Result);
    }
    private static Microsoft.Data.Sqlite.SqliteConnection CommerceOpen(string file)
    {var db=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder{DataSource=file,ForeignKeys=true,Pooling=false}.ToString());db.Open();return db;}
    private static Task Actual()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var items=new LocalPvfItemTemplates(provider);items.Prepare([27601,400190159,1107]);
        foreach(uint id in new uint[]{27601,400190159,1107})
        {Check.True(items.Get(id) is not null);Check.True(items.GetDiscard(id) is {} allowed && allowed.Template==id && allowed.ResourceHash==items.Get(id)!.ResourceHash);}
        return Task.CompletedTask;
    }
}
