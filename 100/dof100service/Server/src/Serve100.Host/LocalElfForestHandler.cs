using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
using Serve100.Protocol.Native;
using static Serve100.Game.LocalElfFestival;

namespace Serve100.Host;

internal sealed class LocalElfForestHandler(IFrameHandler inner,Lazy<LocalElfScenes> scenes,LocalPartyWorld? parties):IFrameHandler
{
    public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
    {
        ushort op=packet.Opcode;
        var body=packet.Body;
        var session=context.Session;
        var run=session.Snapshot.Get<LocalDungeonState>();
        bool forest=run is {Phase:not LocalDungeonPhase.Idle,Definition:{} def}&&IsForest(def.Id);
        uint id=body.Length<4?0:BitConverter.ToUInt32(body);
        if(op is 15 or 16&&SanctuaryDungeon(id))
        {
            if(!LocalFestivalCalendar.Active(2646)||!scenes.Value.Sanctuary)
                return await Reject("圣域活动未开启或缺少配套地图。");
            if(session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is not {Town:155,Area:0 or 2} p||
                op==16&&body.Length!=25||parties!=null&&await parties.InPartyAsync(session,token)||
                !SanctuaryEligible(id,op==16?body[4]:(byte)0,p.Level,LocalFarmingDungeonRules.Fame(p),2,
                    quest=>p.Gameplay.Quests.Cleared.GetValueOrDefault(quest)!=0,quest=>p.Gameplay.Quests.Active.ContainsKey(quest)))
                return await Reject("请确认巴恩任务、名望和圣域入场区域。");
            return await inner.HandleAsync(packet,context,token);
        }
        if(!forest&&!(op is 15 or 16&&IsForest(id)))return await inner.HandleAsync(packet,context,token);
        ValueTask Send(byte kind,ushort code,byte[] bytes)=>context.SendAsync(
            PacketCodec.EncodeGame(PacketDirection.ServerToClient,kind,code,packet.Sequence,bytes),token);
        async ValueTask<RouteResult> Reject(string message)
        {
            if(op!=39)await Send(1,op,op==16?LocalDungeonPackets.EntryRejected():[0,20,0]);
            await Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine(message));
            return new("ElfForestRejected",message);
        }
        if(!scenes.Value.Forest)return await Reject("当前未安装完整精灵之森地图。");
        if(op is 15 or 16&&parties!=null&&await parties.InPartyAsync(session,token))return await Reject("精灵之森仅限单人参加。");
        LocalPotionUseRequest? use=null;
        if(op==44&&body.Length is 15 or 16&&BitConverter.ToUInt32(body,7)==Spice)use=LocalPotionPackets.Read(body);
        LocalElfForestCommand? request=op switch
        {
            15 when body.Length==4=>new(op,packet.Sequence,id),
            16 when body.Length==25&&body[4]==0&&body[7]==0&&body[20]==0=>new(op,packet.Sequence,id),
            37 when body.Length is 8 or 16=>new(op,packet.Sequence),
            45 when body.Length is 64 or 100&&body[10]==0=>new(op,packet.Sequence,X:body[0],Y:body[1]),
            39 when body.Length>=74=>new(op,packet.Sequence,Kill:new(id,BitConverter.ToUInt16(body,4),[..body])),
            44 when use!=null=>new(op,packet.Sequence,SpiceSlot:use.Slot),
            46 when body.Length>=42=>new(op,packet.Sequence),
            _=>null
        };
        if(request==null)return await Reject("精灵之森不支持该操作。");
        var gate=LocalRevivalModule.ProjectionGate(session);
        await gate.WaitAsync(token);
        try
        {
            var effect=await session.SubmitAsync(request,token);
            if(effect.Outcome is not LocalElfForestOutcome result)throw new ProtocolException("Missing elf forest result");
            if(result.Error!=null)return await Reject(result.Error);
            if(result.Status=="Selected")
            {
                await Send(1,15,[1,1,0]);
                await Send(0,27,new byte[47]);
                return new("ElfForestSelected");
            }
            var scene=result.Scene!;
            var maze=scene.Definition!;
            ushort actor=result.Account!.Selected!.Id;
            switch(result.Status)
            {
                case "Entered":
                    await LocalDungeonFlow.SendEntryAsync(new(LocalDungeonStatus.EntryStarted,result.Account,scene,true),
                        context,packet.Sequence,true,token);
                    break;
                case "Loaded":
                    await Send(1,37,[1]);
                    await Send(0,30,new byte[5]);
                    if(result.Seconds>0)
                    {
                        await Send(0,3,LocalDungeonPackets.State(actor));
                        await Send(0,1474,new PacketWriter().I32(result.Seconds).I32(0).Bytes());
                    }
                    break;
                case "Moved":
                    await Send(1,45,[1]);
                    var room=scene.Room!;
                    var monsters=scene.DeadActors.Contains(scene.ActorFirst)?Array.Empty<LocalDungeonWireMonster>()
                        :LocalDungeonFlow.WireMonsters(maze,room);
                    await Send(0,29,LocalDungeonPackets.Start(new(maze.Id,0,maze.BossX,maze.BossY,
                        room.X,room.Y,room.MapId,scene.Seed,monsters,scene.ActorFirst)));
                    break;
                case "Spice":case "Killed":case "Cleared":
                    if(NativeGameCodec.Enabled)await Send(1,39,[1,0,0,0,0,0,0,0]);
                    if(result.Status!="Spice")await Send(0,38,new PacketWriter().U16((ushort)id).U32(0).U8(255).U16(0).Bytes());
                    if(result.Status=="Cleared")
                    {
                        await Send(0,31,[0]);
                        await LocalCommerceModule.ProjectMailAlarmAsync(context,packet.Sequence,result.Account,token);
                    }
                    else if(result.Status=="Spice")await Send(0,13,LocalAssetsModule.BagPacket(result.Assets!));
                    break;
                case "Throw":
                    await Send(1,44,LocalPotionPackets.Accepted(use!));
                    await Send(0,13,LocalAssetsModule.BagPacket(result.Assets!));
                    break;
                case "Result":await Send(0,261,[1]);break;
            }
            return new RouteResult("ElfForest"+result.Status);
        }
        finally{gate.Release();}
    }
}
