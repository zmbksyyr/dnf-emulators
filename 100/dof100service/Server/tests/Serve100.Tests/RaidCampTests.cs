using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static class RaidCampTests
{
    internal static async Task EnterAndReturn()
    {
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            var catalog=LocalChannelCatalog.Read(Path.Combine(Program.Root,"Data","channel_info.etc"),publishAll:true);
            await Visit(catalog,45,50,57,8672,LocalChannelKind.Fiendwar);
            await Visit(catalog,50,45,59,8935,LocalChannelKind.Prey);
        }
        finally{NativeGameCodec.Enabled=previous;}
    }

    private static async Task Visit(LocalChannelCatalog catalog,byte id,byte other,byte town,ushort quest,LocalChannelKind kind)
    {
        var f=await QuestCinematicTests.Fixture.Create("raid-camp-"+id);
        var actor=f.Account.Selected!;
        var quests=actor.Gameplay.Quests;
        var eligible=actor with {Level=95,Gameplay=actor.Gameplay with {Quests=quests with {Cleared=quests.Cleared.Add(quest,1)}}};
        Check.True(LocalRaid.Eligible(kind,eligible));
        Check.True(!LocalRaid.Eligible(kind,actor with {Level=100}));
        Check.True(!LocalRaid.Eligible(kind,eligible with {Level=94}));
        Check.True(!LocalRaid.Eligible(kind,eligible with {Gameplay=eligible.Gameplay with
            {Quests=eligible.Gameplay.Quests with {Active=quests.Active.Add(quest,new("active",[],ImmutableHashSet<string>.Empty))}}}));
        await f.Save(eligible);
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        var templates=new LocalEntryTests.SyntheticTemplates();
        using var module=new LocalEntryModule(f.Store,catalog.ChannelScript,()=>10019,catalog,i=>10000+i);
        var routes=NativeFinishedModule.Routes(module.Routes()).Where(r=>r.Key.Transport==TransportKind.Game)
            .ToDictionary(r=>r.Key.Opcode,r=>r.Value);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        foreach(byte channel in new byte[]{other,id,19})
        {
            await using var owner=new GameSession(8,new LocalAdventureExecutor(f.Store,AdventureStoreTests.Rules,new LocalEntryExecutor(f.Store,templates)));
            var frames=new List<WirePacket>();
            var context=new RouteContext(owner,(bytes,_)=>{
                frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask){ChannelId=channel,NativePartyNotices=true,NativeChannelInformation=true};
            async Task Dispatch(ushort opcode,byte[] body)
            {
                frames.Clear();
                await routes[opcode].HandleAsync(new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,opcode,1,false,body,[]),
                    context,timeout.Token);
            }
            byte[] Body(byte cls,ushort op)=>frames.Single(p=>p.Class==cls&&p.Opcode==op).Body;
            var saved=LocalTownRules.Point(actor);
            await module.OpenedAsync(TransportKind.Game,context,timeout.Token);
            await Dispatch(1554,[]);await Dispatch(1,[]);
            Check.Equal(channel==19?(byte)1:channel,Body(1,1)[3]);
            await Dispatch(8,[255,255,2]);
            var roster=Body(0,2);
            var flags=new byte[10];flags[id==45?2:3]=1;
            Check.Bytes(flags,roster.AsSpan(roster.Length-10-68+49,10).ToArray());
            await Dispatch(4,[0,0]);
            if(channel==other)
            {
                Check.Bytes(LocalEntryPackets.Failure(0),Body(1,4));
                Check.Equal(LocalEntryPhase.CharacterList,owner.Snapshot.Get<LocalAccountSnapshot>()!.Phase);
            }
            else
            {
                var selection=Body(1,4);
                Check.Equal((byte)1,selection[0]);
                Check.Equal(channel==19?0u:town,BinaryPrimitives.ReadUInt32LittleEndian(selection.AsSpan(206)));
                await Dispatch(120,[]);
                var area=Body(0,23);
                Check.Equal(channel==19?(uint)saved.Town:town,BinaryPrimitives.ReadUInt32LittleEndian(area.AsSpan(2)));
                if(channel==id)
                {
                    Check.Bytes([0,218,1,234,0],area.AsSpan(6,5).ToArray());
                    Check.Equal((uint)town,BinaryPrimitives.ReadUInt32LittleEndian(Body(0,24)));
                }
                await Dispatch(120,[]);
                Check.Equal(LocalEntryPhase.TownReady,owner.Snapshot.Get<LocalAccountSnapshot>()!.Phase);
                if(channel==id)
                {
                    byte[] Road(byte from,byte to,ushort x,ushort y)=>new PacketWriter().U32(town).U8(to).U16(x).U16(y)
                        .U8(0).U32(town).U8(from).Raw(new byte[6]).Bytes();
                    Check.True(owner.Snapshot.Get<LocalChannelState>() is {Ready:true,Position:{Area:0,X:474,Y:234}});
                    await Dispatch(35,[188,1,80,1,5,100,0]);
                    Check.True(owner.Snapshot.Get<LocalChannelState>() is {Position:{X:444,Y:336}});
                    await Dispatch(36,id==45?Road(0,1,600,261):Road(0,1,1217,143));
                    Check.Equal((byte)1,Body(0,24)[4]);
                    await Dispatch(36,Road(1,2,500,220));
                    Check.Bytes(LocalEntryPackets.TownChangeRejected(town,2),Body(1,36));
                    Check.True(owner.Snapshot.Get<LocalChannelState>() is {Position:{Area:1}});
                    var create=await owner.SubmitAsync(new LocalRaidCommand(LocalRaidAction.Create,1,id,
                        Options:new(id==45?(byte)2:(byte)3,"test",0,0,0,7)),timeout.Token);
                    Check.True(create.Outcome is LocalRaidOutcome {Status:"Rejected"}&&owner.Snapshot.Get<LocalRaidState>() is not {Key:>0});
                    await Dispatch(36,Road(1,0,474,234));
                    Check.Equal((byte)0,Body(0,24)[4]);
                }
                Check.Equal(saved,LocalTownRules.Point(owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!));
            }
            await Dispatch(3,[1]);
            Check.Bytes(LocalEntryPackets.ExitAccepted(),Body(1,3));
            await module.ClosedAsync(TransportKind.Game,owner);
        }
    }
}
