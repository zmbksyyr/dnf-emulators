using System.Collections.Immutable;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

/// <summary>自循环商店：重点是无论怎么重复、断线、崩溃，都只会扣一次发一次，或者一次都不发。</summary>
internal static class SelfLoopTests
{
    private const uint Material=110,Other=111,Sword=120;
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Self-loop exchange moves cost and reward exactly once and replays the same id",Exactly);
        yield return("Self-loop repeated and concurrent packets with one id grant once over the game connection",Packets);
        yield return("Self-loop rejects short locked full overflow stale closed and limited exchanges without any change",Rejected);
        yield return("Self-loop uncertain commit stays pending and is never granted again",Uncertain);
        yield return("Self-loop rollback and abandoned preparation close the id without a grant",RolledBack);
        yield return("Self-loop ledger mismatch cancels the exchange and freezes only that uid",Frozen);
        yield return("Self-loop equipment and special rewards arrive as whole pieces",Pieces);
        yield return("Self-loop identity follows the native uid and leaves the player save schema alone",Identity);
        yield return("Self-loop shelf fills the native shop window and lets only managers list and unlist in game",Shelf);
        yield return("Self-loop recycling takes exactly the shown equipment once and skips changed gear",Recycle);
        yield return("Self-loop recipes take every material once and roll the chance on the server",Recipes);
        yield return("Self-loop GM web page API validates offers and manages ledger and freezes",Web);
    }

    private static LocalItemTemplate Stack(uint id)=>new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,1,new('A',64));
    private static LocalItemTemplate? Item(uint id)=>id switch{Material or Other=>Stack(id),
        Sword=>new(Sword,LocalItemKind.Weapon,9,64,12,1,45,1,1,new('A',64)),_=>null};
    private static LocalSelfLoopLine Of(uint id,uint count)=>new(LocalSelfLoopKind.Item,id,"物品"+id,count);
    private static LocalSelfLoopLine Gold(uint count)=>new(LocalSelfLoopKind.Gold,0,"金币",count);
    private static LocalSelfLoopLine Cera(uint count)=>new(LocalSelfLoopKind.Cera,0,"点券",count);

    private sealed record Seed : SessionCommand;
    private sealed record Seeded(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets) : IModuleOutcome
    {public string Status=>"Seeded";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Rig : ICommandExecutor
    {
        public required string Path;public required SqliteStateStore Store;public required SelfLoopStore Shop;public GameSession Owner=null!;
        public LocalAccountSnapshot Account=null!;public LocalAssetsSnapshot Assets=null!;public ICommandExecutor Inner=null!;
        public long Uid;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is Seed?ValueTask.FromResult(new CommandEffect("Seed",new Seeded(Account,Assets))):Inner.ExecuteAsync(command,context,token);
        public LocalGmExecutor Executor(ILocalAssetsStore? store=null)=>new(store??Store,new LocalGameplayRulesTests.QuestCatalog(),Item,new LocalGmPolicy([]),
            new FoundationExecutor(),LocalGmSpecialTests.Product){SelfLoop=Shop};
        public LocalAssetsSnapshot Now=>Owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        public uint Count(uint id)=>(uint)LocalItemRules.All(Now).Where(row=>row.Template.TemplateId==id).Sum(row=>row.Count);
        public async Task<LocalGmOutcome> Run(LocalSelfLoopCommand command)=>(LocalGmOutcome)(await Owner.SubmitAsync(command)).Outcome!;
        public LocalSelfLoopCommand Buy(long offer,uint times=1,Guid? id=null)
            =>new(id??Guid.NewGuid(),(uint)offer,Shop.Offers().Single(row=>row.Id==offer).Version,times);
        public long Offer(LocalSelfLoopLine cost,LocalSelfLoopLine reward,LocalSelfLoopLimit limit=LocalSelfLoopLimit.None,uint count=0)
            =>Shop.SaveOffer(new(0,0,true,0,cost,reward,limit,count));
        /// <summary>从硬盘重新读，确认真正落盘的结果。</summary>
        public async Task<LocalAssetsSnapshot> Cold()
        {
            using var scope=LocalAccountContext.Use(Owner.Account);
            var account=await Store.ReadLocalEntryAsync(Owner.Id,Account.Epoch,default);return await Store.ReadAssetsAsync(account,default);
        }
    }
    private static async Task<Rig> New(string name,uint material=100,long gold=5000)
    {
        string root=System.IO.Path.Combine(Program.Work,"self-loop-"+name);Directory.CreateDirectory(root);
        string path=System.IO.Path.Combine(root,"players.sqlite3");
        var rig=new Rig{Path=path,Store=null!,Shop=new SelfLoopStore(System.IO.Path.Combine(root,"self-loop.db"),path)};
        rig.Owner=new GameSession(16,rig){Account="player01"};
        using(LocalAccountContext.Use(rig.Owner.Account))
        {
            var source=await LocalGmGameTests.New("self-loop-"+name,rig.Owner.Id);
            await SqliteStateStore.CreatePlayersAsync(path,source.Path,null,default);
            var store=SqliteStateStore.OpenPlayers(path,root);await store.InitializeLocalEntryAsync(default);
            rig=new Rig{Path=path,Store=store,Shop=rig.Shop};rig.Owner=new GameSession(16,rig){Account="player01"};
            using(var write=await store.PrepareLoginAsync(rig.Owner.Id,default)){write.Commit();rig.Account=write.Proposed;}
            using(var write=await store.PrepareSaveAsync(rig.Account,rig.Account with {Phase=LocalEntryPhase.TownReady,Selected=rig.Account.Characters.Single()},false,default))
            {write.Commit();rig.Account=write.Proposed;}
            rig.Assets=await store.ReadAssetsAsync(rig.Account,default);
            var planned=LocalAssetMutations.PlanChange(rig.Account,rig.Assets,[],material==0?[]:[new(Stack(Material),material,new(0,0))],new(Gold:gold),null,rig.Account.Selected!);
            using(var write=await store.PrepareGameplayChangeAsync(rig.Account,rig.Assets,rig.Account.Selected!,planned,default))
            {write.Commit();rig.Account=write.ProposedAccount;rig.Assets=write.ProposedAssets;}
        }
        rig.Inner=rig.Executor();rig.Uid=rig.Shop.Identity("player01",rig.Account.Selected!.Id)!.Value.Uid;
        await rig.Owner.SubmitAsync(new Seed());
        return rig;
    }

    private static async Task Exactly()
    {
        var rig=await New("exact");await using var owner=rig.Owner;
        long cera=rig.Now.Cera;var offer=rig.Offer(Of(Material,10),Cera(500));
        var command=rig.Buy(offer,3);var done=await rig.Run(command);
        Check.Equal(LocalGmStatus.Granted,done.Result);Check.Equal(70u,rig.Count(Material));Check.Equal(cera+1500,rig.Now.Cera);
        Check.Equal(LocalSelfLoopState.Done,rig.Shop.Find(command.Id)!.State);
        for(int n=0;n<3;n++)Check.Equal(LocalGmStatus.Replay,(await rig.Run(command)).Result);
        // 同一编号换成别的内容不能执行，也不能冻结玩家。
        Check.Equal(LocalGmStatus.Rejected,(await rig.Run(command with {Times=4})).Result);
        Check.Equal(0,rig.Shop.Freezes().Length);
        Check.Equal(70u,rig.Count(Material));Check.Equal(cera+1500,rig.Now.Cera);
        // 金币买物品、物品换物品、同种货币互换，账都要平。
        Check.Equal(LocalGmStatus.Granted,(await rig.Run(rig.Buy(rig.Offer(Gold(1000),Of(Other,7)),2))).Result);
        Check.Equal(3000L,rig.Now.Gold);Check.Equal(14u,rig.Count(Other));
        Check.Equal(LocalGmStatus.Granted,(await rig.Run(rig.Buy(rig.Offer(Of(Material,70),Of(Other,1))))).Result);
        Check.Equal(0u,rig.Count(Material));Check.Equal(15u,rig.Count(Other));
        Check.Equal(LocalGmStatus.Granted,(await rig.Run(rig.Buy(rig.Offer(Of(Other,5),Of(Other,2))))).Result);Check.Equal(12u,rig.Count(Other));
        var cold=await rig.Cold();Check.True(LocalItemRules.SameAssets(cold,rig.Now));Check.Equal(rig.Now.Gold,cold.Gold);Check.Equal(rig.Now.Cera,cold.Cera);
        Check.Equal(4,rig.Shop.Exchanges("",LocalSelfLoopState.Done,0,50).Total);
    }

    private static byte[] Body(LocalSelfLoopCommand c)=>new PacketWriter(32).U32(LocalSelfLoopPackets.ExchangeMagic).U32(c.Offer).U32(c.Version).U32(c.Times)
        .Bytes().Concat(c.Id.ToByteArray()).ToArray();
    private static async Task Packets()
    {
        var rig=await New("packets");await using var owner=rig.Owner;long cera=rig.Now.Cera;
        var offer=rig.Offer(Of(Material,10),Cera(500));var command=rig.Buy(offer);
        // 越过防连点直接并发提交：同一编号只能成功一次。
        var results=await Task.WhenAll(Enumerable.Range(0,12).Select(_=>rig.Run(command)));
        Check.Equal(1,results.Count(row=>row.Result==LocalGmStatus.Granted));Check.Equal(11,results.Count(row=>row.Result==LocalGmStatus.Replay));
        Check.Equal(90u,rig.Count(Material));Check.Equal(cera+500,rig.Now.Cera);
        // 不同编号并发抢最后的材料，不会扣成负数。
        results=await Task.WhenAll(Enumerable.Range(0,14).Select(_=>rig.Run(rig.Buy(offer))));
        Check.Equal(9,results.Count(row=>row.Result==LocalGmStatus.Granted));Check.Equal(0u,rig.Count(Material));Check.Equal(cera+5000,rig.Now.Cera);

        using var connection=LocalAccountContext.Use("player01"); // 真实连接收包时也是这个账号环境
        bool enabled=true;int sent=0;uint prepared=0;long swap=rig.Offer(Gold(100),Of(Other,1));command=rig.Buy(swap);
        var context=new RouteContext(owner,(_,_)=>{Interlocked.Increment(ref sent);return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var route=LocalSelfLoopModule.Routes(()=>enabled,rig.Shop,id=>prepared=id).Single().Value;
        static WirePacket Packet(byte[] body)=>new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalSelfLoopPackets.Opcode,7,false,body,body);
        Check.Equal("SelfLoopGranted",(await route.HandleAsync(Packet(Body(command)),context,default)).Outcome);Check.Equal(Other,prepared);Check.True(sent>1);
        Check.Equal("SelfLoopThrottled",(await route.HandleAsync(Packet(Body(command)),context,default)).Outcome);
        await Task.Delay(350);Check.Equal("SelfLoopReplay",(await route.HandleAsync(Packet(Body(command)),context,default)).Outcome);
        Check.Equal(1u,rig.Count(Other));Check.Equal(4900L,rig.Now.Gold);
        enabled=false;await Task.Delay(350);
        Check.Equal("SelfLoopClosed",(await route.HandleAsync(Packet(Body(rig.Buy(swap))),context,default)).Outcome);Check.Equal(4900L,rig.Now.Gold);
        // 补零、截断的包体按真实长度识别。
        var probe=BodyProbes.For(LocalSelfLoopPackets.Opcode)!;var body=Body(command);Check.True(probe.Accepts(Packet(body)));
        Check.True(!probe.Accepts(Packet(body[..31]))&&!probe.Accepts(Packet([..body,0])));
        Check.Equal(command.Id,LocalSelfLoopPackets.ReadExchange(body).Id);
    }

    private static async Task Rejected()
    {
        var rig=await New("reject");await using var owner=rig.Owner;var before=rig.Now;
        async Task No(LocalSelfLoopCommand command)
        {
            var result=await rig.Run(command);Check.Equal(LocalGmStatus.Rejected,result.Result);Check.True(!string.IsNullOrEmpty(result.Reason));
            Check.True(LocalItemRules.SameAssets(before,rig.Now));Check.Equal(before.Gold,rig.Now.Gold);Check.Equal(before.Cera,rig.Now.Cera);
            Check.True(rig.Shop.Find(command.Id) is null or {State:LocalSelfLoopState.Failed});
        }
        long good=rig.Offer(Of(Material,10),Cera(1));
        await No(rig.Buy(good,11));await No(rig.Buy(good,0));await No(rig.Buy(good,uint.MaxValue));await No(rig.Buy(good,1,Guid.Empty));
        await No(rig.Buy(rig.Offer(Gold(5001),Cera(1))));await No(rig.Buy(rig.Offer(Of(999,1),Cera(1))));
        // 乘法溢出、钱包上限、超大发货都要整单拒绝。
        await No(rig.Buy(rig.Offer(Of(Material,int.MaxValue),Cera(1)),3));
        await No(rig.Buy(rig.Offer(Gold(1),Cera(int.MaxValue))));
        await No(rig.Buy(rig.Offer(Gold(1),Gold(int.MaxValue)),9999));
        await No(rig.Buy(rig.Offer(Gold(1),Of(Other,int.MaxValue))));
        await No(rig.Buy(rig.Offer(Gold(1),Of(Sword,100))));
        await No(rig.Buy(rig.Offer(Gold(1),Of(Sword,1)),101));
        await No(rig.Buy(rig.Offer(Gold(1),Of(888,1))));
        // 改价后按旧货架兑换、下架、删除、总开关。
        var stale=rig.Buy(good);var shelf=rig.Shop.Offers().Single(row=>row.Id==good);
        rig.Shop.SaveOffer(shelf with {Reward=Cera(2)});await No(stale);
        Check.Throws<InvalidDataException>(()=>rig.Shop.SaveOffer(shelf));
        shelf=rig.Shop.Offers().Single(row=>row.Id==good);rig.Shop.SaveOffer(shelf with {OnSale=false});await No(rig.Buy(good));
        rig.Shop.SaveOffer(rig.Shop.Offers().Single(row=>row.Id==good) with {OnSale=true});
        var gone=rig.Buy(good);rig.Shop.SaveEnabled(false);await No(gone);rig.Shop.SaveEnabled(true);
        long limited=rig.Offer(Of(Material,1),Cera(1),LocalSelfLoopLimit.Daily,3);await No(rig.Buy(limited,4));
        Check.Equal(LocalGmStatus.Granted,(await rig.Run(rig.Buy(limited,2))).Result);before=rig.Now;
        await No(rig.Buy(limited,2));Check.Equal(LocalGmStatus.Granted,(await rig.Run(rig.Buy(limited))).Result);before=rig.Now;
        await No(rig.Buy(limited));
        // 编辑商品不清空已用次数。
        rig.Shop.SaveOffer(rig.Shop.Offers().Single(row=>row.Id==limited));await No(rig.Buy(limited));
        rig.Shop.DeleteOffer(good);await No(gone with {Id=Guid.NewGuid()});Check.Equal(0,rig.Shop.Freezes().Length);

        // 上锁的材料不能被扣。
        var locked=await New("locked");await using var second=locked.Owner;
        var state=locked.Now;var row=state.Items.Single();
        var plan=LocalSelfLoopRules.Plan(locked.Account,state,[Of(Material,10)],Cera(1),Item,null,DateTimeOffset.UtcNow,out _);Check.Equal(90u,plan.Items.Single().Count);
        Check.Throws<LocalSelfLoopRejectedException>(()=>LocalSelfLoopRules.Plan(locked.Account,
            state with {Items=[row with {Attributes=row.Attributes with {Locked=true}}]},[Of(Material,10)],Cera(1),Item,null,DateTimeOffset.UtcNow,out _));
        Check.Throws<LocalSelfLoopRejectedException>(()=>LocalSelfLoopRules.Plan(locked.Account,
            state with {Items=[row with {Attributes=row.Attributes with {ExpiresAt=1}}]},[Of(Material,10)],Cera(1),Item,null,DateTimeOffset.UtcNow,out _));
    }

    /// <summary>代理存档写入：可以在真正提交后报错（结果不明），也可以在提交前回滚，或者篡改要写的内容。</summary>
    public class StoreProxy : DispatchProxy
    {
        internal ILocalAssetsStore Inner=null!;internal Func<IPreparedLocalAssetsWrite,IPreparedLocalAssetsWrite> Wrap=null!;internal Func<LocalAssetsSnapshot,LocalAssetsSnapshot>? Twist;
        protected override object? Invoke(MethodInfo? method,object?[]? args)
        {
            if(method!.Name!=nameof(ILocalAssetsStore.PrepareGameplayChangeAsync)||args!.Length!=5)return method.Invoke(Inner,args);
            return Prepare(args!);
        }
        private async ValueTask<IPreparedLocalAssetsWrite> Prepare(object?[] a)
        {
            var next=(LocalAssetsSnapshot)a[3]!;
            return Wrap(await Inner.PrepareGameplayChangeAsync((LocalAccountSnapshot)a[0]!,(LocalAssetsSnapshot)a[1]!,(LocalCharacter)a[2]!,Twist?.Invoke(next)??next,(CancellationToken)a[4]!));
        }
    }
    private static ILocalAssetsStore Faulty(ILocalAssetsStore inner,Func<IPreparedLocalAssetsWrite,IPreparedLocalAssetsWrite>? wrap=null,Func<LocalAssetsSnapshot,LocalAssetsSnapshot>? twist=null)
    {
        var proxy=DispatchProxy.Create<ILocalAssetsStore,StoreProxy>();var body=(StoreProxy)(object)proxy;
        body.Inner=inner;body.Wrap=wrap??(write=>write);body.Twist=twist;return proxy;
    }
    private sealed class Write(IPreparedLocalAssetsWrite inner,Action<IPreparedLocalAssetsWrite> commit) : IPreparedLocalAssetsWrite
    {
        public LocalAccountSnapshot ProposedAccount=>inner.ProposedAccount;public LocalAssetsSnapshot ProposedAssets=>inner.ProposedAssets;
        public LocalBattlePassGameplayProgress? BattlePassProgress=>inner.BattlePassProgress;
        public void Commit()=>commit(inner);public void Dispose()=>inner.Dispose();
    }

    private static async Task Uncertain()
    {
        foreach(bool written in new[]{true,false})
        {
            var rig=await New("uncertain-"+written);await using var owner=rig.Owner;long cera=rig.Now.Cera;
            rig.Inner=rig.Executor(Faulty(rig.Store,write=>new Write(write,inner=>{if(written)inner.Commit();throw new IOException("提交结果丢失");})));
            long offer=rig.Offer(Of(Material,10),Cera(500),LocalSelfLoopLimit.Lifetime,2);var command=rig.Buy(offer);
            await Check.ThrowsAsync<IOException>(()=>rig.Run(command));
            Check.True(!owner.Snapshot.Active);Check.Equal(LocalSelfLoopState.Pending,rig.Shop.Find(command.Id)!.State);
            // 重新登录后，用同一编号再来多少次都不会补发。
            var again=new GameSession(16,rig){Account="player01"};await using var _=again;rig.Owner=again;rig.Inner=rig.Executor();
            using(LocalAccountContext.Use("player01"))
            {
                using(var login=await rig.Store.PrepareLoginAsync(again.Id,default)){login.Commit();rig.Account=login.Proposed;}
                using(var enter=await rig.Store.PrepareSaveAsync(rig.Account,rig.Account with {Phase=LocalEntryPhase.TownReady,Selected=rig.Account.Characters.Single()},false,default))
                {enter.Commit();rig.Account=enter.Proposed;}
                rig.Assets=await rig.Store.ReadAssetsAsync(rig.Account,default);
            }
            await again.SubmitAsync(new Seed());
            Check.Equal(written?90u:100u,rig.Count(Material));Check.Equal(written?cera+500:cera,rig.Now.Cera);
            for(int n=0;n<3;n++)Check.Equal(LocalGmStatus.Rejected,(await rig.Run(command)).Result);
            Check.Equal(written?90u:100u,rig.Count(Material));
            // 结果不明的也占限购；刚发生时 GM 不能标记，过后只能标记一次。
            Check.Equal(LocalGmStatus.Rejected,(await rig.Run(rig.Buy(offer,2))).Result);
            Check.True(!rig.Shop.Handle(command.Id));
            using(var db=new SqliteConnection($"Data Source={Path.Combine(Path.GetDirectoryName(rig.Path)!,"self-loop.db")};Pooling=False"))
            {db.Open();using var age=db.CreateCommand();age.CommandText="UPDATE exchanges SET created=created-600000";age.ExecuteNonQuery();}
            Check.True(rig.Shop.Handle(command.Id));Check.True(!rig.Shop.Handle(command.Id));
            Check.Equal(LocalGmStatus.Rejected,(await rig.Run(command)).Result);Check.Equal(written?90u:100u,rig.Count(Material));
        }
    }
    private static async Task RolledBack()
    {
        var rig=await New("rollback");await using var owner=rig.Owner;long cera=rig.Now.Cera;var offer=rig.Offer(Of(Material,10),Cera(500));
        rig.Inner=rig.Executor(Faulty(rig.Store,write=>new Write(write,inner=>throw new LocalEntryPersistenceException("磁盘写入失败",new IOException()))));
        var command=rig.Buy(offer);Check.Equal(LocalGmStatus.PersistenceFailure,(await rig.Run(command)).Result);
        Check.True(owner.Snapshot.Active);Check.Equal(LocalSelfLoopState.Failed,rig.Shop.Find(command.Id)!.State);
        rig.Inner=rig.Executor();Check.Equal(LocalGmStatus.Rejected,(await rig.Run(command)).Result);
        // 准备好了却在提交前断线：编号作废，什么都没变。
        var dropped=rig.Buy(offer);
        using(LocalAccountContext.Use("player01"))
        {
            var effect=await rig.Executor().ExecuteAsync(dropped,new(owner.Id,owner.Snapshot),default);
            Check.Equal(LocalSelfLoopState.Pending,rig.Shop.Find(dropped.Id)!.State);effect.Prepared!.Dispose();effect.Prepared.Dispose();
        }
        Check.Equal(LocalSelfLoopState.Failed,rig.Shop.Find(dropped.Id)!.State);
        Check.Equal(100u,rig.Count(Material));Check.Equal(cera,(await rig.Cold()).Cera);
        Check.Equal(LocalGmStatus.Granted,(await rig.Run(rig.Buy(offer))).Result);Check.Equal(90u,rig.Count(Material));
        // 商店库坏掉时不能兑换，玩家也不掉线。
        string file=Path.Combine(Path.GetDirectoryName(rig.Path)!,"self-loop.db");
        var next=rig.Buy(offer);SqliteConnection.ClearAllPools();foreach(string side in new[]{"-wal","-shm"})File.Delete(file+side);
        File.WriteAllBytes(file,Enumerable.Repeat((byte)7,4096).ToArray());
        Check.Equal(LocalGmStatus.PersistenceFailure,(await rig.Run(next)).Result);Check.True(owner.Snapshot.Active);Check.Equal(90u,rig.Count(Material));
    }
    private static async Task Frozen()
    {
        var rig=await New("freeze");await using var owner=rig.Owner;var before=rig.Now;var offer=rig.Offer(Of(Material,10),Cera(500));
        rig.Inner=rig.Executor(Faulty(rig.Store,twist:next=>next with {Cera=next.Cera+500}));
        var bad=await rig.Run(rig.Buy(offer));Check.Equal(LocalGmStatus.Rejected,bad.Result);Check.True(bad.Reason!.Contains("联系 GM"));
        Check.True(owner.Snapshot.Active);Check.True(LocalItemRules.SameAssets(before,rig.Now));Check.Equal(before.Cera,(await rig.Cold()).Cera);
        rig.Inner=rig.Executor();Check.Equal(LocalGmStatus.Rejected,(await rig.Run(rig.Buy(offer))).Result);
        var row=rig.Shop.Freezes().Single();Check.Equal(rig.Uid,row.Uid);Check.Equal("player01",row.Account);
        // 重开服务端仍然冻结，别的账号不受影响。
        var reopened=new SelfLoopStore(Path.Combine(Path.GetDirectoryName(rig.Path)!,"self-loop.db"),rig.Path);
        Check.Throws<LocalSelfLoopRejectedException>(()=>reopened.Check(rig.Uid,rig.Buy(offer)));Check.Equal(offer,reopened.Check(rig.Uid+1,rig.Buy(offer)).Id);
        Check.True(reopened.Unfreeze(rig.Uid));Check.Equal(LocalGmStatus.Granted,(await rig.Run(rig.Buy(offer))).Result);
    }
    private static async Task Pieces()
    {
        var rig=await New("pieces");await using var owner=rig.Owner;
        Check.Equal(LocalGmStatus.Granted,(await rig.Run(rig.Buy(rig.Offer(Gold(1),Of(Sword,2)),2))).Result);Check.Equal(4u,rig.Count(Sword));
        foreach(uint id in new[]{LocalGmSpecialTests.Avatar,LocalGmSpecialTests.Pet,LocalGmSpecialTests.Artifact})
        {
            var result=await rig.Run(rig.Buy(rig.Offer(Of(Material,5),Of(id,1)),2));Check.Equal(LocalGmStatus.Granted,result.Result);Check.True(result.RefreshSpecialAssets);
            Check.Equal(2,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.SpecialAssets.Items.Count(row=>row.Template.TemplateId==id));
        }
        Check.Equal(70u,rig.Count(Material));
        // 时装栏放不下时整单拒绝。
        long many=rig.Offer(Gold(1),Of(LocalGmSpecialTests.Avatar,100));Check.Equal(LocalGmStatus.Granted,(await rig.Run(rig.Buy(many))).Result);
        long gold=rig.Now.Gold;var full=await rig.Run(rig.Buy(many));Check.Equal(LocalGmStatus.Rejected,full.Result);Check.Equal(gold,rig.Now.Gold);
    }
    private static async Task Identity()
    {
        var rig=await New("identity");await using var owner=rig.Owner;
        string[] Tables()
        {
            using var db=new SqliteConnection($"Data Source={rig.Path};Mode=ReadOnly;Pooling=False");db.Open();using var read=db.CreateCommand();
            read.CommandText="SELECT name FROM sqlite_master ORDER BY name";using var rows=read.ExecuteReader();var names=new List<string>();while(rows.Read())names.Add(rows.GetString(0));return names.ToArray();
        }
        var before=Tables();Check.Equal(LocalGmStatus.Granted,(await rig.Run(rig.Buy(rig.Offer(Gold(1),Cera(1),LocalSelfLoopLimit.Lifetime,1)))).Result);
        Check.True(before.SequenceEqual(Tables()),"玩家存档不能多出商店的表");
        Check.True(rig.Shop.Identity("nobody",1) is null);
        using(var db=new SqliteConnection($"Data Source={rig.Path};Pooling=False"))
        {db.Open();using var rename=db.CreateCommand();rename.CommandText="PRAGMA foreign_keys=OFF;UPDATE s9a1_accounts SET local_key='renamed01' WHERE local_key='player01'";rename.ExecuteNonQuery();}
        // 改名后还是同一个 UID，限购和冻结跟着走。
        Check.Equal(rig.Uid,rig.Shop.Identity("renamed01",rig.Account.Selected!.Id)!.Value.Uid);
        Check.Throws<LocalSelfLoopRejectedException>(()=>rig.Shop.Check(rig.Uid,rig.Buy(rig.Shop.Offers().Single().Id)));
    }
    private static async Task Shelf()
    {
        var rig=await New("shelf");await using var owner=rig.Owner;using var connection=LocalAccountContext.Use("player01");
        long first=rig.Offer(Of(Material,10),Cera(500));rig.Offer(Gold(100),Of(Other,2),LocalSelfLoopLimit.Daily,3);rig.Offer(Cera(50),Of(Other,1));
        var bodies=new List<byte[]>();bool enabled=true;List<string> tags=[],jobs=[];
        var context=new RouteContext(owner,(frame,_)=>{bodies.Add(PacketCodec.Decode(frame.ToArray(),TransportKind.Game,PacketDirection.ServerToClient).Body);return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var route=LocalSelfLoopModule.Routes(()=>enabled,rig.Shop,_=>{},new LocalGmPolicy([]),id=>id==Material?"测试材料":null).Single().Value;
        static byte[] Words(params uint[] values)=>values.SelectMany(BitConverter.GetBytes).ToArray();
        async Task<string> Send(params uint[] values)
        {
            bodies.Clear();byte[] body=Words(values);var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,LocalSelfLoopPackets.Opcode,7,false,body,body);
            Check.True(BodyProbes.For(LocalSelfLoopPackets.Opcode)!.Accepts(packet));return (await route.HandleAsync(packet,context,default)).Outcome;
        }
        // 按插件的读法拆开货架。
        (string Title,LocalSelfLoopRow[] Rows) Read()
        {
            byte[] body=bodies.Single(row=>row[0]==LocalSelfLoopPackets.ShelfMode);int at=9;
            Check.Equal(LocalSelfLoopPackets.ShelfMagic,BitConverter.ToUInt32(body,1));Check.Equal(body.Length-9,BitConverter.ToInt32(body,5));
            uint U32(){at+=4;return BitConverter.ToUInt32(body,at-4);}
            string Text(){int n=body[at++];at+=n*2;return Encoding.Unicode.GetString(body,at-n*2,n*2);}
            string title=Text();int count=BitConverter.ToUInt16(body,at);at+=2;var rows=new LocalSelfLoopRow[count];
            for(int i=0;i<count;i++){bool manage=body[at++]==1;uint key=U32(),version=U32(),item=U32(),gold=U32(),material=U32(),need=U32();rows[i]=new(manage,key,version,item,Text(),gold,material,need);}
            foreach(var names in new[]{tags,jobs}){names.Clear();for(int n=body[at++];n>0;n--)names.Add(Text());}
            for(int i=0;i<count;i++){rows[i]=rows[i] with {Tag=body[at],Jobs=BitConverter.ToUInt16(body,at+1)};at+=3;}
            Check.Equal(body.Length,at);return (title,rows);
        }
        const uint open=LocalSelfLoopPackets.OpenMagic,pick=LocalSelfLoopPackets.PickMagic;
        Check.Equal("SelfLoopShelf",await Send(open,0));var (title,rows)=Read();
        Check.Equal("自循环商店",title);Check.Equal(3,rows.Length);Check.True(rows.All(row=>!row.Manage));
        Check.True(rows[0].Material==Material&&rows[0].MaterialCount==10&&rows[0].Key==(uint)first);Check.True(rows[1].Gold==100&&rows[1].Item==Other&&rows[1].Name.Contains("每天限 3 次"));
        Check.True(rows[2].Name.Contains("点券 ×50"));
        // 标签跟着 GM 的顺序走，换标签不让玩家手里的货架作废；有分职业的商品才列职业。
        Check.Equal(0,tags.Count+jobs.Count);Check.True(rows.All(row=>row is {Tag:0,Jobs:ushort.MaxValue}));
        long weapon=rig.Shop.SaveTag(0,"武器"),other=rig.Shop.SaveTag(0," 材料 ");uint held=rows[0].Version;
        rig.Shop.MoveOffer(first,weapon);rig.Shop.SaveTagOrder([other,weapon]);
        rig.Shop.SaveOffer(rig.Shop.Offers()[1] with {Jobs=1<<3,Tag=other});
        await Send(open,0);rows=Read().Rows;Check.True(tags.SequenceEqual(["材料","武器"]));Check.Equal(16,jobs.Count);Check.Equal("魔法师（女）",jobs[3]);
        Check.True(rows[0].Tag==2&&rows[0].Version==held&&rows[0].Jobs==ushort.MaxValue&&rows[1].Tag==1&&rows[1].Jobs==1<<3&&rows[2].Tag==0);
        foreach(string bad in new[]{"","  ","五个字的名","武器","商店"})Check.Throws<InvalidDataException>(()=>rig.Shop.SaveTag(0,bad));
        Check.Throws<InvalidDataException>(()=>rig.Shop.MoveOffer(first,99));Check.Throws<InvalidDataException>(()=>rig.Shop.SaveTag(99,"别的"));
        rig.Shop.SaveTag(weapon,"装备");long full=rig.Shop.SaveTag(0,"十个字里");rig.Shop.SaveTag(0,"又四个字");Check.Throws<InvalidDataException>(()=>rig.Shop.SaveTag(0,"多出来"));
        rig.Shop.DeleteTag(full);rig.Shop.DeleteTag(weapon);Check.Equal(0L,rig.Shop.Offers()[0].Tag);Check.Equal(3,rig.Shop.Offers().Length);
        // 普通玩家自己拼管理包也没用。
        foreach(uint key in new[]{(uint)first,0xFFFFFFF0,0xFFFFFFF2})Check.Equal("SelfLoopShelfRejected",await Send(pick,key,1,1));
        Check.Equal(3,rig.Shop.Offers().Count(row=>row.OnSale));

        rig.Shop.AddManager("player01");Check.True(rig.Shop.IsManager(rig.Uid));Check.Throws<InvalidDataException>(()=>rig.Shop.AddManager("nobody"));
        await Send(open,0);rows=Read().Rows;Check.True(rows[0].Manage&&rows.Length==4);
        async Task<LocalSelfLoopRow[]> Pick(Func<LocalSelfLoopRow,bool> which,uint times=1)
        {var row=rows.Single(which);Check.Equal("SelfLoopManaged",await Send(pick,row.Key,row.Version,times));return rows=Read().Rows;}
        await Pick(row=>row.Manage);Check.Equal(5,rows.Length);
        // 点一下下架，旧页面上连点第二下不会又上架。
        var stale=rows.Single(row=>row.Key==(uint)first);await Pick(row=>row.Key==(uint)first);
        Check.True(!rig.Shop.Offers().Single(row=>row.Id==first).OnSale);await Send(pick,stale.Key,stale.Version,1);rows=Read().Rows;
        Check.True(!rig.Shop.Offers().Single(row=>row.Id==first).OnSale);Check.True(rows.Single(row=>row.Key==(uint)first).Name.StartsWith("[已下架]"));
        // 上架一样的商品：只恢复原来那件。
        async Task Sell(uint cera,uint material)
        {await Pick(row=>row.Name=="【上架新商品】");await Pick(row=>row.Name.StartsWith("点券"),cera);await Pick(row=>row.Key==Material,material);}
        await Sell(5,10);Check.True(rig.Shop.Offers().Length==3&&rig.Shop.Offers().Single(row=>row.Id==first).OnSale);
        await Sell(7,20);var added=rig.Shop.Offers().Single(row=>row.Cost is {Item:Material,Count:20});
        Check.True(added is {OnSale:true,Reward:{Kind:LocalSelfLoopKind.Cera,Count:700},Cost.Name:"测试材料"});
        // 数量为 0 或太大不会上架。
        await Pick(row=>row.Name=="【上架新商品】");int before=rig.Shop.Offers().Length;
        foreach(uint times in new uint[]{0,uint.MaxValue})await Pick(row=>row.Name.StartsWith("金币"),times);
        Check.Equal(before,rig.Shop.Offers().Length);Check.True(rows.Any(row=>row.Name=="返回，不上架"));
        // 游戏里上架的商品能照常兑换。
        await Send(open,0);rows=Read().Rows;long cera=rig.Now.Cera;var buy=rows.Single(row=>row.Key==(uint)added.Id);
        Check.Equal(LocalGmStatus.Granted,(await rig.Run(new(Guid.NewGuid(),buy.Key,buy.Version,1))).Result);Check.Equal(cera+700,rig.Now.Cera);Check.Equal(80u,rig.Count(Material));

        rig.Shop.RemoveManager(rig.Uid);Check.Equal("SelfLoopShelfRejected",await Send(pick,0xFFFFFFF0,1,1));
        rig.Shop.SaveEnabled(false);Check.Equal("SelfLoopShelfRejected",await Send(open,0));enabled=false;Check.Equal("SelfLoopClosed",await Send(open,0));
        if(Environment.GetEnvironmentVariable("SELF_LOOP_SHELF_DUMP") is {} dump)
            File.WriteAllBytes(dump,LocalSelfLoopPackets.Shelf("自循环商店",[new(true,0xFFFFFFF0,3,1199,"【管理】上架和下架"),new(false,7,2,10158124,"",100,10313459,5)]));
    }

    private static async Task Recycle()
    {
        var rig=await New("recycle");await using var owner=rig.Owner;using var connection=LocalAccountContext.Use("player01");
        LocalSelfLoopLine Gear(uint key)=>new(LocalSelfLoopKind.Gear,key,key==2?"稀有装备":"指定装备",1);
        Check.Equal(LocalGmStatus.Granted,(await rig.Run(rig.Buy(rig.Offer(Gold(1),Of(Sword,1)),5))).Result);Check.Equal(5u,rig.Count(Sword));
        var bodies=new List<byte[]>();
        var context=new RouteContext(owner,(frame,_)=>{bodies.Add(PacketCodec.Decode(frame.ToArray(),TransportKind.Game,PacketDirection.ServerToClient).Body);return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var route=LocalSelfLoopModule.Routes(null,rig.Shop,_=>{},new LocalGmPolicy([]),_=>"测试剑",id=>id==Sword?2:null).Single().Value;
        async Task<string> Send(byte[] body)
        {bodies.Clear();return (await route.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalSelfLoopPackets.Opcode,7,false,body,body),context,default)).Outcome;}
        Task<string> Open()=>Send(new PacketWriter(8).U32(LocalSelfLoopPackets.OpenMagic).U32(1).Bytes());
        // 每格：管理、编号、版本、图标、金币、材料、材料数量、名字。
        (uint Key,uint Version,string Name)[] Cells()
        {
            byte[] body=bodies.Single(row=>row[0]==LocalSelfLoopPackets.ShelfMode);int at=9;at+=1+body[at]*2;int count=BitConverter.ToUInt16(body,at);at+=2;
            var cells=new (uint,uint,string)[count];
            for(int i=0;i<count;i++){int n=body[at+25];cells[i]=(BitConverter.ToUInt32(body,at+1),BitConverter.ToUInt32(body,at+5),Encoding.Unicode.GetString(body,at+26,n*2));at+=26+n*2;}
            return cells;
        }
        async Task<string> Take((uint Key,uint Version,string Name) cell)
        {await Task.Delay(350);return await Send(Body(new(Guid.NewGuid(),cell.Key,cell.Version,1)));}
        Check.Equal("SelfLoopShelf",await Open());Check.Equal(0,Cells().Length);
        long rule=rig.Offer(Gear(2),Of(Other,3));
        await Send(new PacketWriter(8).U32(LocalSelfLoopPackets.OpenMagic).U32(0).Bytes());Check.True(!Cells().Any(row=>row.Name.Contains("稀有装备")),"回收规则不能混进商店");
        await Open();var cells=Cells();Check.Equal(6,cells.Length);Check.True(cells[0].Name.StartsWith("【全部 5 件】"));
        // 单件：只少一件，页面跟着刷新；旧页面再点无效。
        Check.Equal("SelfLoopGranted",await Take(cells[1]));Check.Equal(4u,rig.Count(Sword));Check.Equal(3u,rig.Count(Other));
        var stale=cells[2];cells=Cells();Check.Equal(5,cells.Length);Check.Equal("SelfLoopStale",await Take(stale));Check.Equal(4u,rig.Count(Sword));
        // 绕过回收窗口、改过规则、动过的装备都不收。
        Check.Equal(LocalGmStatus.Rejected,(await rig.Run(rig.Buy(rule))).Result);
        rig.Shop.SaveOffer(rig.Shop.Offers().Single(row=>row.Id==rule) with {Reward=Cera(100)});
        Check.Equal("SelfLoopRejected",await Take(cells[0]));Check.Equal(4u,rig.Count(Sword));cells=Cells();Check.True(cells[0].Name.Contains("点券 ×400"));
        var gear=LocalItemRules.All(rig.Now).Where(row=>row.Template.TemplateId==Sword).ToImmutableArray();
        foreach(var bad in new[]{gear[0] with {Slot=60},gear[0] with {InstanceId=Guid.NewGuid()},gear[0] with {Attributes=gear[0].Attributes with {Locked=true}}})
            Check.Equal(LocalGmStatus.Rejected,(await rig.Run(rig.Buy(rule) with {Gear=[bad]})).Result);
        Check.Equal(LocalGmStatus.Rejected,(await rig.Run(rig.Buy(rule,2) with {Gear=[gear[0]]})).Result);Check.Equal(4u,rig.Count(Sword));
        await Check.ThrowsAsync<Exception>(async()=>{var twice=await rig.Run(rig.Buy(rule,2) with {Gear=[gear[0],gear[0]]});if(twice.Result!=LocalGmStatus.Granted)throw new InvalidDataException();});
        Check.Equal(4u,rig.Count(Sword));
        // 全部回收一次到账，流水只记一笔；存盘结果一致，没有误冻结。
        long cera=rig.Now.Cera;Check.Equal("SelfLoopGranted",await Take(cells[0]));Check.Equal(0u,rig.Count(Sword));Check.Equal(cera+400,rig.Now.Cera);
        Check.Equal(0,Cells().Length);Check.True(LocalItemRules.SameAssets(await rig.Cold(),rig.Now));Check.Equal(0,rig.Shop.Freezes().Length);
        Check.Equal(4u,rig.Shop.Exchanges("稀有装备",LocalSelfLoopState.Done,0,10).Items[0].Cost.Count);
        // 指定装备优先于品质。
        rig.Offer(Gear(Sword),Gold(7));Check.Equal(LocalGmStatus.Granted,(await rig.Run(rig.Buy(rig.Offer(Gold(1),Of(Sword,1))))).Result);
        await Open();Check.True(Cells().Single().Name.StartsWith("金币 ×7"));
    }

    private static async Task Recipes()
    {
        var rig=await New("recipes");await using var owner=rig.Owner;using var connection=LocalAccountContext.Use("player01");
        long Recipe(uint chance,LocalSelfLoopLine reward,params LocalSelfLoopLine[] costs)
            =>rig.Shop.SaveOffer(new(0,0,true,0,costs[0],reward,LocalSelfLoopLimit.None,0){Recipe=true,Extra=[..costs[1..]],Chance=chance});
        LocalSelfLoopLine Blade(uint count)=>new(LocalSelfLoopKind.Gear,Sword,"测试剑",count);
        Check.Equal(LocalGmStatus.Granted,(await rig.Run(rig.Buy(rig.Offer(Gold(1),Of(Sword,1)),5))).Result);
        // 必成的配方：几种材料一起扣，一种不够就整单不动。
        long gold=rig.Now.Gold,cera=rig.Now.Cera,sure=Recipe(10000,Cera(10),Of(Material,10),Gold(100));
        Check.Equal(LocalGmStatus.Granted,(await rig.Run(rig.Buy(sure,2))).Result);
        Check.Equal(80u,rig.Count(Material));Check.Equal(gold-200,rig.Now.Gold);Check.Equal(cera+20,rig.Now.Cera);
        var before=rig.Now;Check.Equal(LocalGmStatus.Rejected,(await rig.Run(rig.Buy(Recipe(10000,Cera(10),Gold(1),Of(Material,81))))).Result);
        Check.True(LocalItemRules.SameAssets(before,rig.Now));Check.Equal(before.Gold,rig.Now.Gold);
        // 概率由服务端掷：没成功也收材料，流水记的是真正发出去的数量。
        Check.Equal(0u,LocalSelfLoopRules.Roll(0,500));Check.Equal(500u,LocalSelfLoopRules.Roll(10000,500));Check.True(LocalSelfLoopRules.Roll(5000,9999) is >4500 and <5500);
        gold=rig.Now.Gold;cera=rig.Now.Cera;var command=rig.Buy(Recipe(5000,Cera(3),Gold(1),Of(Material,1)),40);var rolled=await rig.Run(command);
        Check.Equal(LocalGmStatus.Granted,rolled.Result);Check.Equal(40u,rig.Count(Material));Check.Equal(gold-40,rig.Now.Gold);
        var log=rig.Shop.Find(command.Id)!;Check.Equal(cera+log.Reward.Count,rig.Now.Cera);Check.True(log.Reward.Count%3==0&&log.Reward.Count<=120);Check.Equal(Of(Material,40),log.Extra.Single());
        Check.Equal(LocalGmStatus.Replay,(await rig.Run(command)).Result);Check.Equal(40u,rig.Count(Material));Check.Equal(1,rig.Shop.Exchanges("物品110",null,0,50).Items.Count(row=>row.Id==command.Id));
        cera=rig.Now.Cera;var lost=await rig.Run(rig.Buy(Recipe(1,Cera(5),Of(Material,1))));Check.Equal(39u,rig.Count(Material));Check.True(rig.Now.Cera>cera||lost.Reason!.StartsWith("没有成功"));
        // 奖励放不下时先拒绝，不会趁机收走材料。
        long full=Recipe(1,Of(Sword,100),Of(Material,1));for(int n=0;n<5;n++)Check.Equal(LocalGmStatus.Rejected,(await rig.Run(rig.Buy(full))).Result);Check.Equal(39u,rig.Count(Material));
        // 装备加材料：背包里 5 把剑凑两份，窗口给出两份和一格全部；绕过窗口不收。
        foreach(var row in rig.Shop.Offers())rig.Shop.DeleteOffer(row.Id);
        long mixed=Recipe(10000,Of(Other,1),Blade(2),Of(Material,3),Gold(7));Recipe(2550,Cera(9),Cera(1));Recipe(10000,Cera(9),Blade(50));
        var desk=new LocalSelfLoopDesk(rig.Shop,_=>"测试剑",_=>null);var shelf=desk.Recycle(rig.Now).Shelf;string text=Encoding.Unicode.GetString(shelf)+Encoding.Unicode.GetString(shelf,1,shelf.Length-1);
        Check.True(text.Contains("【全部 2 份】")&&text.Contains("25.5%")&&text.Contains("测试剑 ×50"));
        var cell=desk.Recycled(LocalSelfLoopDesk.RecycleKey,1)!.Value;Check.Equal(2u,cell.Sets);Check.Equal(4,cell.Gear.Length);Check.Equal(0,desk.Recycled(LocalSelfLoopDesk.RecycleKey+4,1)!.Value.Gear.Length);
        Check.Equal(LocalGmStatus.Rejected,(await rig.Run(rig.Buy(mixed))).Result);gold=rig.Now.Gold;
        Check.Equal(LocalGmStatus.Granted,(await rig.Run(rig.Buy(mixed,2) with {Gear=cell.Gear})).Result);
        Check.Equal(1u,rig.Count(Sword));Check.Equal(33u,rig.Count(Material));Check.Equal(2u,rig.Count(Other));Check.Equal(gold-14,rig.Now.Gold);
        Check.Equal(0,rig.Shop.Freezes().Length);Check.True(LocalItemRules.SameAssets(await rig.Cold(),rig.Now));
        // 早先的库没有配方这几列：升级后回收规则变成单材料配方，商店商品不变。
        string old=Path.Combine(Path.GetDirectoryName(rig.Path)!,"old.db");var first=new SelfLoopStore(old,rig.Path);
        first.SaveOffer(new(0,0,true,0,Blade(1),Cera(1),LocalSelfLoopLimit.None,0));first.SaveOffer(new(0,0,true,1,Gold(1),Cera(1),LocalSelfLoopLimit.None,0));
        using(var db=new SqliteConnection($"Data Source={old};Pooling=False"))
        {db.Open();using var drop=db.CreateCommand();drop.CommandText="ALTER TABLE offers DROP COLUMN recipe;ALTER TABLE offers DROP COLUMN extra;ALTER TABLE offers DROP COLUMN chance;ALTER TABLE exchanges DROP COLUMN extra";drop.ExecuteNonQuery();}
        var moved=new SelfLoopStore(old,rig.Path).Offers();Check.True(moved[0] is {Recipe:true,Chance:10000,Extra.IsEmpty:true}&&!moved[1].Recipe);
    }

    private static async Task Web()
    {
        var rig=await New("web");await using var owner=rig.Owner;
        string root=Path.Combine(Program.Work,"self-loop-web-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root,"GmWeb"));Directory.CreateDirectory(Path.Combine(root,"runtime"));
        string pvf=ResourceCacheTests.Write("self-loop-web",
            ("list/equipment.lst",Encoding.ASCII.GetBytes("120 `equipment/sword.equ`"),0),("list/stackable.lst",Encoding.ASCII.GetBytes("110 `stackable/material.stk`"),0),
            ("equipment/sword.equ",Encoding.ASCII.GetBytes("[equipment type]\n`[weapon]`\n[usable job]\n`[all]`\n[minimum level]\n1\n[durability]\n45\n[weight]\n0\n"),0),
            ("stackable/material.stk",Encoding.ASCII.GetBytes("[stackable type]\n`[material]` 0\n[stack limit]\n20\n[weight]\n0\n"),0));
        using var resources=new PvfResourceProvider(pvf);
        using var operators=new LocalGmOperatorService(root,new(["local"]),NullLogger<LocalGmOperatorService>.Instance);
        var web=new GmWebService(root,pvf,null,rig.Path,operators,new LocalPvfItemTemplates(resources),new LocalGameplayRulesTests.QuestCatalog(),
            new CashAccountCargoTests.Catalog(),NullLogger<GmWebService>.Instance){SelfLoop=rig.Shop};
        string? url=Environment.GetEnvironmentVariable("SERVE100_GM_WEB_URL");using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            Environment.SetEnvironmentVariable("SERVE100_GM_WEB_URL","http://127.0.0.1:0");await web.StartAsync(timeout.Token);
            var uri=new Uri(JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(root,"runtime","gm-web.json"))).GetProperty("url").GetString()!);
            using var http=new HttpClient(new HttpClientHandler{UseProxy=false}){BaseAddress=new Uri(uri,"/api/")};
            http.DefaultRequestHeaders.Add("Origin",uri.GetLeftPart(UriPartial.Authority));http.DefaultRequestHeaders.Add("X-GM-Request","1");
            async Task<JsonElement> Post(string path,object body,HttpStatusCode expected=HttpStatusCode.OK)
            {
                using var response=await http.PostAsJsonAsync(path,body,timeout.Token);string text=await response.Content.ReadAsStringAsync();
                Check.True(response.StatusCode==expected,$"{path}: {response.StatusCode} {text}");return JsonSerializer.Deserialize<JsonElement>(text);
            }
            object Offer(object cost,object reward,long id=0,long version=0,int limit=0)=>new {id,version,onSale=true,sort=0,costs=new[]{cost},reward,limit,limitCount=1};
            object Recipe(object reward,int chance,params object[] costs)=>new {id=0,version=0,onSale=true,sort=0,recipe=true,costs,reward,chance,limit=0};
            var material=new {kind=0,id=110,count=10};var cera=new {kind=2,count=500};
            long id=(await Post("self-loop",Offer(material,cera,limit:1))).GetProperty("id").GetInt64();
            await Post("self-loop",Offer(new {kind=1,count=100},new {kind=0,id=120,count=1}));
            foreach(var bad in new[]{Offer(new {kind=0,id=120,count=1},cera),Offer(material,new {kind=0,id=999,count=1}),Offer(material,new {kind=2,count=0}),
                Offer(material,new {kind=2,count=4294967296}),Offer(material,new {kind=7,count=1}),Offer(material,new {kind=0,id=120,count=101}),Offer(material,cera,id,9)})
                await Post("self-loop",bad,HttpStatusCode.BadRequest);
            // 回收规则：八种品质或指定装备，同一类只能有一条。
            await Post("self-loop",Recipe(cera,10000,new {kind=3,id=4,count=1}));await Post("self-loop",Recipe(material,10000,new {kind=0,id=120,count=1}));
            await Post("self-loop",Recipe(cera,50,material,new {kind=0,id=120,count=2},new {kind=1,count=5}));
            foreach(var bad in new[]{Recipe(cera,10000,new {kind=3,id=4,count=1}),Recipe(cera,10000,new {kind=0,id=120,count=1}),Recipe(cera,10000,new {kind=3,id=5,count=2}),Recipe(cera,0,material),
                Recipe(cera,10001,material),Recipe(cera,10000),Recipe(cera,10000,material,material),Recipe(cera,10000,new {kind=3,id=5,count=1},new {kind=0,id=120,count=1}),
                Recipe(cera,10000,Enumerable.Range(1,7).Select(n=>(object)new {kind=0,id=110,count=n}).ToArray()),Offer(new {kind=3,id=4,count=1},cera),Offer(cera,new {kind=3,id=4,count=1})})
                await Post("self-loop",bad,HttpStatusCode.BadRequest);
            var gear=rig.Shop.Offers().Where(row=>row.Recipe).ToArray();Check.Equal("史诗装备",gear[0].Cost.Name);
            Check.True(gear[2] is {Chance:50,Extra:[{Kind:LocalSelfLoopKind.Gear,Item:120,Count:2},{Kind:LocalSelfLoopKind.Gold}]});
            var keep=rig.Buy(id);await Post("self-loop/order",new {ids=rig.Shop.Offers().Reverse().Select(row=>row.Id)});
            Check.Equal(id,rig.Shop.Offers()[^1].Id);Check.Equal(keep.Version,rig.Shop.Offers()[^1].Version);
            foreach(var row in gear)await Post($"self-loop/{row.Id}/delete",new {});
            var command=rig.Buy(id);Check.Equal(LocalGmStatus.Granted,(await rig.Run(command)).Result);
            var ledger=await http.GetFromJsonAsync<JsonElement>($"self-loop/exchanges?q={rig.Uid}&state=1&limit=10");
            Check.Equal(1,ledger.GetProperty("total").GetInt32());Check.Equal(command.Id.ToString("N"),ledger.GetProperty("items")[0].GetProperty("id").GetString()!);
            await Post($"self-loop/exchanges/{command.Id:N}/handle",new {},HttpStatusCode.BadRequest);
            rig.Shop.Freeze(rig.Uid,command.Id,"测试");
            var shelf=await http.GetFromJsonAsync<JsonElement>("self-loop");Check.Equal(2,shelf.GetProperty("offers").GetArrayLength());
            // 商品带上能用的职业；标签增删改和归类。
            var sword=shelf.GetProperty("offers").EnumerateArray().Single(row=>row.GetProperty("reward").GetProperty("id").GetInt64()==120);Check.Equal((int)ushort.MaxValue,sword.GetProperty("jobs").GetInt32());
            long tag=(await Post("self-loop/tags",new {id=0,name="武器"})).GetProperty("id").GetInt64();await Post("self-loop/tags",new {id=0,name="武器"},HttpStatusCode.BadRequest);
            await Post($"self-loop/{id}/tag",new {tag});Check.Equal(tag,rig.Shop.Offers().Single(row=>row.Id==id).Tag);await Post("self-loop/tags/order",new {ids=new[]{tag}});
            Check.Equal("武器",(await http.GetFromJsonAsync<JsonElement>("self-loop")).GetProperty("tags")[0].GetProperty("name").GetString()!);
            await Post($"self-loop/tags/{tag}/delete",new {});Check.Equal(0L,rig.Shop.Offers().Single(row=>row.Id==id).Tag);
            Check.Equal(rig.Uid,shelf.GetProperty("freezes")[0].GetProperty("uid").GetInt64());
            await Post($"self-loop/freezes/{rig.Uid}/delete",new {});await Post($"self-loop/freezes/{rig.Uid}/delete",new {},HttpStatusCode.BadRequest);
            await Post("self-loop/managers",new {account="nobody"},HttpStatusCode.BadRequest);await Post("self-loop/managers",new {account=" player01 "});
            shelf=await http.GetFromJsonAsync<JsonElement>("self-loop");Check.Equal(rig.Uid,shelf.GetProperty("managers")[0].GetProperty("uid").GetInt64());
            await Post($"self-loop/managers/{rig.Uid}/delete",new {});Check.Equal(0,rig.Shop.Managers().Length);
            await Post("self-loop/enabled",new {enabled=false});Check.True(!rig.Shop.Enabled());
            await Post($"self-loop/{id}/delete",new {});Check.Equal(1,rig.Shop.Offers().Length);
        }
        finally{Environment.SetEnvironmentVariable("SERVE100_GM_WEB_URL",url);await web.StopAsync(default);}
    }
}
