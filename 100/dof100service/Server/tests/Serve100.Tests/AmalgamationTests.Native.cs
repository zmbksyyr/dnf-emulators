using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static partial class AmalgamationTests
{
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Amalgamation PVF C1738, C1740, relogin and C1739 return original equipment",Native);
    }
    private sealed record Seed(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,bool Town=false):SessionCommand,IModuleOutcome
    {
        public string Status=>"Seed";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets,LocalDungeonState.Empty,
            Town?new LocalChannelState(LocalChannelKind.Town,true,new(85,1,180,260,5))
                :new LocalChannelState(LocalChannelKind.Siroco,true,new(83,2,500,300,5))];
    }
    private sealed class Bootstrap(ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is Seed seed?ValueTask.FromResult(new CommandEffect("Seed",seed)):inner.ExecuteAsync(command,context,token);
    }
    private static async Task Native()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),
            Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var templates=new LocalPvfItemTemplates(pvf);
        var catalog=new LocalEquipmentCraftCatalog(pvf,items:templates);
        var f=await LocalGmGameTests.New("fusion",weight:1000000);
        string path=Path.Combine(Program.Work,"fusion-"+Guid.NewGuid().ToString("N"),"players.sqlite3");
        await SqliteStateStore.CreatePlayersAsync(path,f.Path,null,default);
        var store=SqliteStateStore.OpenPlayers(path,Path.GetDirectoryName(path)!);
        await store.InitializeLocalEntryAsync(default);
        GameSession Open()=>new(4,new Bootstrap(new LocalBlackCrowRemodelExecutor(store,catalog,templates,
            new LocalEquipmentCraftExecutor(store,catalog,templates,new FoundationExecutor()),()=>0)));
        const uint weapon=101011025,ring=100322713,source=100322826,residue=10316033;
        const uint wisdom=100323050,light=100323058,secondSource=100322827;
        LocalAssetGrant Grant(uint id,uint count=1,byte upgrade=0)
        {
            templates.PrepareGm(id);
            var t=templates.GetGm(id)??throw new InvalidDataException($"Missing fusion template {id}");
            var bytes=new byte[119];bytes[10]=upgrade;
            return new(t,count,new(t.Kind==LocalItemKind.Stackable?0u:998765432u,t.MaximumDurability,upgrade),[..bytes]);
        }
        async Task Login(GameSession session,bool seed)
        {
            LocalAccountSnapshot owner;
            using(var login=await store.PrepareLoginAsync(session.Id,default)){login.Commit();owner=login.Proposed;}
            using(var select=await store.PrepareSaveAsync(owner,owner with {Phase=LocalEntryPhase.TownReady,Selected=owner.Characters.Single()},false,default))
            {select.Commit();owner=select.Proposed;}
            if(seed)
            {
                var before=await store.ReadAssetsAsync(owner,default);
                var next=LocalAssetMutations.PlanChange(owner,before,[],[Grant(weapon),Grant(residue),Grant(ring),
                    Grant(source,1,7),Grant(10312876,150),Grant(10309021,30),Grant(10316031,8),
                    Grant(wisdom),Grant(secondSource),Grant(10319636,317)],new(Gold:1500000));
                using var save=await store.PrepareGameplayChangeAsync(owner,before,owner.Selected! with {Level=100},next,default);
                save.Commit();owner=save.ProposedAccount;
            }
            await session.SubmitAsync(new Seed(owner,await store.ReadAssetsAsync(owner,default)));
        }
        var routes=LocalAmalgamationModule.Routes().ToDictionary(p=>p.Key.Opcode,p=>p.Value);
        var frames=new List<WirePacket>();
        ushort seq=0;
        async Task Send(GameSession session,ushort op,byte[] body,bool accepted=true)
        {
            frames.Clear();
            var context=new RouteContext(session,(raw,_)=>{
                frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask);
            var result=await routes[op].HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,op,++seq,false,body,[]),context,default);
            Check.True(result.Outcome==(accepted?"LocalAmalgamationApplied":"LocalAmalgamationRejected"),result.Detail??"");
            Check.True(frames.Select(p=>p.Opcode).SequenceEqual(accepted?new ushort[]{13,op}:[op]));
            Check.Equal(accepted?(byte)1:(byte)0,frames[^1].Body[0]);
        }
        static LocalItemAsset Item(GameSession session,uint id)=>LocalItemRules.All(session.Snapshot.Get<LocalAssetsSnapshot>()!)
            .Single(i=>i.Template.TemplateId==id);
        static byte[] Pair(GameSession session,uint id)=>new PacketWriter().U16(Item(session,id).Slot).U32(id).Bytes();
        long Saved(uint id)
        {
            using var db=new SqliteConnection($"Data Source={path};Pooling=False");db.Open();
            using var sql=db.CreateCommand();
            sql.CommandText=$"SELECT coalesce(sum(amalgamation),0) FROM native_item_growth WHERE template={id}";
            return (long)sql.ExecuteScalar()!;
        }
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            await using(var session=Open())
            {
                await Login(session,true);
                byte[] key=Pair(session,weapon);
                byte[] fusion=[..key,..Pair(session,residue),0,0,0,0];
                await Send(session,1738,fusion);
                Check.Bytes([1,..key],frames[^1].Body);
                Check.Equal((long)residue,Saved(weapon));
                var host=Item(session,weapon);
                var view=LocalAssetsModule.ItemView(host);
                var raw=LocalAssetsPackets.ItemRow(view);
                Check.Equal(153,raw.Length);
                Check.Equal((int)4,raw[123]&4);
                Check.Equal(residue,BitConverter.ToUInt32(raw,124));
                Check.Equal((ushort)host.Attributes.FusionGrades,BitConverter.ToUInt16(raw,114));
                await Send(session,1738,fusion,false);
                await Send(session,1740,[..key[..2],0,..BitConverter.GetBytes(Item(session,10316031).Slot)]);
                Check.Bytes([1],frames[^1].Body);
                await Send(session,1738,[..Pair(session,ring),..Pair(session,source)]);
                Check.Equal((long)source,Saved(ring));
                await Send(session,1738,[..Pair(session,wisdom),..Pair(session,secondSource)]);
                var hostRing=Item(session,wisdom);
                var owner=session.Snapshot.Get<LocalAccountSnapshot>()!;
                var hero=owner.Selected! with {Town=85,Area=1,X=180,Y=260,Revision=owner.Selected!.Revision+1};
                using(var move=await store.PrepareSaveAsync(owner,owner with {Selected=hero,Characters=[hero]},false,default))
                {move.Commit();owner=move.Proposed;}
                await session.SubmitAsync(new Seed(owner,await store.ReadAssetsAsync(owner,default),true));
                var upgrade=await session.SubmitAsync(new LocalBlackCrowRemodelCommand(++seq,hostRing.Slot,wisdom,
                    LocalEquipmentCraftRules.BlackCrowLightUpgrade,0,0,light));
                var upgraded=(LocalBlackCrowRemodelOutcome)upgrade.Outcome!;
                Check.True(upgraded.Assets!=null,upgraded.Error??"Light upgrade failed");
                Check.Equal(hostRing.InstanceId,Item(session,light).InstanceId);
                Check.Equal(0L,Saved(wisdom));
                Check.Equal((long)secondSource,Saved(light));
                await store.ReleaseOwnerAsync(session.Id,default);
            }
            await using var again=Open();
            await Login(again,false);
            Check.Equal(0x010101u,Item(again,light).Attributes.ChangeAbility);
            foreach(uint id in new[]{ring,weapon,light})
            {
                var key=Pair(again,id);
                uint material=id==ring?source:id==light?secondSource:residue;
                Check.Equal(material,Item(again,id).Attributes.Amalgamation);
                await Send(again,1739,key);
                Check.Bytes([1,..key,..Pair(again,material)],frames[^1].Body);
                Check.Equal(0L,Saved(id));
                await Send(again,1739,key,false);
            }
            Check.Equal((byte)7,Item(again,source).Attributes.Reinforcement);
            Check.Equal(998765432u,Item(again,source).Attributes.QualitySeed);
            Check.Equal(0x010101u,Item(again,light).Attributes.ChangeAbility);
        }
        finally{NativeGameCodec.Enabled=previous;}
    }
}
