using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static class WeiyangCraftFlowTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Weiyang 47/48 craft routes commit and roll back native instances, gold and materials",Flow);
    }

    private sealed record Seed(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):SessionCommand,IModuleOutcome
    {
        public string Status=>"Seed";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets,LocalDungeonState.Empty];
    }

    private sealed class Bootstrap(ICommandExecutor executor):ICommandExecutor,IFrameHandler
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is Seed seed?ValueTask.FromResult(new CommandEffect("Seed",seed)):executor.ExecuteAsync(command,context,token);
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>ValueTask.FromResult(new RouteResult("Ordinary"));
    }

    private static async Task Flow()
    {
        const uint jade=400410171,soul=490015887,essence=490015886;
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var items=new LocalPvfItemTemplates(resources);
        var weiyang=LocalWeiyangCatalog.Load(resources);
        items.Prepare([soul,essence]);
        Check.True(items.Get(soul)!=null&&items.Get(essence)!=null,"Missing Weiyang material templates");
        foreach(uint id in LocalWeiyangReturn.Fragments)items.PrepareGm(id);
        Check.True(LocalWeiyangReturn.Fragments.All(id=>items.Get(id) is {AccountCommonInventory:true,PvfGiftItem:true}),
            "Compass fragments must use the account common inventory");
        var old=await LocalGmGameTests.New("weiyang-craft",weight:100000);
        var path=Path.Combine(Program.Work,"weiyang-craft-"+Guid.NewGuid().ToString("N"),"players.sqlite3");
        await SqliteStateStore.CreatePlayersAsync(path,old.Path,null,default);
        var store=SqliteStateStore.OpenPlayers(path,Path.GetDirectoryName(path)!);
        await store.InitializeLocalEntryAsync(default);
        var bootstrap=new Bootstrap(new LocalWeiyangCraftExecutor(store,items,new FoundationExecutor(),()=>weiyang));
        await using var session=new GameSession(4,bootstrap);
        LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(session.Id,default)){login.Commit();account=login.Proposed;}
        var character=account.Characters.Single();
        using(var select=await store.PrepareSaveAsync(account,account with
            {Phase=LocalEntryPhase.TownReady,Selected=character},false,default))
        {select.Commit();account=select.Proposed;}
        var before=await store.ReadAssetsAsync(account,default);
        var next=LocalAssetMutations.PlanChange(account,before,[],[new(items.Get(soul)!,600,new(0,0))],new(Gold:30000));
        using(var save=await store.PrepareGameplayChangeAsync(account,before,account.Selected! with {Level=100},next,default))
        {save.Commit();account=save.ProposedAccount;before=save.ProposedAssets;}
        var town=account.Selected! with {Town=126,Area=2,X=356,Y=335,Revision=account.Selected!.Revision+1};
        using(var move=await store.PrepareSaveAsync(account,account with {Selected=town,Characters=[town]},false,default))
        {move.Commit();account=move.Proposed;}
        before=await store.ReadAssetsAsync(account,default);
        await session.SubmitAsync(new Seed(account,before));
        var routes=LocalWeiyangModule.Routes(new ushort[]{19,26}.Select(op=>new KeyValuePair<RouteKey,IFrameHandler>(
            new(TransportKind.Game,PacketDirection.ClientToServer,1,op),bootstrap))).ToDictionary(r=>r.Key.Opcode,r=>r.Value);
        var frames=new List<WirePacket>();
        var context=new RouteContext(session,(raw,_)=>
        {
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask){ChannelId=LocalChannelCatalog.WeiyangId};
        void Sql(string sql)
        {
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Mode=SqliteOpenMode.ReadWrite,
                Pooling=false,ForeignKeys=true}.ToString());db.Open();
            using var cmd=db.CreateCommand();cmd.CommandText=sql;cmd.ExecuteNonQuery();
        }
        void Add(byte list,ushort slot,uint template)
        {
            var core=new PacketWriter().U16(slot).U32(template).U32(list==47?50000u:1u).Raw(new byte[143]).Bytes();
            if(list==47){core[128]=8;core[132]=50;}
            else{core[128]=0x3B;core[129]=1;}
            Sql($"""
                INSERT INTO native_weiyang_instance(character_id,list,slot,template,core,identity,origin,locked,expires,trade_consumed)
                SELECT native_id,{list},{slot},{template},X'{Convert.ToHexString(core)}','{list}-{slot}','GM',0,0,0 FROM s9a1_roster;
                """);
            if(list==48)Sql($"""
                INSERT INTO native_weiyang_compass(character_id,slot,template,special,origin,created_utc)
                SELECT native_id,{slot},{template},X'3B010000000000000000000000000000','GM','20261221' FROM s9a1_roster;
                """);
        }
        foreach(ushort slot in new ushort[]{0,1,2,3,7})Add(47,slot,jade);
        Add(47,100,400410000);
        uint[] bound=[490015177,490015182,490015187,490015192];
        for(ushort i=0;i<4;i++)Add(48,i,bound[i]);
        LocalAccountSnapshot Owner()=>session.Snapshot.Get<LocalAccountSnapshot>()!;
        LocalAssetsSnapshot Assets()=>session.Snapshot.Get<LocalAssetsSnapshot>()!;
        long Count(uint id)=>Assets().Items.Where(x=>x.Location==0&&x.Template.TemplateId==id).Sum(x=>(long)x.Count);
        ushort seq=0;
        async Task<RouteResult> Send(ushort op,byte[] body)
        {
            frames.Clear();
            var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,++seq,body);
            return await routes[op].HandleAsync(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer),context,default);
        }
        async Task<ImmutableArray<LocalWeiyangRow>> Run(ushort op,byte[] body,params ushort[] order)
        {
            var initial=await store.ReadWeiyangRowsAsync(Owner(),true,default);
            Sql("CREATE TRIGGER abort_craft AFTER DELETE ON native_weiyang_instance BEGIN SELECT RAISE(ABORT,'rollback'); END");
            var failed=await Send(op,body);
            Sql("DROP TRIGGER abort_craft");
            Check.True(failed.Outcome=="LocalWeiyangCraftRejected"&&frames.Count==1&&frames[0].Opcode==op,
                $"Rollback C{op}: {failed.Outcome} {failed.Detail}");
            var rolled=await store.ReadWeiyangRowsAsync(Owner(),true,default);
            Check.True(initial.Rows.Length==rolled.Rows.Length&&initial.Rows.All(x=>rolled.Rows.Any(x.Same)));
            Check.True(LocalItemRules.SameAssets(initial.Assets!,rolled.Assets!)&&LocalItemRules.SameAssets(Assets(),rolled.Assets!));
            var result=await Send(op,body);
            Check.True(result.Outcome==(op==19?"LocalWeiyangMoved":"LocalWeiyangCrafted"),$"C{op}: {result.Outcome} {result.Detail}");
            Check.True(frames.Select(f=>f.Opcode).SequenceEqual(order)&&frames[^1].Class==1&&frames[^1].Body[0]==1);
            var saved=await store.ReadWeiyangRowsAsync(Owner(),true,default);
            Check.True(LocalItemRules.SameAssets(Assets(),saved.Assets!));
            return saved.Rows;
        }
        Check.Equal("Ordinary",(await Send(19,[0])).Outcome);
        Check.Equal("Ordinary",(await Send(26,[0])).Outcome);
        var gold=Assets().Gold;
        uint materialSlot=Assets().Items.Single(x=>x.Template.TemplateId==soul).Slot;
        var equip=Convert.FromHexString("2FC80000000000000000002F03003BC6DD1700000000FFFFFFFF000000000000");
        var rows=await Run(19,equip,19);
        Check.True(rows.Any(x=>x is {List:47,Slot:200,Identity:"47-3"}));
        // 佩戴后任何一次角色投影都要带上玉石，否则客户端会把属性清掉。
        LocalCharacterView Worn()=>LocalWeiyangModule.Decorate(context,LocalEntryModule.View(Owner().Selected!));
        var jadeRow=Convert.FromHexString("C83BC6DD1708000000320000000000000000000000");
        Check.True(Worn().Jades is [{Slot:200,TemplateId:jade}]);
        NativeGameCodec.Enabled=true;
        try
        {
            foreach(var body in new[]{LocalActorProjection.Mode1(context,LocalEntryModule.View(Owner().Selected!)),
                LocalActorProjection.Mode3(context,LocalEntryModule.View(Owner().Selected!))})
                Check.True(body.AsSpan().IndexOf([(byte)1,..jadeRow])>0,"Worn jade is missing from the actor projection");
            Check.True(LocalActorProjection.Mode1(context,LocalEntryModule.View(Owner().Selected!),duelLoading:true).AsSpan().IndexOf(jadeRow)<0);
        }
        finally{NativeGameCodec.Enabled=false;}
        var unequip=Convert.FromHexString("2FC8003BC6DD17000000002F03000000000000000000FFFFFFFF000000000000");
        rows=await Run(19,unequip,19);
        Check.True(rows.Any(x=>x is {List:47,Slot:3,Identity:"47-3"})&&Worn().Jades.Count==0);
        // 成品服 233256 #2638 的请求形状：司南栏内换格，换过去再换回来。
        var ticketMove=Convert.FromHexString("30160000000000000000003003000000000000000000FFFFFFFF000000000000");
        BitConverter.GetBytes(bound[3]).CopyTo(ticketMove,14);
        rows=await Run(19,ticketMove,19);
        Check.Bytes(Convert.FromHexString("013016000000000030030000"),[..frames[0].Body,..new byte[12-frames[0].Body.Length]]);
        Check.True(rows.Any(x=>x is {List:48,Slot:22,Identity:"48-3"})&&!rows.Any(x=>x is {List:48,Slot:3}));
        var ticketBack=Convert.FromHexString("30160000000000000000003003000000000000000000FFFFFFFF000000000000");
        BitConverter.GetBytes(bound[3]).CopyTo(ticketBack,3);
        rows=await Run(19,ticketBack,19);
        Check.True(rows.Any(x=>x is {List:48,Slot:3,Identity:"48-3"})&&rows.Count(x=>x.List==48)==4);
        // 正式路由里副职业分解包在未央外面，容器 47 必须原样交给未央。
        routes[26]=LocalExpertJobModule.Routes([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,26),routes[26])],null!,null!)
            .Single(r=>r.Key.Opcode==26).Value;
        rows=await Run(26,Convert.FromHexString("2FFFFF7888D717020700640000000000"),14,13,26);
        Check.True(!rows.Any(x=>x.List==47&&x.Slot is 7 or 100)&&Count(soul)==603&&Count(essence)==3&&Assets().Gold==gold);
        var compound=new PacketWriter().Raw(new byte[13]).U8(1).U32(0).U32(jade).U32(1).U32(jade).U32(materialSlot).Bytes();
        rows=await Run(1783,compound,14,13,1783);
        var mixed=rows.Single(x=>x.List==47&&x.Slot==0);
        Check.True(mixed.Identity!="47-0"&&!rows.Any(x=>x.List==47&&x.Slot==1)&&Count(soul)==601&&Assets().Gold==gold-10000);
        var seal=new PacketWriter().Raw(new byte[13]).U32(0).U32(jade).U32(materialSlot).Bytes();
        rows=await Run(1784,seal,14,13,1784);
        Check.True(rows.Single(x=>x.Identity==mixed.Identity).Core[13]==1&&Count(soul)==101&&Assets().Gold==gold-10000);
        var exchange=new PacketWriter().Raw(new byte[13]);
        for(ushort i=0;i<4;i++)exchange.U32(i).U32(bound[i]);
        rows=await Run(1822,exchange.Bytes(),14,1822);
        var ticket=rows.Single(x=>x.List==48);
        Check.True(ticket.Slot==0&&LocalWeiyangTicket.Find(ticket.Template) is {Floor:<=3,Kind:LocalWeiyangTicketKind.Solo}&&ticket.Core[10]==32&&frames[0].Body[0]==48);
        var fuse=new PacketWriter().Raw(new byte[13]).U32(ticket.Slot).U32(ticket.Template).U32(2).U32(0).Bytes();
        rows=await Run(1823,fuse,14,14,1823);
        var updated=rows.Single(x=>x.List==48);
        Check.True(frames[0].Body[0]==47&&frames[1].Body[0]==48&&!rows.Any(x=>x.List==47&&x.Slot==2));
        Check.True(updated.Identity==ticket.Identity&&Enumerable.Range(128,8).Count(i=>updated.Core[i]!=ticket.Core[i])==1);
        var cold=await store.ReadWeiyangAsync(Owner(),false,default);
        Check.Bytes(updated.Core.ToArray(),cold.Tickets.Single().Core.ToArray());
        Check.True(Assets().Gold==gold-10000&&Count(soul)==101&&Count(essence)==3);

        // 普通频道的未央幻境与 CH.69 都有怀隐。分解两种玉共用 C26，合成、司南仍受原场景限制。
        context=context with {ChannelId=19};
        async Task Visit(ushort townId)
        {
            var owner=Owner();
            var actor=owner.Selected! with {Town=townId,Area=0,X=679,Y=232,Revision=owner.Selected!.Revision+1};
            using(var move=await store.PrepareSaveAsync(owner,owner with {Selected=actor,Characters=[actor]},false,default))
            {move.Commit();owner=move.Proposed;}
            await session.SubmitAsync(new Seed(owner,await store.ReadAssetsAsync(owner,default)));
        }
        Add(47,8,jade);Add(47,101,400410000);
        var batch=new PacketWriter().U8(47).U16(ushort.MaxValue).U32(400001114).U8(2).U16(8).U16(101).Raw(new byte[108]).Bytes();
        await Visit(38);
        Check.Equal("Scene",(await Send(26,batch)).Detail);
        Check.Bytes([0,20,0],frames.Single().Body);
        await Visit(125);
        Check.Equal("Scene",(await Send(1784,seal)).Detail);
        var badNpc=(byte[])batch.Clone();Array.Clear(badNpc,3,4);
        Check.Equal("Npc",(await Send(26,badNpc)).Detail);
        Sql("UPDATE native_weiyang_instance SET locked=1 WHERE list=47 AND slot=101");
        Check.Equal("Invalid",(await Send(26,batch)).Detail);
        Check.Bytes([0,20,0],frames.Single().Body);
        Sql("UPDATE native_weiyang_instance SET locked=0 WHERE list=47 AND slot=101");
        rows=await Run(26,batch,14,13,26);
        Check.True(!rows.Any(x=>x.List==47&&x.Slot is 8 or 101)&&Count(soul)==104&&Count(essence)==6);
        Check.True(frames[0].Body[0]==47&&frames[1].Body[0]==0&&frames[2].Body[9]==2);
        Check.Equal("Invalid",(await Send(26,batch)).Detail);
        Check.True(Count(soul)==104&&Count(essence)==6&&Assets().Gold==gold-10000);

        // 第一件可叠入辟邪玉魂，第二件玉荣精华无空格，整批应保留，只有此时返回空间不足。
        var stack=Assets().Items.Single(x=>x.Template.TemplateId==essence);
        var page=stack.Template;
        int capacity=LocalItemRules.GrantLastSlot(page,Assets())-LocalItemRules.GrantFirstSlot(page)+1;
        var fillers=Enumerable.Range(0,capacity-1).Select(i=>
            new LocalAssetGrant(page with {TemplateId=(uint)(70000+i)},1,new(0,0))).ToImmutableArray();
        var full=LocalAssetMutations.PlanChange(Owner(),Assets(),[new(stack.InstanceId,stack.Count,stack)],fillers,new());
        using(var save=await store.PrepareGameplayChangeAsync(Owner(),Assets(),Owner().Selected!,full,default))
        {save.Commit();await session.SubmitAsync(new Seed(save.ProposedAccount,save.ProposedAssets));}
        Add(47,8,jade);Add(47,101,400410000);
        var packed=await store.ReadWeiyangRowsAsync(Owner(),true,default);
        Check.Equal("FullBag",(await Send(26,batch)).Detail);
        Check.Bytes([0,4,0],frames.Single().Body);
        var retained=await store.ReadWeiyangRowsAsync(Owner(),true,default);
        Check.True(packed.Rows.Length==retained.Rows.Length&&packed.Rows.All(x=>retained.Rows.Any(x.Same)));
        Check.True(LocalItemRules.SameAssets(packed.Assets!,retained.Assets!)&&Count(soul)==104&&Count(essence)==0);
    }
}
