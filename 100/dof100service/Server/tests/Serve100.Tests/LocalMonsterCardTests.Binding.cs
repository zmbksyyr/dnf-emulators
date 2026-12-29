using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalMonsterCardTests
{
    private static async Task BindRules()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var items=new LocalPvfItemTemplates(provider);
        var cards=new LocalMonsterCardCatalog(provider,items);
        uint[] ids=[2600479,2600480,2600481,2682573,2682574,2682575,10307440,10307439,10307441];
        for(int i=0;i<ids.Length;i++)
        {
            var tool=cards.Binder(ids[i])!;
            Check.Equal(i<3?i:i-3,(int)tool.Kind);
            Check.Equal(i<6?(i%3+1)*100:0,tool.Parameter);
            Check.Equal(i<6?-1:i-6,tool.RequiredGrade);
            Check.Equal(i>=6,tool.Tower);
            Check.Equal(i==1?25:i==2?45:1,(int)tool.MinimumLevel);
        }
        Check.True(cards.Binder(3619)==null);
        int[] weights=[5700,6900,12000,10003,57000,65000,117000,98953];
        int[] counts=[57,69,120,187,57,65,117,153];
        int[] limits=[5,4,3,2,5,5,5,2];
        int[] chances=[5,12,36,0,100,89,75,0];
        var distinct=new HashSet<uint>();
        for(int i=0;i<8;i++)
        {
            var pool=cards.Pool(i>=4,(byte)(i%4));
            Check.Equal(weights[i],pool.Total);Check.Equal(counts[i],pool.Entries.Length);
            Check.Equal(limits[i],pool.Limit);Check.Equal(chances[i],pool.HigherChance(pool.Limit));
            int roll=0;
            foreach(var entry in pool.Entries)
            {
                distinct.Add(entry.Template.TemplateId);
                Check.Equal(entry.Template,pool.Pick(roll));
                roll+=entry.Weight;
                Check.Equal(entry.Template,pool.Pick(roll-1));
            }
            Check.Equal(pool.Total,roll);
            Check.Throws<InvalidDataException>(()=>pool.Pick(roll));
            Check.Throws<InvalidDataException>(()=>pool.HigherChance(pool.Limit+1));
        }
        Check.Equal(447,distinct.Count);
        Check.True(cards.TowerUpgrade.Count==3&&Enumerable.Range(3,3).All(i=>cards.TowerUpgrade[i]==200));
        var read=LocalMonsterCardPackets.ReadBind([65,0,3,0,1,233,0,0,1]);
        Check.True(read.Source==65&&read.Picks.SequenceEqual(new ushort[]{256,233,256}));
        Check.Throws<ProtocolException>(()=>LocalMonsterCardPackets.ReadBind([65,0,1,233,0]));
        Check.Throws<ProtocolException>(()=>LocalMonsterCardPackets.ReadBind([65,0,2,233,0]));
        Check.Throws<ProtocolException>(()=>LocalMonsterCardPackets.ReadBind([65,0,2,233,0,233,0,1]));
        Check.Throws<ProtocolException>(()=>LocalMonsterCardPackets.ReadBind([65,0,6,233,0,233,0,233,0,233,0,233,0,233,0]));

        var f=await QuestCinematicTests.Fixture.Create("monster_bind_rules");
        items.Prepare(ids);
        LocalAssetGrant Make(uint id,uint count)=>LocalGiftBoxRules.Grant(items.Get(id)!,count,DateTimeOffset.UtcNow);
        var seed=LocalAssetMutations.PlanGrant(f.Account,f.Assets,Make(2600479,2),Make(10307440,1),Make(3619,4),
            Make(3610,5),Make(3600,3),Grant(items,3758,2),Grant(items,490002639,2));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seed,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        LocalItemAsset Row(uint id)=>f.Assets.Items.Single(x=>x.Template.TemplateId==id);
        var toolRow=Row(2600479);ushort src=toolRow.Slot,tower=Row(10307440).Slot;
        var row=Row(3619);ushort a=row.Slot,b=Row(3610).Slot,c=Row(3600).Slot;
        void Reject(LocalAssetsSnapshot bag,ushort source,params ushort[] picks)
            =>Check.Throws<InvalidDataException>(()=>LocalMonsterCardRules.Plan(f.Account,bag,new(9,source,[..picks]){Bind=true},
                cards,_=>throw new InvalidOperationException("不应抽取")));
        Reject(f.Assets,src,a,b);Reject(f.Assets,a,a,a);Reject(f.Assets,src,a,src);
        Reject(f.Assets,src,a,a,a,a,a);Reject(f.Assets,src,b,b,b,b,b);Reject(f.Assets,src,c,c,c);
        Reject(f.Assets,src,Row(3758).Slot,Row(3758).Slot);
        Reject(f.Assets,src,Row(490002639).Slot,Row(490002639).Slot);
        Reject(f.Assets,tower,a,a);Reject(f.Assets,tower,b,b);
        foreach(var locked in new[]{toolRow,row})Reject(f.Assets with
            {Items=f.Assets.Items.Replace(locked,locked with {Attributes=locked.Attributes with {Locked=true}})},src,a,a);
        var full=Enumerable.Range(233,LocalItemRules.BagLastSlot(row,f.Assets)-232)
            .Where(slot=>!f.Assets.Items.Any(x=>x.Location==0&&x.Slot==slot))
            .Select(slot=>row with {InstanceId=Guid.NewGuid(),Slot=(ushort)slot,Count=1});
        Reject(f.Assets with {Items=f.Assets.Items.AddRange(full)},src,a,a);
        var highest=LocalMonsterCardRules.Plan(f.Account,f.Assets,new(7,src,[c,c]){Bind=true},cards,
            total=>{Check.Equal(10003,total);return total-1;});
        Check.True(!highest.Success&&highest.Card==10319800&&highest.Stage==0);
    }

    private static async Task BindTransaction()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var items=new LocalPvfItemTemplates(provider);
        var cards=new LocalMonsterCardCatalog(provider,items);
        var rolls=new Queue<(int Total,int Roll)>([(100,1),(6900,0),(100,1),(6900,0),(100,2),(5700,0)]);
        await using var f=await ActivityFixture.New("monster_bind",(store,inner,clock)=>
            new LocalMonsterCardExecutor(store,cards,inner,total=>{var r=rolls.Dequeue();Check.Equal(r.Total,total);return r.Roll;}));
        items.Prepare([2600479,10307440,3619]);
        LocalAssetGrant Make(uint id,uint count)=>LocalGiftBoxRules.Grant(items.Get(id)!,count,DateTimeOffset.UtcNow);
        var grant=LocalAssetMutations.PlanGrant(f.Account,f.Assets,Make(2600479,2),Make(10307440,1),Make(3619,7));
        using(var seed=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,grant,default))
        {seed.Commit();await f.Reseed(seed.ProposedAccount);}
        var handler=LocalMonsterCardModule.Routes().Single(x=>x.Key.Opcode==406).Value;
        LocalItemAsset Row(uint id)=>f.Assets.Items.Single(x=>x.Template.TemplateId==id);
        ushort tool=Row(2600479).Slot,slot=Row(3619).Slot;
        async Task Call(ushort source,ushort seq)
        {
            f.Frames.Clear();
            var body=new PacketWriter().U16(source).U8(2).U16(slot).U16(slot).Bytes();
            var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,406,seq,body),
                TransportKind.Game,PacketDirection.ClientToServer);
            var result=await handler.HandleAsync(packet,f.Context,default);
            Check.True(f.Frames.Count!=0,result.Detail??result.Outcome);
        }
        void Sql(string query)
        {
            using var db=new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={f.Path};Pooling=False");db.Open();
            using var command=db.CreateCommand();command.CommandText=query;command.ExecuteNonQuery();
        }
        var before=f.Assets;
        await Call(Row(10307440).Slot,8);
        Check.True(f.Frames[0].Body[0]==0&&f.Frames.Last().Opcode==LocalServerNoticePackets.Opcode&&rolls.Count==6);
        Sql("CREATE TRIGGER reject_bind BEFORE INSERT ON native_item WHEN NEW.template=3610 BEGIN SELECT RAISE(ABORT,'rollback'); END");
        await Call(tool,10);Check.True(f.Frames[0].Body[0]==0&&rolls.Count==4);
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        Sql("DROP TRIGGER reject_bind");
        await Call(tool,10);
        Check.True(f.Frames.Select(x=>x.Opcode).SequenceEqual(new ushort[]{406,14}));
        Check.True(Row(3619).Count==5&&Row(2600479).Count==1&&Row(3610).Count==1);
        Check.Bytes(new PacketWriter().U8(1).U16(tool).U8(2).U16(slot).U16(slot).U8(1).U16(Row(3610).Slot)
            .U32(3610).U32(1).U8(0).U8(1).Bytes(),f.Frames[0].Body);
        var saved=f.Assets;
        await Call(tool,10);
        Check.True(f.Frames.Select(x=>x.Opcode).SequenceEqual(new ushort[]{406,13})&&rolls.Count==2);
        Check.True(LocalItemRules.SameAssets(saved,await f.Store.ReadAssetsAsync(f.Account,default)));
        await Call(tool,11);
        Check.True(f.Frames.Select(x=>x.Opcode).SequenceEqual(new ushort[]{406,14})&&rolls.Count==0);
        Check.True(Row(3619).Count==4&&Row(3619).Slot==slot&&!f.Assets.Items.Any(x=>x.Template.TemplateId==2600479));
        Check.Bytes(new PacketWriter().U8(1).U16(tool).U8(2).U16(slot).U16(slot).U8(1).U16(slot)
            .U32(3619).U32(4).U8(0).U8(0).Bytes(),f.Frames[0].Body);
        Check.Bytes(LocalAssetsPackets.OrdinaryBagDelta(null,[LocalAssetsModule.ItemView(Row(3619))],[tool],null),f.Frames[1].Body);
        var store=SqliteStateStore.OpenPlayers(f.Path,Program.Root);
        await store.InitializeLocalEntryAsync(default);
        LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with
            {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default))
        {select.Commit();account=select.Proposed;}
        var loaded=await store.ReadAssetsAsync(account,default);
        Check.Equal(4u,loaded.Items.Single(x=>x.Template.TemplateId==3619).Count);
        Check.Equal(1u,loaded.Items.Single(x=>x.Template.TemplateId==3610).Count);
        Check.True(loaded.Items.All(x=>x.Template.TemplateId!=2600479));
    }
}
