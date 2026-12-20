using System.Collections.Immutable;
using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static class WiseDnfLifeTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("WiseDnfLife event 2585 request kinds snapshots and persisted daily reward",Run);
        yield return("WiseDnfLife native 1873 preserves full request, empty refusal and short body boundary",NativeLengths);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("WiseDnfLife native 1873 actual PVF daily reward and repeat on players storage",ActualDaily);
    }
    private const string OpenHex="0700000000000000E1C774612A03000000030000000000000000000000000000";
    private const string DailyHex="801FF80F00000000EB5A4C400102000000000000000000000000000000000000";
    private const string LevelHex="0000D52000000000EB5A4C400101000000010000000000000000000000000000";
    private const string FinishHex="A0D89304000000001E8CD9440103000000000000000000000000000000000000";
    private const string LoadingHex="AC00000000000000D5EC45400104000000000000000000000000000000000000";
    private static WirePacket? Candidate(byte[] body)
    {
        var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1873,42,body);
        var probe=BodyProbes.For(1873);
        Check.True(probe is not null);
        return NativeGameCodec.LengthCandidates(raw).Select(frame=>PacketCodec.Decode(frame,TransportKind.Game,
            PacketDirection.ClientToServer)).FirstOrDefault(packet=>probe!.Accepts(packet));
    }
    private static Task NativeLengths()
    {
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            _=NativeFinishedModule.Routes([]).Single(r=>r.Key.Opcode==1873);
            foreach(var hex in new[]{OpenHex,DailyHex,LevelHex,FinishHex,LoadingHex})
            {
                var body=Convert.FromHexString(hex);
                Check.Bytes(body,Candidate(body)!.Body);
                Check.True(Candidate(body[..25]) is null&&Candidate(body[..31]) is null);
            }
            Check.Equal(0,Candidate([])!.Body.Length);
            return Task.CompletedTask;
        }
        finally{NativeGameCodec.Enabled=previous;}
    }
    private sealed class RollbackStore(ILocalAssetsStore actual):ILocalAssetsStore
    {
        public bool RejectPrepareNext {get;set;}
        public bool RejectNext {get;set;}
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot account,CancellationToken token)
            =>actual.ReadAssetsAsync(account,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot account,
            LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
            =>actual.PrepareAssetsAsync(account,before,next,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot account,
            LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
        {
            if(RejectPrepareNext)
            {
                RejectPrepareNext=false;
                throw new LocalEntryPersistenceException("AssetsPrepare",new IOException());
            }
            var write=await actual.PrepareGameplayChangeAsync(account,before,character,next,token);
            if(!RejectNext)return write;
            RejectNext=false;
            return new Reject(write);
        }
        private sealed class Reject(IPreparedLocalAssetsWrite write):IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount=>write.ProposedAccount;
            public LocalAssetsSnapshot ProposedAssets=>write.ProposedAssets;
            public void Commit()=>throw new LocalEntryPersistenceException("synthetic rollback",new IOException());
            public void Dispose()=>write.Dispose();
        }
    }
    private static async Task ActualDaily()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),
            Path.Combine(Program.ExternalFixtures,"Client100Profile.json"),stableSource:true);
        var templates=new LocalPvfItemTemplates(pvf);
        templates.PrepareGm(LocalWiseDnfLifeRules.DailyLoginTemplate);
        var template=templates.Get(LocalWiseDnfLifeRules.DailyLoginTemplate)!;
        Check.True(template is {AccountCommonInventory:true,PvfGiftItem:true});
        var root=Path.Combine(Program.Work,"wise-players");
        var store=SqliteStateStore.OpenPlayers(Path.Combine(root,"players.sqlite3"),root);
        await store.InitializeLocalEntryAsync(default);
        var faults=new RollbackStore(store);
        await using var session=new GameSession(8,new LocalWiseDnfLifeExecutor(faults,templates,
            new LocalEntryExecutor(store,new CharacterTemplates())));
        foreach(SessionCommand command in new SessionCommand[]{new LocalLoginCommand(),new LocalListCommand(),
            new LocalCreateCommand(0,"Explore"),new LocalSelectCommand(0),new LocalTownSyncCommand(),new LocalTownSyncCommand()})
            await session.SubmitAsync(command);
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            var handler=NativeFinishedModule.Routes([]).Single(r=>r.Key.Opcode==1873).Value;
            var frames=new List<WirePacket>();
            var context=new RouteContext(session,(raw,_)=>{
                frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
            async Task Send(string hex,params ushort[] expected)
            {
                frames.Clear();
                await handler.HandleAsync(Candidate(Convert.FromHexString(hex))!,context,default);
                Check.True(frames.Select(p=>p.Opcode).SequenceEqual(expected));
                Check.Bytes(hex.Length==0?[0,1,0,0,0,0,0,0]:[1,0,0,0,0,0,0,0],frames[0].Body);
                if(hex.Length>0)Check.Equal(376,frames[^1].Body.Length);
            }
            await Send("",1873);
            await Send(LoadingHex,1873,2035);
            await Send(OpenHex,1873,2035);
            var account=session.Snapshot.Get<LocalAccountSnapshot>()!;
            faults.RejectPrepareNext=true;
            await Send(DailyHex,1873,2035);
            Check.Equal((byte)0,frames[^1].Body[117]);
            Check.Equal((byte)0,frames[^1].Body[1]);
            Check.Equal(account,session.Snapshot.Get<LocalAccountSnapshot>()!);
            var unprepared=await store.ReadAssetsAsync(account,default);
            Check.True(!unprepared.Receipts.ContainsKey(LocalWiseDnfLifeRules.DailyKey));
            Check.True(!LocalItemRules.All(unprepared).Any(i=>i.Template.TemplateId==template.TemplateId));
            faults.RejectNext=true;
            await Send(DailyHex,1873,2035);
            Check.Equal((byte)0,frames[^1].Body[117]);
            Check.Equal((byte)0,frames[^1].Body[1]);
            Check.Equal(account,session.Snapshot.Get<LocalAccountSnapshot>()!);
            var rejected=await store.ReadAssetsAsync(account,default);
            Check.True(!rejected.Receipts.ContainsKey(LocalWiseDnfLifeRules.DailyKey));
            Check.True(!LocalItemRules.All(rejected).Any(i=>i.Template.TemplateId==template.TemplateId));
            await Send(DailyHex,1873,13,2035);
            Check.Equal((byte)45,frames[1].Body[0]);
            await Send(DailyHex,1873,2035);
            var assets=await store.ReadAssetsAsync(session.Snapshot.Get<LocalAccountSnapshot>()!,default);
            var item=LocalItemRules.All(assets).Single(r=>r.Template.TemplateId==template.TemplateId);
            Check.Equal(5u,item.Count);Check.Equal((byte)45,item.Location);
            Check.True(item.Attributes.ExpiresAt is >0&&item.Attributes.ExpiresAt==
                BinaryPrimitives.ReadInt32LittleEndian(item.Raw119.AsSpan(56,4)));
            Check.True(assets.Receipts.ContainsKey(LocalWiseDnfLifeRules.DailyKey));
            var current=session.Snapshot.Get<LocalAccountSnapshot>()!;
            var original=NativeFinishedTemplates.AfterBootstrap.Single(p=>p.Opcode==2035).Body;
            var expected=frames[^1].Body;
            uint now=BinaryPrimitives.ReadUInt32LittleEndian(expected.AsSpan(105));
            Check.Bytes(expected,LocalWiseDnfLifeModule.Bootstrap(current,assets,original,now));
            Check.Bytes(NativeEventClock.Project(2035,original,now),LocalWiseDnfLifeModule.Bootstrap(current,rejected,original,now));
            Check.Bytes(NativeEventClock.Project(2035,original,now),LocalWiseDnfLifeModule.Bootstrap(null,null,original,now));
        }
        finally{NativeGameCodec.Enabled=previous;}
    }
    private static readonly LocalItemTemplate Reward=
        new(LocalWiseDnfLifeRules.DailyLoginTemplate,LocalItemKind.Stackable,121,176,ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,new string('A',64))
        {AccountCommonInventory=true};
    private sealed class Templates : ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint template)=>template==LocalWiseDnfLifeRules.DailyLoginTemplate?Reward:null;
    }
    private sealed class CharacterTemplates : ILocalCharacterTemplates
    {
        public LocalCharacterTemplate? Get(byte job)
        {
            var stats=ImmutableDictionary.CreateBuilder<string,long>();
            foreach(string key in new[]{"strength","vitality","intelligence","spirit","fire_resistance","water_resistance","dark_resistance","light_resistance","inventory_limit","hp_regen_speed","mp_regen_speed","move_speed","attack_speed","cast_speed","hit_recovery","jump_power","weight"})stats[key]=0;
            stats["hp_max"]=200;stats["mp_max"]=90;return new(job,new(stats.ToImmutable()),new string('A',64));
        }
    }
    private static async Task Run()
    {
        var open=Convert.FromHexString(OpenHex);
        var daily=Convert.FromHexString(DailyHex);
        var level=Convert.FromHexString(LevelHex);
        var finish=Convert.FromHexString(FinishHex);
        Check.Equal(LocalWiseDnfLifeAction.Open,LocalWiseDnfLifeRules.Read(open));
        Check.Equal(LocalWiseDnfLifeAction.DailyLogin,LocalWiseDnfLifeRules.Read(daily));
        Check.Equal(LocalWiseDnfLifeAction.LevelGift,LocalWiseDnfLifeRules.Read(level));
        Check.Equal(LocalWiseDnfLifeAction.Finish,LocalWiseDnfLifeRules.Read(finish));
        Check.Equal(LocalWiseDnfLifeAction.Standard,LocalWiseDnfLifeRules.Read(Convert.FromHexString(LoadingHex)));
        Check.Equal(LocalWiseDnfLifeAction.Standard,LocalWiseDnfLifeRules.Read(new byte[31]));

        var baseline=LocalWiseDnfLifeModule.State(0,1234567);
        Check.Equal(376,baseline.Length);Check.Equal(1234567u,BitConverter.ToUInt32(baseline,105));Check.Equal((byte)1,baseline[129]);
        var opened=LocalWiseDnfLifeModule.State(LocalWiseDnfLifeRules.OpenFlag,1234567);
        Check.Equal((byte)100,opened[129]);Check.Equal((byte)100,opened[169]);Check.Equal((byte)144,opened[225]);Check.Equal((byte)8,opened[357]);
        var claimed=LocalWiseDnfLifeModule.State(LocalWiseDnfLifeRules.OpenFlag|LocalWiseDnfLifeRules.DailyFlag,1234567);
        Check.Equal((byte)10,claimed[1]);Check.Equal((byte)10,claimed[109]);Check.Equal((byte)1,claimed[117]);Check.Equal((byte)117,claimed[129]);Check.Equal((byte)161,claimed[225]);
        var all=LocalWiseDnfLifeModule.State(15,1234567);
        Check.Equal((byte)1,all[5]);Check.Equal((byte)123,all[129]);Check.Equal((byte)167,all[225]);Check.Equal((byte)1,all[362]);Check.Equal((byte)9,all[357]);

        string path=Path.Combine(Program.Work,"wise-dnf-life-"+Guid.NewGuid().ToString("N")+".sqlite");
        var store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(default);
        await using var session=new GameSession(8,new LocalWiseDnfLifeExecutor(store,new Templates(),
            new LocalEntryExecutor(store,new CharacterTemplates())));
        foreach(SessionCommand command in new SessionCommand[]{new LocalLoginCommand(),new LocalListCommand(),new LocalCreateCommand(0,"畅玩验收"),
            new LocalSelectCommand(0),new LocalTownSyncCommand(),new LocalTownSyncCommand()})await session.SubmitAsync(command);
        var openedResult=await session.SubmitAsync(new LocalWiseDnfLifeCommand(open));
        Check.Equal("Changed",openedResult.Status);
        Check.Equal(LocalWiseDnfLifeRules.OpenFlag,((LocalWiseDnfLifeOutcome)openedResult.Outcome!).Flags);
        var first=await session.SubmitAsync(new LocalWiseDnfLifeCommand(daily));
        Check.True(first.Status=="Changed","daily outcome="+first.Status+" reason="+((LocalWiseDnfLifeOutcome)first.Outcome!).Reason);
        var assets=session.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.True(assets.Receipts.ContainsKey(LocalWiseDnfLifeRules.DailyKey));
        var granted=LocalItemRules.All(assets).Single(row=>row.Template.TemplateId==LocalWiseDnfLifeRules.DailyLoginTemplate);
        Check.Equal(5u,granted.Count);Check.Equal((byte)45,granted.Location);Check.Equal((ushort)0,granted.Slot);
        var replay=await session.SubmitAsync(new LocalWiseDnfLifeCommand(daily));
        Check.Equal("Replay",replay.Status);
        var after=session.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal(assets.Receipts.Count,after.Receipts.Count);
        Check.Equal(5u,LocalItemRules.All(after).Single(row=>row.Template.TemplateId==LocalWiseDnfLifeRules.DailyLoginTemplate).Count);
        var second=await session.SubmitAsync(new LocalWiseDnfLifeCommand(level));
        Check.Equal("Changed",second.Status);Check.Equal((byte)7,((LocalWiseDnfLifeOutcome)second.Outcome!).Flags);
        var third=await session.SubmitAsync(new LocalWiseDnfLifeCommand(finish));
        Check.Equal("Changed",third.Status);Check.Equal((byte)15,((LocalWiseDnfLifeOutcome)third.Outcome!).Flags);

        var account=session.Snapshot.Get<LocalAccountSnapshot>()!;
        var persisted=await store.ReadAssetsAsync(account,default);
        Check.True(persisted.Receipts.ContainsKey(LocalWiseDnfLifeRules.OpenKey));
        Check.True(persisted.Receipts.ContainsKey(LocalWiseDnfLifeRules.DailyKey));
        Check.True(persisted.Receipts.ContainsKey(LocalWiseDnfLifeRules.LevelKey));
        Check.True(persisted.Receipts.ContainsKey(LocalWiseDnfLifeRules.FinishKey));
        Check.Equal(5u,LocalItemRules.All(persisted).Single(row=>row.Template.TemplateId==LocalWiseDnfLifeRules.DailyLoginTemplate).Count);
        Check.Equal(15,LocalWiseDnfLifeRules.Flags(persisted));
    }
}
