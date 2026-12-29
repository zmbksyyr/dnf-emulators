using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalTeleportTests
{
    internal static readonly LocalItemTemplate Item=new(490701707,LocalItemKind.Stackable,65,120,ushort.MaxValue,999,0,1,1,new string('A',64))
        {WeaponQualification=LocalWeaponQualification.None};
    internal static readonly LocalTownPoint Arrival=new(39,0,582,177,5);
    internal sealed class Catalog : ILocalTeleportCatalog
    {
        public LocalTeleportDefinition? Get(uint id)=>id==Item.TemplateId?new(Item,10000,[Arrival],new string('B',64)):null;
        public LocalAuraTeleportDefinition? Aura(uint id)=>id==501?new(id,SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar,9,id).ResourceHash,300):null;
    }
    internal sealed class Towns : ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>town==38&&area==1;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>town==38&&area==1||town==39&&area==0;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Teleport catalog recognizes resource type attributes and alternate IDs without authorizing unrelated items",Resources);
        yield return("Teleport potion transaction failure tamper cooldown ownership and reload preserve item and position",Transactions);
        yield return("Teleport from the guild window spends five guild coins and is refused without them",Guild);
        yield return("Teleport from the assist map is free, has no cooldown and keeps town rules",Assist);
        yield return("Teleport personal aura native point qualification cooldown and cold inventory",Personal);
    }
    private static async Task Guild()
    {
        // 格子、道具、背包均为 0，末字节 3。
        byte[] wire=Convert.FromHexString("0000000000000027000000004602B10003");
        var request=LocalTeleportPackets.Read(wire);
        Check.Equal(new LocalTeleportRequest(0,0,0,39,0,582,177,3),request);
        wire[^1]=2;Check.Throws<ProtocolException>(()=>LocalTeleportPackets.Read(wire));
        var f=await LocalGmGameTests.New("guild-warp");
        var executor=new LocalTeleportExecutor(f.Store,new Catalog(),new Towns(),new FoundationExecutor(),()=>2000000000000);
        var use=new LocalTeleportCommand(7,0,0,LocalGuildTeleportDefinition.List,39,0,582,177,3);
        async Task<LocalTeleportStatus> Move(LocalTeleportCommand command)
        {
            var context=new CommandContext(f.Account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot),f.Account).Add(typeof(LocalAssetsSnapshot),f.Assets)
                .Add(typeof(LocalChannelState),new LocalChannelState(LocalChannelKind.Town))));
            return ((LocalTeleportOutcome)f.Apply(await executor.ExecuteAsync(command,context,default)).Outcome!).Result;
        }
        Check.Equal(LocalTeleportStatus.Rejected,await Move(use));
        await f.Save(f.Account.Selected!,LocalAssetMutations.PlanGrant(f.Account,f.Assets,
            new LocalAssetGrant(Item with {TemplateId=LocalGuildFeeCommand.CoinItem},7,new(0,0))));
        Check.Equal(LocalTeleportStatus.Used,await Move(use));
        Check.Equal(2u,f.Assets.Items.Single().Count);Check.Equal(Arrival,LocalTownRules.Point(f.Account.Selected!));
        Check.Equal(LocalTeleportStatus.Rejected,await Move(use with {Sequence=8}));
    }
    private static async Task Assist()
    {
        var f=await LocalGmGameTests.New("assist-warp");
        var executor=new LocalTeleportExecutor(f.Store,new Catalog(),new Towns(),new FoundationExecutor(),()=>2000000000000);
        var use=new LocalTeleportCommand(7,0,0,LocalAssistTeleportDefinition.List,39,0,582,177);
        async Task<LocalTeleportStatus> Move(LocalTeleportCommand command)
            =>((LocalTeleportOutcome)f.Apply(await executor.ExecuteAsync(command,f.Context,default)).Outcome!).Result;
        Check.Equal(LocalTeleportStatus.Rejected,await Move(use with {Town=76}));
        Check.Equal(LocalTeleportStatus.Used,await Move(use));Check.Equal(Arrival,LocalTownRules.Point(f.Account.Selected!));
        Check.Equal(LocalTeleportStatus.Used,await Move(use with {Sequence=8,X=600}));
        Check.Equal((ushort)600,f.Account.Selected!.X);Check.True(f.Assets.Items.IsEmpty);
    }
    private static async Task Personal()
    {
        byte[] wire=Convert.FromHexString("FFFFFFFFFFFFFFFF27000000004602B1000500000000000000");
        Check.Equal(new LocalTeleportRequest(9,0,3,39,0,582,177),LocalTeleportPackets.ReadAura(wire));
        Check.Throws<ProtocolException>(()=>LocalTeleportPackets.ReadAura(wire[..^1]));
        foreach(int at in new[]{0,7,9,14,16,17,24})
        {
            var bad=wire.ToArray();bad[at]=0x80;
            Check.Throws<ProtocolException>(()=>LocalTeleportPackets.ReadAura(bad));
        }
        var f=await LocalGmGameTests.New("aura-warp");
        var catalog=new Catalog();var towns=new Towns();var aura=catalog.Aura(501)!;
        const string text="[equipment type]\n`[aurora avatar]` 0\n[aura ability]\n`[upgrade solo teleport]` 300\n[/aura ability]";
        Check.Equal(aura,LocalTeleportCatalog.ParseAura(501,text,aura.ResourceHash)!);
        Check.True(LocalTeleportCatalog.ParseAura(501,text.Replace("solo","party"),aura.ResourceHash) is null);
        var use=new LocalTeleportCommand(7,9,501,3,39,0,582,177);long now=2000000000000;
        var executor=new LocalTeleportExecutor(f.Store,catalog,towns,new FoundationExecutor(),()=>now);
        async Task<LocalTeleportOutcome> Move(LocalTeleportCommand request)
        {
            var context=new CommandContext(f.Account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot),f.Account).Add(typeof(LocalAssetsSnapshot),f.Assets)
                .Add(typeof(LocalChannelState),new LocalChannelState(LocalChannelKind.Town))));
            return (LocalTeleportOutcome)f.Apply(await executor.ExecuteAsync(request,context,default)).Outcome!;
        }
        Check.Equal(LocalTeleportStatus.Rejected,(await Move(use)).Result);
        var grant=LocalGiftSpecialRewards.Avatar(new(SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar,9,501),
            new Dictionary<byte,ushort>{{0,ushort.MaxValue}}.ToImmutableDictionary()){Model=3},0,DateTimeOffset.UtcNow,1234567);
        var c=f.Account.Selected!;
        await f.Save(c with {Gameplay=LocalSpecialAssetsRules.PlanGrant(c.Gameplay,[grant])},f.Assets);
        Check.Equal(LocalTeleportStatus.Rejected,(await Move(use)).Result);
        c=f.Account.Selected!;var row=c.Gameplay.SpecialAssets.Items.Single() with {Location=3,Slot=9};
        LocalCharacter Wearing(LocalSpecialAsset item)=>c with {Gameplay=c.Gameplay with {SpecialAssets=new([item])}};
        foreach(var invalid in new[]{row with {Slot=11},row with {Attributes=row.Attributes with {ExpiresAt=now/1000}}})
            Check.Throws<InvalidDataException>(()=>LocalTeleportRules.Plan(f.Account with {Selected=Wearing(invalid)},f.Assets,use,aura,now,towns));
        await f.Save(Wearing(row),f.Assets);
        Check.Equal(LocalTeleportStatus.Rejected,(await Move(use with {Town=75})).Result);
        var result=await Move(use);Check.True(result.Result==LocalTeleportStatus.Used,result.Reason??result.Status);
        Check.Equal(LocalTeleportStatus.Rejected,(await Move(use with {Sequence=8})).Result);
        var restored=(await new SqliteStateStore(f.Path).ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Selected!;
        Check.Equal(Arrival,LocalTownRules.Point(restored));Check.Equal(now+300000,restored.Gameplay.AuraTeleportReadyAt);
        Check.Equal(0L,restored.Gameplay.TeleportPotionUsedAt);Check.Equal(row.InstanceId,restored.Gameplay.SpecialAssets.Items.Single().InstanceId);
    }
    private static Task Resources()
    {
        const string text="[name]\n`Synthetic teleport`\n[stackable type]\n`[teleport potion]` 0\n[minimum level]\n60\n[usable job]\n`[all]`\n[/usable job]\n[cool time]\n10000\n[attach type]\n`[account]`\n";
        var catalog=new LocalTeleportCatalog("[warp town]\n39 0 582 177\n",new string('B',64));
        foreach(uint id in new uint[]{490701707,87654321})
        {
            var template=LocalPvfItemTemplates.ParseGm(id,false,text,new string('A',64))!;
            catalog.Prepare(template,text);var definition=catalog.Get(id)!;
            Check.True(definition is not null);Check.Equal(id,definition!.Item.TemplateId);
            Check.Equal((byte)60,definition.Item.MinimumLevel);Check.Equal(10000U,definition.CooldownMilliseconds);
            Check.Equal(Arrival,definition.Destinations.Single());
        }
        string changed=text.Replace("60\n","80\n",StringComparison.Ordinal).Replace("10000\n","2500\n",StringComparison.Ordinal);
        var source=LocalPvfItemTemplates.ParseGm(87654322,false,changed,new string('C',64))!;
        catalog.Prepare(source,changed);Check.Equal((byte)80,catalog.Get(source.TemplateId)!.Item.MinimumLevel);
        Check.Equal(2500U,catalog.Get(source.TemplateId)!.CooldownMilliseconds);
        Check.Equal(2500U,LocalTeleportCatalog.Parse(source,changed+"[price]\n1\n",[Arrival],new string('B',64)).CooldownMilliseconds);
        foreach(string bad in new[]{text.Replace("[teleport potion]","[waste]",StringComparison.Ordinal),
            text.Replace("10000","-1",StringComparison.Ordinal),
            text.Replace("10000","2147483648",StringComparison.Ordinal),
            text+"[action type]\n`[level up ticket]`\n",
            text+"[cool time]\n1\n",
            text+"[price]\n-1\n",
            text+"[price]\ninvalid\n"})
        {
            var rejected=new LocalTeleportCatalog("[warp town]\n39 0 582 177\n",new string('B',64));
            rejected.Prepare(catalog.Get(490701707)!.Item,bad);Check.True(rejected.Get(490701707) is null);
        }
        Check.Throws<InvalidDataException>(()=>LocalTeleportCatalog.Parse(source with {MinimumLevel=1},changed,[Arrival],new string('B',64)));
        return Task.CompletedTask;
    }
    internal static Task Seed(LocalGmGameTests.Fixture f)=>f.Save(f.Account.Selected!,
        LocalAssetMutations.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(Item,2,new(0,0))));
    private static async Task Transactions()
    {
        var f=await LocalGmGameTests.New("teleport-transaction");await Seed(f);long now=2000000000000;
        var catalog=new Catalog();var towns=new Towns();var use=new LocalTeleportCommand(1,3,Item.TemplateId,0,39,0,32767,32767);
        var executor=new LocalTeleportExecutor(f.Store,catalog,towns,new FoundationExecutor(),()=>now);
        var before=f.Assets;var character=f.Account.Selected!;
        var plan=LocalTeleportRules.Plan(f.Account,before,use,catalog.Get(Item.TemplateId)!,now,towns);
        var explicitPoint=LocalTeleportRules.Plan(f.Account,before,use with {X=600,Y=200},catalog.Get(Item.TemplateId)!,now,towns);
        Check.Equal(new LocalTownPoint(39,0,600,200,5),LocalTownRules.Point(explicitPoint.Character));
        await Check.ThrowsAsync<InvalidDataException>(async()=>
            {using var w=await f.Store.PrepareTeleportAsync(f.Account,before,plan with {Character=plan.Character with {Level=100}},default);});
        using(var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=f.Path,Pooling=false}.ToString()))
        {db.Open();using var cmd=db.CreateCommand();cmd.CommandText="CREATE TRIGGER teleport_fail BEFORE UPDATE OF town ON local_entry_characters BEGIN SELECT RAISE(ABORT,'teleport rollback'); END;";cmd.ExecuteNonQuery();}
        var failed=(LocalTeleportOutcome)f.Apply(await executor.ExecuteAsync(use,f.Context,default)).Outcome!;
        Check.True(failed.Result==LocalTeleportStatus.PersistenceFailure,failed.Reason??failed.Result.ToString());await f.ColdUnchanged(before);
        Check.Equal(LocalTownRules.Point(character),LocalTownRules.Point((await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Selected!));
        using(var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=f.Path,Pooling=false}.ToString()))
        {db.Open();using var cmd=db.CreateCommand();cmd.CommandText="DROP TRIGGER teleport_fail";cmd.ExecuteNonQuery();}
        var used=(LocalTeleportOutcome)f.Apply(await executor.ExecuteAsync(use,f.Context,default)).Outcome!;
        Check.Equal(LocalTeleportStatus.Used,used.Result);Check.Equal(1U,f.Assets.Items.Single().Count);
        Check.Equal(Arrival,LocalTownRules.Point(f.Account.Selected!));Check.Equal(now,f.Account.Selected!.Gameplay.TeleportPotionUsedAt);
        var replayContext=new CommandContext(f.Account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),f.Account).Add(typeof(LocalAssetsSnapshot),f.Assets)
            .Add(typeof(LocalTeleportReplay),used.Replay!).Add(typeof(LocalTownRecovery),used.Recovery!)));
        Check.Equal(LocalTeleportStatus.Replay,((LocalTeleportOutcome)(await executor.ExecuteAsync(use,replayContext,default)).Outcome!).Result);
        Check.Equal(LocalTeleportStatus.Rejected,((LocalTeleportOutcome)(await executor.ExecuteAsync(use with {Sequence=2},f.Context,default)).Outcome!).Result);
        Check.Equal(LocalTeleportStatus.Rejected,((LocalTeleportOutcome)(await executor.ExecuteAsync(use with {Town=76},f.Context,default)).Outcome!).Result);
        var restored=await new SqliteStateStore(f.Path).ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(Arrival,LocalTownRules.Point(restored.Selected!));Check.Equal(now,restored.Selected!.Gameplay.TeleportPotionUsedAt);
        Check.Equal(1U,(await f.Store.ReadAssetsAsync(restored,default)).Items.Single().Count);
        using(var takeover=await f.Store.PrepareLoginAsync(Guid.NewGuid(),default))takeover.Commit();
        now+=10001;Check.Equal(LocalTeleportStatus.LeaseLost,((LocalTeleportOutcome)(await executor.ExecuteAsync(use,f.Context,default)).Outcome!).Result);
        var dto=LocalTeleportPackets.Read(Convert.FromHexString("03008B833F1D002700000000FF7FFF7F"));
        Check.Equal(Item.TemplateId,dto.TemplateId);Check.Equal(39U,dto.Town);Check.Equal((ushort)32767,dto.X);
        Check.True(dto.NativeMode is null);
        // Independent17B field vector matching the native potion producer, distinct from the16B legacy entry.
        var selected=LocalTeleportPackets.Read(Convert.FromHexString("05008B833F1D0014000000022E02840101"));
        Check.Equal(new LocalTeleportRequest(5,490701707,0,20,2,558,388,1),selected);
        Check.Equal((byte?)255,LocalTeleportPackets.Read(Convert.FromHexString("05008B833F1D0014000000022E028401FF")).NativeMode);
        Check.Throws<ProtocolException>(()=>LocalTeleportPackets.Read(new byte[15]));
        Check.Throws<ProtocolException>(()=>LocalTeleportPackets.Read(Convert.FromHexString("05008B833F1D0014000000022E0284010100")));
        Check.Throws<ProtocolException>(()=>LocalTeleportPackets.Read(Convert.FromHexString("41008B833F1D072700000000FF7FFF7F")));
    }
}
