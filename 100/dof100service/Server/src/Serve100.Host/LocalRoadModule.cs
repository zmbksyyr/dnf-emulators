using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
using Serve100.Protocol.Native;
using static Serve100.Game.LocalRoad;

namespace Serve100.Host;

public static class LocalRoadModule
{
    private static readonly ushort[] Commands=[512,513,1517,1779,1943,1944,1945,1946];
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes,
        PvfResourceProvider resources,LocalPartyWorld? parties=null)
    {
        var known=new HashSet<ushort>();
        var ready=new Lazy<bool>(()=>Available(resources));
        var trial=new Lazy<bool>(()=>TrialPrizes(resources));
        foreach(var route in routes)
        {
            if(route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1} key
                &&(key.Opcode is 15 or 16 or 37 or 39 or 40 or 41 or 42 or 43 or 44 or 45 or 46 or 69 or 70 or 71 or 72 or 117 or 132 or 1873
                    ||Commands.Contains(key.Opcode)))
            {
                known.Add(key.Opcode);
                var handler=new Handler(route.Value,ready,trial,parties);
                if(Commands.Contains(key.Opcode))BodyProbes.Register(key.Opcode,handler);
                yield return new(key,handler);
            }
            else yield return route;
        }
        foreach(ushort op in Commands.Except(known))
        {
            var handler=new Handler(null,ready,trial,parties);
            BodyProbes.Register(op,handler);
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),handler);
        }
    }
    public static bool Available(PvfResourceProvider resources)
    {
        const int budget=1024*1024;
        var maps=resources.ReadIndex("map",budget).Entries;
        var dungeons=resources.ReadIndex("dungeon",budget).Entries;
        var towns=resources.ReadIndex("town",budget).Entries;
        var quests=resources.ReadIndex("quest",budget).Entries;
        var npcs=resources.ReadIndex("npc",budget).Entries;
        if(!towns.ContainsKey(65)||!towns.ContainsKey(129)||!quests.ContainsKey(Introduction)||!quests.ContainsKey(Invitation)
            ||!new[]{400001348,400001349,400001350}.All(id=>npcs.ContainsKey(id))
            ||!maps.ContainsKey(Start)||!CombatMaps().Distinct().All(id=>maps.TryGetValue(id,out var path)
                &&path.EndsWith($"rod_{id}.map",StringComparison.OrdinalIgnoreCase))
            ||!new[]{Easy,Hard,Hero,Match,Solo,Duel}.All(id=>dungeons.ContainsKey(id)))return false;
        return Prizes(resources,[490024487,490024488,490024489,490024490,490024491,490024492]);
    }
    private static bool TrialPrizes(PvfResourceProvider resources)
    {
        if(!Prizes(resources,[490024509,490024510]))return false;
        var equipment=resources.ReadCommerceIndex("equipment").Entries;
        return new[]{400330406,401590144}.All(id=>equipment.TryGetValue(id,out var path)&&resources.Read(path,1024*1024).Length>0);
    }
    private static bool Prizes(PvfResourceProvider resources,uint[] ids)
    {
        var index=resources.ReadCommerceIndex("stackable").Entries;
        var catalog=new LocalDanjinCatalog(resources);
        foreach(uint id in ids)
        {
            if(!index.ContainsKey(id))return false;
            try
            {
                if(catalog.Get(id) is not {} item||item.ResourceExpiration<=DateTimeOffset.UtcNow.ToUnixTimeSeconds())return false;
            }
            catch(InvalidDataException){return false;}
            catch(FileNotFoundException){return false;}
        }
        return true;
    }
    public static byte[] Weekly(LocalRoadBook book)
    {
        byte[] data=new byte[96];
        void Mark(int slot,int offset)=>data[offset+4*slot]=1;
        if(book.Medal>0)Mark(book.Medal-1,72);
        if(book.ClaimedMedal>0)Mark(book.ClaimedMedal-1,24);
        for(int i=1;i<4;i++)
        {
            if((book.Achieved&(1<<i))!=0)Mark(i+2,72);
            if((book.Claimed&(1<<i))!=0)Mark(i+2,24);
        }
        return data;
    }
    public static byte[] Lifetime(LocalRoadBook book,ushort id)
    {
        byte[] data=new byte[368];
        BitConverter.TryWriteBytes(data.AsSpan(28),book.Duels);
        data[37]=book.Title?(byte)1:(byte)0;
        if(book.Presets.TryGetValue(id,out var preset))preset.CopyTo(data,38);
        return data;
    }
    public static byte[] Board(LocalRoadDraft draft)
    {
        var data=new PacketWriter().I32(0).I32(draft.Turn).I32(draft.Turn==8?5:2);
        for(int i=0;i<8;i++)data.I32(draft.Slots[i]<0?0:i+1).I32(draft.Teams[i]).Raw(new byte[12]).U32(draft.Map(i));
        return data.Bytes();
    }
    private static byte[] Rooms(IEnumerable<uint> maps,int length)
    {
        var data=new byte[12*length];
        int i=0;
        foreach(uint map in maps)BitConverter.TryWriteBytes(data.AsSpan(12*(i++)+8),map);
        return data;
    }

    private sealed class Handler(IFrameHandler? inner,Lazy<bool> ready,Lazy<bool> trial,LocalPartyWorld? parties):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>packet.Opcode switch
        {
            512 or 1517=>packet.Body.Length==12,513=>packet.Body.Length==3,1779=>packet.Body.Length==25,
            1943=>packet.Body.Length==4,1944=>packet.Body.Length==1,1945=>packet.Body.Length==66,
            1946=>packet.Body.Length==2,_=>inner is not IBodyProbe probe||probe.Accepts(packet)
        };
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var session=context.Session;
            var op=packet.Opcode;
            var body=packet.Body;
            int channel=context.ChannelId;
            uint id=body.Length>=4?BitConverter.ToUInt32(body):0;
            var scene=session.Snapshot.Get<LocalDungeonState>();
            bool active=Is(scene?.Definition?.Id??0)&&scene?.Phase!=LocalDungeonPhase.Idle;
            RouteResult? original=null;
            if(op==1873)
            {
                original=await inner!.HandleAsync(packet,context,token);
                if(!Channel(channel)||!LocalFestivalCalendar.Active(Event))return original;
            }
            else if(!active&&!(op is 15 or 16&&Is(id))&&!Commands.Contains(op)
                ||op is 512 or 513&&body is not [1,14 or 23,0,..]&&inner!=null)
                return await inner!.HandleAsync(packet,context,token);
            else if(active&&op is 40 or 41)
            {
                if(!scene!.DungeonCleared&&(op==40||scene.DeathCycle<=Lives(scene.Definition!.Id)))
                    return await inner!.HandleAsync(packet,context,token);
                return await Reject("本局无法复活。");
            }
            else if(active&&op==44)
            {
                var room=scene!.Room!;
                if(!Trial(scene.Definition!.Id)&&(room.X==0||body.Length>=6&&
                    (BitConverter.ToUInt32(body,2)==490024413||room.MapId is not (400005616 or 400005619)
                        &&BitConverter.ToUInt32(body,2) is 490024560 or 490024561)))
                    return await inner!.HandleAsync(packet,context,token);
                return await Reject("当前房间禁止使用该道具。");
            }
            if(!Channel(channel)&&op!=1946)return await Reject("请从艾伦处进入强者之路频道。");
            if(op is 15 or 16 or 512 or 1779)
            {
                if(!ready.Value)return await Reject("未安装完整的强者之路地图、NPC 和奖励。");
                if(channel==TrialChannel&&!trial.Value)return await Reject("缺少强者胆魄称号或混沌之结界光环，暂不能开启试炼。");
                if(parties!=null&&await parties.InPartyAsync(session,token))return await Reject("请单人进入活动。");
            }
            var gate=LocalRevivalModule.ProjectionGate(session);
            await gate.WaitAsync(token);
            try
            {
                if(op is 42 or 72)
                {
                    LocalDungeonSettlementExit? exit=null;
                    if(op==42)LocalEntryPackets.ReadEmptyRequest(body);
                    else
                    {
                        exit=LocalDungeonSettlementPackets.ReadExit(body,NativeGameCodec.Enabled);
                        if(exit.Action==2){await Send(1,72,[1,exit.Action,exit.Option]);return new("RoadExitPreview");}
                    }
                    var returned=await session.SubmitAsync(new LocalDungeonReturnCommand(),token);
                    if(returned.Outcome is not LocalRevivalOutcome {Result:LocalRevivalStatus.Returned} town)
                        return await Reject("当前无法回城。");
                    if(exit!=null)await Send(1,72,[1,exit.Action,exit.Option]);
                    await LocalRevivalModule.SendAsync(town,context,packet.Sequence,op,token);
                    await Send(0,2,LocalActorProjection.Mode1(context,LocalEntryModule.View(town.Account.Selected!),full:true));
                    await Send(1,42,LocalEntryPackets.Ack());
                    return new("RoadReturned");
                }
                LocalRoadCommand? command=op switch
                {
                    1873=>new(0,channel),
                    15 when body.Length==4=>new(15,channel,id),
                    16 when body.Length==25&&body[4]<=4&&body[7]==0&&body[20]==0=>new(16,channel,id),
                    37 when body.Length is 8 or 16=>new(37,channel,Sequence:packet.Sequence),
                    45 when body.Length is 64 or 100&&body[1]==0&&body[10]==0=>new(45,channel,Position:body[0]),
                    39=>Death(channel,body),
                    46 when body.Length>=42=>new(46,channel),
                    512 or 513 when Accepts(packet)&&body is [1,14 or 23,0,..]&&
                        (op==513||body.AsSpan(3,5).IndexOfAnyExcept((byte)0)<0&&BitConverter.ToUInt32(body,8)==(body[1]==14?Match:Duel))
                        =>new(op,channel,body[1]==14?Match:Duel),
                    1779 when Accepts(packet)&&BitConverter.ToInt32(body,13)==0=>new(op,channel,BitConverter.ToUInt32(body,17),BitConverter.ToInt32(body,21)),
                    1517 or 1943 or 1944 or 1945 or 1946 when Accepts(packet)=>new(op,channel,Sequence:packet.Sequence,Payload:body),
                    _=>null
                };
                if(command==null)return await Reject("该操作不适用于强者之路。");
                var effect=await session.SubmitAsync(command,token);
                if(effect.Outcome is not LocalRoadOutcome result)return original??new RouteResult("RoadIgnored");
                if(result.Status=="Rejected")return original??await Reject(result.Reason!);
                ushort actor=result.Account.Selected!.Id;
                if(result.Draft is {} draft)
                {
                    if(op==512)
                    {
                        await Send(1,512,[1,1,body[1],0,1]);
                        await Send(0,9,LocalPartyPackets.Self(actor));
                        await Send(0,1480,new byte[14]);
                        await Send(0,1920,Rooms(draft.Maps,24));
                    }
                    else await Send(1,1779,[1,0,0,0,0]);
                    if(draft.Turn==8)await Send(0,1922,Rooms(Enumerable.Range(0,8).Select(draft.Map),8));
                    await Send(0,1921,Board(draft));
                    if(draft.Turn==8)await Send(0,9,LocalPartyPackets.Remove(actor));
                }
                switch(result.Status)
                {
                    case "Selected":await Send(1,15,[1,1,0]);await Send(0,27,new byte[47]);break;
                    case "Cancelled":await Send(1,513,[1]);await Send(0,1483,[1,0,0,0,0]);await Send(0,9,LocalPartyPackets.Remove(actor));break;
                    case "Entered":
                        await LocalDungeonFlow.SendEntryAsync(new(LocalDungeonStatus.EntryStarted,result.Account,result.Scene!,true),
                            context,packet.Sequence,true,token);
                        break;
                    case "Loaded":
                        await Send(1,37,LocalEntryPackets.Ack());await Send(0,30,new byte[5]);await Send(0,3,LocalDungeonPackets.State(actor));
                        if(result.Scene!.Room!.X==0)await Notice("强者之路 · 准备 8 秒后向右进门，击败每房目标后自动前进。");
                        break;
                    case "Moved":await Send(1,45,[1]);await Move(result.Scene!);break;
                    case "Advanced":case "Cleared":case "Support":
                        if(NativeGameCodec.Enabled)await Send(1,39,[1,0,0,0,0,0,0,0]);
                        await Send(0,38,LocalDungeonDropPackets.DeathNotice((ushort)command.Kill!.ActorKey,[],actor));
                        if(result.Status=="Advanced")await Move(result.Scene!);
                        if(result.Status=="Cleared")
                        {
                            await Send(0,31,[0]);
                            uint duration=result.Scene!.ClearElapsedMilliseconds;
                            string message=result.Run!.Target>0&&duration>=result.Run.Target?"未超过对手成绩":"挑战成功";
                            await Notice($"强者之路 · {message}，用时 {duration/1000.0:F1} 秒。");
                        }
                        break;
                    case "Result":
                        await Send(0,34,LocalDungeonSettlementPackets.PlayResult(actor,result.Scene!.ClearElapsedMilliseconds,body[10]));
                        await Send(0,35,LocalDungeonSettlementPackets.ClearResultWithoutCards());await Send(0,261,[6]);break;
                    case "Saved":await Send(1,op,[1,..body]);break;
                    case "Sync":
                        byte[] ack=[1,..body];
                        if(BitConverter.ToInt32(body,4) is >=0 and <=4)ack.AsSpan(9).Clear();
                        await Send(1,1517,ack);
                        if(BitConverter.ToInt32(body,4)==7){ack[1]=1;await Send(1,1517,ack);}
                        break;
                }
                if(result.Book is {} book&&result.Status!="Saved")
                {
                    await Send(0,1479,Lifetime(book,actor));await Send(0,1747,Weekly(book));
                    if(result.Status=="Claimed")
                    {
                        await Send(1,1946,[1]);
                        foreach(var (code,payload) in LocalCommerceModule.MailboxProjection(result.Account))await Send(0,code,payload);
                    }
                }
                return original??new RouteResult("Road"+result.Status);
                async ValueTask Move(LocalDungeonState next)
                {
                    var room=next.Room!;var def=next.Definition!;
                    await Send(0,29,LocalDungeonPackets.Start(new(def.Id,def.MazeIndex,9,0,room.X,0,room.MapId,next.Seed,
                        LocalDungeonFlow.WireMonsters(def,room),FirstActor(room.X)){Difficulty=def.Difficulty}));
                    await Send(0,36,LocalEntryPackets.Fatigue(LocalEntryModule.View(result.Account.Selected!)));
                }
            }
            finally{gate.Release();}
            ValueTask Send(byte kind,ushort code,byte[] payload)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,kind,code,packet.Sequence,payload),token);
            ValueTask Notice(string reason)=>Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine(reason));
            async ValueTask<RouteResult> Reject(string reason)
            {
                if(op!=39)await Send(1,op,op==16?LocalDungeonPackets.EntryRejected():[0,20,0]);
                await Notice(reason);
                return new("RoadRejected",reason);
            }
        }
        private static LocalRoadCommand Death(int channel,byte[] body)
        {
            var report=LocalDungeonPackets.ReadDeathReport(body);
            return new(39,channel,Kill:new(report.ActorKey,report.ReportedOwnerKey,report.CompleteBody));
        }
    }
}
