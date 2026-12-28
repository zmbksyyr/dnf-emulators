using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalVendingTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("C215 vending PVF all weighted outcomes, town, membership, locked coin and full bag",Catalog);
        yield return ("C215 vending commit, N14 balances, single N86, retry and wallet on native player storage",Transaction);
    }
    private static async Task Catalog()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var machines=new LocalVendingCatalog(provider);
        var towns=new LocalTownRoutes(provider);towns.Prepare();
        new LocalPvfItemTemplates(provider).RegisterGiftTemplates(machines.Templates);
        Check.True(machines.Find(2)==null&&machines.Find(5)==null&&machines.Find(6)==null);
        var f=await QuestCinematicTests.Fixture.Create("vending");
        var now=DateTimeOffset.UtcNow;
        foreach(var (number,id,npc,size) in new[]{(1u,7454u,80u,42),(3u,2749933u,112u,35)})
        {
            var machine=machines.Find(number)!;
            Check.Equal(npc,machine.Npc);Check.Equal(id,machine.Coin.TemplateId);Check.Equal(1u,machine.Cost);
            Check.Equal(size,machine.Prizes.Length);Check.True(towns.HasQuestNpc(f.Account.Selected!,npc));
            var initial=LocalAssetMutations.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(machine.Coin,3,now));
            using(var seed=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,initial,default))
            {seed.Commit();f.Account=seed.ProposedAccount;f.Assets=seed.ProposedAssets;}
            var coin=LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==id);
            var command=new LocalVendingCommand(1,number,coin.Slot);
            Check.Throws<InvalidDataException>(()=>LocalVendingRules.Plan(f.Account,f.Assets,command,machine,towns,now,_=>0));
            var account=f.Account with {Premium=f.Account.Premium with {BlackDiamondExpiresAt=now.AddDays(1).ToUnixTimeSeconds()}};
            var assets=f.Assets with {Premium=account.Premium};
            var locked=LocalItemRules.WithItems(assets,LocalItemRules.All(assets)
                .Select(x=>x==coin?x with {Attributes=x.Attributes with {Locked=true}}:x));
            Check.Throws<InvalidDataException>(()=>LocalVendingRules.Plan(account,locked,command,machine,towns,now,_=>0));
            Check.Throws<InvalidDataException>(()=>LocalVendingRules.Plan(account,assets,command,machines.Find(4-number)!,towns,now,_=>0));
            var absent=account with {Selected=account.Selected! with {Town=8,Area=0}};
            Check.Throws<InvalidDataException>(()=>LocalVendingRules.Plan(absent,assets,command,machine,towns,now,_=>0));
            int edge=0;
            foreach(var prize in machine.Prizes)
            {
                var plan=LocalVendingRules.Plan(account,assets,command,machine,towns,now,_=>edge);
                Check.Equal(prize,plan.Prize);Check.Equal(2u,plan.Left);
                edge+=prize.Weight;Check.Equal(prize,machine.Pick(edge-1));
                if(prize.Item==1)Check.Equal(assets.Coin+prize.Count,plan.Assets.Coin);
                else
                {
                    var added=LocalItemRules.All(plan.Assets).Single(x=>x.Template.TemplateId==prize.Item);
                    Check.Equal(prize.Count,added.Count);
                    if(prize.Item is 2681079 or 2747593)Check.Equal(now.AddDays(30).ToUnixTimeSeconds(),added.Attributes.ExpiresAt!.Value);
                }
            }
            Check.Equal(edge,machine.Weight);Check.Throws<InvalidDataException>(()=>machine.Pick(edge));
            var product=machine.Prizes[0].Template!;
            var slots=Enumerable.Range(product.FirstBagSlot,LocalItemRules.BagLastSlot(product,assets)-product.FirstBagSlot+1)
                .Concat(Enumerable.Range(3,6)).Where(s=>!LocalItemRules.All(assets).Any(r=>r.Location==0&&r.Slot==s));
            var rows=slots.Select(s=>coin with {Slot=(ushort)s,Template=product,InstanceId=Guid.NewGuid(),Count=LocalItemRules.StackCapacity(product)});
            var full=LocalItemRules.WithItems(assets,LocalItemRules.All(assets).Concat(rows));
            Check.Throws<InvalidDataException>(()=>LocalVendingRules.Plan(account,full,command,machine,towns,now,_=>0));
            Check.True(LocalItemRules.SameAssets(f.Assets,await f.Store.ReadAssetsAsync(f.Account,default)));
        }
    }
    private static async Task Transaction()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var machines=new LocalVendingCatalog(provider);
        var towns=new LocalTownRoutes(provider);towns.Prepare();
        var ordinary=machines.Find(1)!;
        var chosen=ordinary.Prizes.Single(x=>x.Item==7273);
        int calls=0;
        int Draw(int total){calls++;return ordinary.Prizes.TakeWhile(x=>x!=chosen).Sum(x=>x.Weight);}
        await using var f=await ActivityFixture.New("vending",(store,inner,clock)=>
            new LocalGmExecutor(store,new LocalGameplayRulesTests.QuestCatalog(),_=>null,new([]),
                new LocalVendingExecutor(store,machines.Find,towns,inner,Draw)));
        using var gm=new LocalGmOperatorService(Program.Work,new([]),NullLogger<LocalGmOperatorService>.Instance,route:_=>f.Context);
        gm.Register(f.Session);
        var actor=f.Account.Selected! with {Town=39,Area=0,X=2000,Y=240,Revision=f.Account.Selected!.Revision+1};
        using(var move=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Selected=actor,Characters=[actor]},false,default))
        {move.Commit();await f.Reseed(move.Proposed);}
        var grant=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],
            [LocalGiftBoxRules.Grant(ordinary.Coin,3,DateTimeOffset.UtcNow),LocalGiftBoxRules.Grant(chosen.Template!,2,DateTimeOffset.UtcNow)],new());
        using(var seed=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,grant,default))
        {seed.Commit();await f.Reseed(seed.ProposedAccount);}
        var edit=await gm.EditLiveAsync("local",f.Store,(db,tx)=>GmNativeCharacter.Handle(db,tx,1,1,"premium",
            JsonSerializer.SerializeToElement(new {type=56,days=3})),null,default,premiumSkills:new LocalGameplayRulesTests.SkillsCatalog());
        Check.True(edit is {Error:null});Check.True(f.Account.Premium.BlackDiamondExpiresAt>DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var handler=LocalVendingModule.Routes(gm).Single().Value;
        ushort slot=LocalItemRules.All(f.Assets).Single(r=>r.Template.TemplateId==7454).Slot;
        async Task Call(ushort seq,uint times=1)
        {
            f.Frames.Clear();
            byte[] body=new PacketWriter().U32(1).U32(times).U16(slot).Bytes();
            var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,215,seq,body),
                TransportKind.Game,PacketDirection.ClientToServer);
            await handler.HandleAsync(packet,f.Context,default);
        }
        await Call(9,2);Check.Equal(0,calls);Check.Equal((byte)0,f.Frames[0].Body[0]);
        void Sql(string text)
        {
            using var db=new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={f.Path};Pooling=False");db.Open();
            using var command=db.CreateCommand();command.CommandText=text;command.ExecuteNonQuery();
        }
        var before=f.Assets;
        Sql("CREATE TRIGGER reject_vending BEFORE INSERT ON native_item WHEN NEW.template=7273 BEGIN SELECT RAISE(ABORT,'vending reward rollback'); END");
        await Call(10);
        Check.True(f.Frames[0].Body[0]==0&&!f.Frames.Any(p=>p.Opcode==86));
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        Sql("DROP TRIGGER reject_vending");
        Check.Equal(1,calls);calls=0;
        await Call(10);
        Check.True(f.Frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{215,14,86}),string.Join(",",f.Frames.Select(p=>p.Opcode)));
        var ack=f.Frames[0].Body;
        Check.Equal(26+ItemCore.Width,ack.Length);Check.Equal(2u,BinaryPrimitives.ReadUInt32LittleEndian(ack.AsSpan(3)));
        Check.Equal(7273u,BinaryPrimitives.ReadUInt32LittleEndian(ack.AsSpan(7)));
        Check.Equal(3u,BinaryPrimitives.ReadUInt32LittleEndian(ack.AsSpan(32)));
        Check.Bytes(LocalGiftNoticePackets.VendingMachine(actor.Id,7273,1),f.Frames[2].Body);
        var once=f.Assets;await Call(10);Check.Equal(1,calls);
        Check.True(f.Frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{215,13}));
        Check.True(LocalItemRules.SameAssets(once,await f.Store.ReadAssetsAsync(f.Account,default)));
        chosen=ordinary.Prizes.First(x=>x.Item==1);
        await Call(11);Check.Equal(2,calls);Check.Equal(once.Coin+chosen.Count,f.Assets.Coin);
        Check.True(f.Frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{215,14}));
        var twice=f.Assets;await Call(10);Check.Equal(2,calls);
        Check.True(f.Frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{215,13}));
        Check.True(LocalItemRules.SameAssets(twice,await f.Store.ReadAssetsAsync(f.Account,default)));
        await Call(12);Check.Equal(3,calls);
        Check.True(!LocalItemRules.All(f.Assets).Any(x=>x.Template.TemplateId==7454));
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.Store.ReadAssetsAsync(f.Account,default)));
    }
}
