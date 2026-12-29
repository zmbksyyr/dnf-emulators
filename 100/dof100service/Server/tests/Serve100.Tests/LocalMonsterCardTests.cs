using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalMonsterCardTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("C406 tool classes, local pools, grade odds, slots and restrictions",BindRules);
        yield return ("C406 stack merge, promotion, rollback, replay, N14 and durable assets",BindTransaction);
        yield return ("C595 local upgrade rows, grade, locked and overlapping slots",Rules);
        yield return ("C595 failed draw, split, rollback, replay, N14, reload and further upgrade",Transaction);
    }
    private static LocalAssetGrant Grant(LocalPvfItemTemplates items,uint id,uint count)
    {
        items.PrepareGm(id);
        return LocalGiftBoxRules.Grant(items.GetGm(id)!,count,DateTimeOffset.UtcNow);
    }
    private static async Task Rules()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var cards=new LocalMonsterCardCatalog(provider);
        var items=new LocalPvfItemTemplates(provider);
        int[][] expected=[[100,0,0],[80,100,0],[60,100,0],[40,80,100],[0,0,0],[0,0,0],[40,80,100]];
        for(byte grade=0;grade<expected.Length;grade++)
            for(int count=1;count<=3;count++)Check.Equal(expected[grade][count-1],cards.UpgradeChance(grade,count));
        Check.True(cards.Card(3619) is {Rarity:0,MaxStage:2});
        Check.True(cards.Card(490002639) is {Rarity:2,Guaranteed:true});
        Check.True(cards.Card(490010139) is {Rarity:2,Guaranteed:true});
        Check.True(cards.Card(3758) is {Rarity:2,Guaranteed:false,CanBind:false});
        Check.True(cards.Card(3227)==null);
        var f=await QuestCinematicTests.Fixture.Create("monster_card");
        var seed=LocalAssetMutations.PlanGrant(f.Account,f.Assets,Grant(items,3619,2),Grant(items,3610,3),Grant(items,3617,1),
            Grant(items,490002639,1),Grant(items,490010139,1));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seed,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var a=f.Assets.Items.Single(x=>x.Template.TemplateId==3619);
        var b=f.Assets.Items.Single(x=>x.Template.TemplateId==3610);
        var single=f.Assets.Items.Single(x=>x.Template.TemplateId==3617);
        LocalMonsterCardPlan Run(LocalAssetsSnapshot bag,ushort slot,params ushort[] picks)=>
            LocalMonsterCardRules.Plan(f.Account,bag,new(1,slot,[..picks]),cards,_=>throw new InvalidOperationException("unexpected draw"));
        Check.Throws<InvalidDataException>(()=>Run(f.Assets,a.Slot,b.Slot));
        ushort special=f.Assets.Items.Single(x=>x.Template.TemplateId==490002639).Slot;
        Check.True(Run(f.Assets,b.Slot,special).Success&&Run(f.Assets,a.Slot,special).Success);
        Check.Throws<InvalidDataException>(()=>Run(f.Assets,b.Slot,special,b.Slot));
        Check.Throws<InvalidDataException>(()=>Run(f.Assets,b.Slot,f.Assets.Items.Single(x=>x.Template.TemplateId==490010139).Slot));
        Check.Throws<InvalidDataException>(()=>Run(f.Assets,single.Slot,single.Slot));
        Check.Throws<InvalidDataException>(()=>Run(f.Assets,b.Slot,b.Slot,b.Slot,b.Slot));
        var locked=f.Assets with {Items=f.Assets.Items.Replace(b,b with {Attributes=b.Attributes with {Locked=true}})};
        Check.Throws<InvalidDataException>(()=>Run(locked,single.Slot,b.Slot));
        var plan=Run(f.Assets,b.Slot,b.Slot,b.Slot);
        Check.Equal(b.Slot,plan.Slot);Check.Equal((byte)1,plan.Stage);
        var full=Enumerable.Range(233,LocalItemRules.BagLastSlot(b,f.Assets)-232)
            .Where(slot=>!f.Assets.Items.Any(x=>x.Location==0&&x.Slot==slot))
            .Select(slot=>b with {InstanceId=Guid.NewGuid(),Slot=(ushort)slot,Count=1});
        Check.Throws<InvalidDataException>(()=>Run(f.Assets with {Items=f.Assets.Items.AddRange(full)},b.Slot,b.Slot));
        var quick=single with {InstanceId=Guid.NewGuid(),Slot=5};
        var quickPlan=Run(f.Assets with {Items=f.Assets.Items.AddRange(full).Add(quick)},quick.Slot,b.Slot,b.Slot);
        Check.Equal(quick.Slot,quickPlan.Slot);
        Check.Throws<ProtocolException>(()=>LocalMonsterCardPackets.Read([1,233,0,1,0,233,0]));
        Check.Throws<ProtocolException>(()=>LocalMonsterCardPackets.Read([0,233,0,1,1,233,0]));
        Check.Throws<ProtocolException>(()=>LocalMonsterCardPackets.Read([0,233,0,1,0,233,0,0]));
        Check.Throws<ProtocolException>(()=>LocalMonsterCardPackets.Read([0,233,0,2,0,233,0]));
    }
    private static async Task Transaction()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var cards=new LocalMonsterCardCatalog(provider);
        var items=new LocalPvfItemTemplates(provider);
        int roll=80,calls=0;
        await using var f=await ActivityFixture.New("card_up",(store,inner,clock)=>
            new LocalMonsterCardExecutor(store,cards,inner,total=>{calls++;Check.Equal(100,total);return roll;}));
        var grant=LocalAssetMutations.PlanGrant(f.Account,f.Assets,Grant(items,3610,8));
        using(var seed=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,grant,default))
        {seed.Commit();await f.Reseed(seed.ProposedAccount);}
        var handler=LocalMonsterCardModule.Routes().Single(x=>x.Key.Opcode==595).Value;
        ushort slot=f.Assets.Items.Single(r=>r.Template.TemplateId==3610).Slot;
        async Task Call(ushort seq)
        {
            f.Frames.Clear();
            var body=new PacketWriter().U8(0).U16(slot).U8(1).U8(0).U16(slot).Bytes();
            var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,595,seq,body),
                TransportKind.Game,PacketDirection.ClientToServer);
            var result=await handler.HandleAsync(packet,f.Context,default);
            Check.True(f.Frames.Count!=0,result.Detail??result.Outcome);
        }
        await Call(10);
        Check.True(f.Frames.Select(x=>x.Opcode).SequenceEqual(new ushort[]{595,14}));
        Check.Bytes([1,0,26,14,0,0,0],f.Frames[0].Body);
        Check.Equal(7u,f.Assets.Items.Single(x=>x.Template.TemplateId==3610).Count);
        void Sql(string query)
        {
            using var db=new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={f.Path};Pooling=False");db.Open();
            using var cmd=db.CreateCommand();cmd.CommandText=query;cmd.ExecuteNonQuery();
        }
        roll=79;
        Sql("CREATE TRIGGER reject_card BEFORE INSERT ON native_item_growth WHEN NEW.template=3610 BEGIN SELECT RAISE(ABORT,'rollback'); END");
        var before=f.Assets;
        await Call(11);Check.True(f.Frames[0].Body[0]==0);
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        Sql("DROP TRIGGER reject_card");
        await Call(11);Check.Bytes([1,1,26,14,0,0,1],f.Frames[0].Body);
        Check.True(f.Frames.Select(x=>x.Opcode).SequenceEqual(new ushort[]{595,14}));
        var rows=f.Assets.Items.Where(x=>x.Template.TemplateId==3610).OrderBy(x=>x.Slot).ToArray();
        Check.Equal(2,rows.Length);Check.Equal(5u,rows[0].Count);Check.True(rows[1].Count==1&&rows[1].Raw119[18]==1);
        Check.Bytes(LocalAssetsPackets.OrdinaryBagDelta(null,rows.Select(LocalAssetsModule.ItemView).ToArray(),[],null),f.Frames[1].Body);
        var twice=f.Assets;await Call(10);Check.Equal(3,calls);
        Check.True(f.Frames.Select(x=>x.Opcode).SequenceEqual(new ushort[]{595,13}));
        Check.True(LocalItemRules.SameAssets(twice,await f.Store.ReadAssetsAsync(f.Account,default)));
        await Call(12);Check.Equal(4,calls);
        var store=SqliteStateStore.OpenPlayers(f.Path,Program.Root);
        await store.InitializeLocalEntryAsync(default);
        LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with
            {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default))
        {select.Commit();account=select.Proposed;}
        var saved=await store.ReadAssetsAsync(account,default);
        var ranked=saved.Items.Where(x=>x.Template.TemplateId==3610&&x.Attributes.EnchantUpgradeCount==1).ToArray();
        Check.Equal(2,ranked.Length);Check.True(ranked.All(x=>x.Count==1&&x.Raw119[18]==1));
        Check.True(!LocalItemRules.Stack(ranked[0],ranked[1]));
        var second=LocalMonsterCardRules.Plan(account,saved,new(13,ranked[0].Slot,[slot,slot]),cards,_=>0);
        Check.True(second.Success&&second.Stage==2&&second.Slot==ranked[0].Slot);
        using var commit=await store.PrepareGameplayChangeAsync(account,saved,account.Selected!,second.Assets,default);
        commit.Commit();
        Check.Equal((byte)2,commit.ProposedAssets.Items.Single(x=>x.Location==0&&x.Slot==second.Slot).Raw119[18]);
    }
}
