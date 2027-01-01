using System.Buffers.Binary;
using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static partial class PartyWorldTests
{
    private sealed class TownCompanionOwner:ICommandExecutor
    {
        public QuestCinematicTests.Fixture Source=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand
                ?ValueTask.FromResult(new CommandEffect("Boot",new Scene([Source.Account,Source.Assets,new LocalChannelState(LocalChannelKind.Town)])))
                :new LocalCompanionSettingsExecutor(Source.Store,new FoundationExecutor()).ExecuteAsync(command,context,token);
    }

    internal static async Task CompanionTown(bool mapped)
    {
        bool native=NativeGameCodec.Enabled;
        string file=Path.Combine(Program.Work,$"companion-town-{Guid.NewGuid():N}.json");
        try
        {
            if(mapped)
                File.WriteAllText(file,"""{"76126":{"Alias":460000808,"First":0}}""");
            LocalCompanionTeam.Configure(file);
            Check.Equal(mapped,LocalCompanionTeam.Available);
            NativeGameCodec.Enabled=true;
            await using var world=new LocalPartyWorld(Options(),Server(),NullLogger.Instance);
            var executor=new TownCompanionOwner();
            var a=new Peer(1,"Hero",38,2,executor:executor);
            var b=new Peer(2,"Guest",38,2,executor:new PartyExecutor());
            await using var owner=a.Session;
            await using var observer=b.Session;
            var f=executor.Source=await QuestCinematicTests.Fixture.Create("companions-town",owner.Id);
            await f.Save(f.Account.Selected! with {Level=100});
            await owner.SubmitAsync(new ObserveFrameCommand("Boot"));
            await observer.SubmitAsync(new Select(b.Actor));
            await Register(world,a,1,"local");await Register(world,b,2,"other");
            await Enter(world,a);await Enter(world,b);
            static ushort Read(byte[] b,int start=0)=>BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(start));
            static int MemberCountOffset(byte[] body)=>body[13]==0?44+BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(14)):40;
            void CheckOutfit(byte[] summary,byte[] detail,int career)
            {
                int appearance=156+BinaryPrimitives.ReadInt32LittleEndian(summary.AsSpan(147));
                var gear=LocalCompanionRoster.Gear(career,100).OrderBy(row=>row.Slot).ToArray();
                Check.Equal((byte)(mapped?11:1),summary[appearance]);
                Check.Equal((byte)(gear.Length+(mapped?10:0)),detail[130]);
                if(mapped)return;
                Check.Equal((byte)12,summary[appearance+1]);
                Check.Equal(gear.Single(row=>row.Slot==12).Template,BinaryPrimitives.ReadUInt32LittleEndian(summary.AsSpan(appearance+2)));
                for(int i=0;i<gear.Length;i++)
                {
                    int offset=131+i*LocalEquipmentPackets.NativeActorRowWidth;
                    Check.Equal(gear[i].Slot,detail[offset]);
                    Check.Equal(gear[i].Template,BinaryPrimitives.ReadUInt32LittleEndian(detail.AsSpan(offset+1)));
                }
            }
            ushort PrivateRoster(params ushort[] followers)
            {
                var frames=a.Frames();
                int roster=frames.FindIndex(p=>p is {Class:0,Opcode:9}&&p.Body.Length>12&&Read(p.Body,2)==9999);
                int leader=frames.FindIndex(p=>p is {Class:0,Opcode:26});
                int vitals=frames.FindIndex(p=>p is {Class:0,Opcode:153});
                Check.True(roster>=0&&leader>roster&&vitals>leader&&frames.All(p=>p is not {Class:0,Opcode:11}));
                foreach(ushort actor in followers)
                {
                    int profile=frames.FindIndex(p=>p.Opcode==2&&p.Body[0]==0&&Read(p.Body,145)==actor);
                    int placed=frames.FindIndex(p=>p.Opcode==23&&Read(p.Body)==actor);
                    Check.True(profile>=0&&profile<placed&&placed<roster);
                }
                var body=frames[roster].Body;
                ushort number=Read(body,4);
                Check.True(number is >0 and <ushort.MaxValue);
                ushort[] actors=[a.Actor,..followers];
                int countAt=MemberCountOffset(body);
                Check.Equal((byte)actors.Length,body[countAt]);
                Check.Equal((byte)0,body[countAt+3+13*actors.Length]);
                Check.Equal((byte)0,frames[leader].Body[0]);
                var bars=frames[vitals].Body;
                Check.Equal((byte)actors.Length,bars[0]);
                for(int i=0;i<actors.Length;i++)
                {
                    Check.Equal((byte)i,body[countAt+1+13*i]);
                    Check.Equal(actors[i],Read(body,countAt+2+13*i));
                    Check.Equal(actors[i],Read(bars,1+6*i));
                    Check.Equal((byte)i,bars[5+6*i]);
                }
                return number;
            }
            void RemovedBeforeActors(ushort number,ushort actor)
            {
                var frames=a.Frames();
                int removed=frames.FindIndex(p=>p is {Class:0,Opcode:9}&&p.Body.Length==12&&Read(p.Body,4)==number&&p.Body[9]==3);
                Check.True(removed>=0&&frames.FindIndex(p=>p.Opcode==6&&Read(p.Body)==actor)>removed);
            }
            await world.ChatAsync(owner,3,"ai street off"u8.ToArray(),default);
            a.Clear();b.Clear();
            await world.ChatAsync(owner,3,"ai"u8.ToArray(),default);
            Check.True(a.Frames().Any(p=>p is {Class:0,Opcode:12}));
            Check.True(a.Frames().All(p=>p.Opcode!=2)&&b.Out.Count==0);
            a.Clear();
            await world.ChatAsync(owner,3,"ai on"u8.ToArray(),default);
            var spawned=a.Frames().Where(p=>p.Opcode is 2 or 3 or 23).ToArray();
            Check.Equal(12,spawned.Length);
            var ids=spawned.Where(p=>p.Opcode==23).Select(p=>Read(p.Body)).ToArray();
            Check.True(ids.Distinct().Count()==3&&ids.All(id=>id!=a.Actor&&id!=b.Actor));
            var players=LocalPartyWorld.EntryCompanionPlayers(owner);
            var lineup=LocalCompanionTeam.Choose(players);
            Check.Equal(ids.Length,lineup.Length);
            for(int i=0;i<ids.Length;i++)
            {
                var group=spawned.AsSpan(i*4,4).ToArray();
                Check.True(group.Select(p=>p.Opcode).SequenceEqual(new ushort[]{2,2,3,23}));
                Check.Equal((byte)0,group[0].Body[0]);Check.Equal(ids[i],Read(group[0].Body,145));
                Check.Equal((byte)1,group[1].Body[0]);Check.Equal(ids[i],Read(group[1].Body,26));
                Check.Equal(ids[i],Read(group[2].Body,1));
                CheckOutfit(group[0].Body,group[1].Body,lineup[i]);
            }
            ushort privateNumber=PrivateRoster(ids);
            Check.True(await world.PartyOfAsync(owner,default)==null);
            Check.Equal(0,b.Out.Count);
            a.Clear();
            Check.True(await world.MoveAsync(owner,[0x58,2,234,0,5,100,0],1,default));
            var steps=a.Frames().Where(p=>p.Opcode==22).ToArray();
            Check.True(steps.Select(p=>Read(p.Body)).SequenceEqual(ids));
            Check.True(steps.Select(p=>Read(p.Body,2)).SequenceEqual(new ushort[]{558,516,474}));
            Check.Equal(a.Actor,Read(b.Frames().Single(p=>p.Opcode==22).Body));
            a.Clear();b.Clear();
            var gb=System.Text.Encoding.GetEncoding(54936);
            await world.ChatAsync(owner,3,"ai status"u8.ToArray(),default);
            Check.True(a.Frames().Any(p=>p.Opcode==12&&gb.GetString(p.Body).Contains(mapped?"已开启":"城镇随行")));
            Check.Equal(0,b.Out.Count);
            a.Clear();
            var selector=new LocalDungeonState(owner.Id,f.Account.Epoch,a.Actor,LocalDungeonPhase.Selecting,3,[1]);
            var room=new LocalDungeonRoom(0,0,76126,[]);
            var run=selector with {Phase=LocalDungeonPhase.Loading,RunId=Guid.NewGuid(),Room=room,
                Definition=new LocalDungeonDefinition(1,1,0,0,0,room){Rooms=[room]}};
            var plan=LocalCompanionTeam.Plan(run,players);
            Check.True(mapped?plan is {Alias:460000808,Actors.Length:3}:plan==null);
            await world.OpenPartySelectorAsync(owner,selector,default);
            RemovedBeforeActors(privateNumber,ids[0]);
            Check.True(a.Frames().Where(p=>p.Opcode==6).Select(p=>Read(p.Body)).SequenceEqual(ids));
            a.Clear();
            await world.ClosePartySelectorAsync(owner,default);
            Check.True(await world.ReturnToTownAsync(owner,a.View(),default));
            privateNumber=PrivateRoster(ids);
            a.Clear();b.Clear();
            await world.SetInDungeonAsync(owner,true,default);
            RemovedBeforeActors(privateNumber,ids[0]);
            Check.True(a.Frames().Where(p=>p.Opcode==6).Select(p=>Read(p.Body)).SequenceEqual(ids));
            Check.True(b.Frames().Where(p=>p.Opcode==6).All(p=>Read(p.Body)==a.Actor));
            a.Clear();
            await world.SetInDungeonAsync(owner,false,default);
            Check.True(a.Frames().Where(p=>p.Opcode==23).Select(p=>Read(p.Body)).Where(ids.Contains).SequenceEqual(ids));
            PrivateRoster(ids);

            // A real login claims the first private number. Its projection must survive "ai off".
            var real=new Peer(ids[0],"Rider",38,2,executor:new PartyExecutor());
            await using var realSession=real.Session;
            await realSession.SubmitAsync(new Select(real.Actor));
            await world.RegisterAsync(realSession,real.Send,new IPEndPoint(IPAddress.Loopback,40003),19,"third",3,default);
            a.Clear();await Enter(world,real);
            var replaced=a.Frames();
            int remove=replaced.FindIndex(p=>p.Opcode==6&&Read(p.Body)==real.Actor);
            int arrive=replaced.FindIndex(p=>p.Opcode==23&&Read(p.Body)==real.Actor);
            Check.True(remove>=0&&arrive>remove);
            a.Clear();b.Clear();real.Clear();
            await world.ChatAsync(owner,3,"ai off"u8.ToArray(),default);
            var gone=a.Frames().Where(p=>p.Opcode==6).Select(p=>Read(p.Body)).ToArray();
            Check.True(gone.Length==3&&!gone.Contains(real.Actor));
            Check.True(b.Out.Count==0&&real.Out.Count==0);
            a.Clear();
            await world.MoveAsync(owner,[0x70,2,234,0,5,100,0],2,default);
            Check.Equal(0,a.Out.Count);

            // Street candidates are visible only to their owner. The 100 client
            // queries C10/15 before sending a normal C10/0 from its player menu.
            a.Clear();b.Clear();real.Clear();
            await world.ChatAsync(owner,3,"ai street on"u8.ToArray(),default);
            var street=a.Frames().Where(p=>p.Opcode is 2 or 3 or 23).ToArray();
            int[] order=[6,1,3,22,21,7];
            Check.Equal(order.Length*4,street.Length);
            var candidates=new HashSet<ushort>();
            var careers=new Dictionary<ushort,(byte Job,byte Grow)>();
            static (byte Job,byte Grow) Career(byte[] summary)
            {
                int jobAt=151+BinaryPrimitives.ReadInt32LittleEndian(summary.AsSpan(147));
                return (summary[jobAt],(byte)(summary[jobAt+1]&15));
            }
            for(int i=0;i<order.Length;i++)
            {
                var row=street.AsSpan(i*4,4).ToArray();
                Check.True(row.Select(p=>p.Opcode).SequenceEqual(new ushort[]{2,2,3,23}));
                ushort id=Read(row[3].Body);
                Check.True(candidates.Add(id)&&id!=a.Actor&&id!=b.Actor&&id!=real.Actor);
                Check.Equal(id,Read(row[0].Body,145));Check.Equal(id,Read(row[1].Body,26));Check.Equal(id,Read(row[2].Body,1));
                CheckOutfit(row[0].Body,row[1].Body,order[i]);
                var profile=LocalCompanionRoster.Profile(order[i]);
                careers[id]=Career(row[0].Body);
                Check.Equal((profile.Job,profile.Grow),careers[id]);
            }
            ushort healer=Read(street[3].Body);
            a.Clear();
            await world.InviteAsync(owner,new(healer,15,0,0,0),10,default);
            var menu=a.Frames();
            Check.True(menu.Count==2&&menu[0] is {Class:1,Opcode:10}&&menu[1] is {Class:0,Opcode:7});
            Check.Equal((byte)1,menu[0].Body[0]);
            Check.Bytes(LocalPartyWorldPackets.MenuNotice(healer,0,null),menu[1].Body[..9]);
            async Task<LocalCompanionSettings> Saved()
            {
                var cold=await f.Store.ReadLocalEntryAsync(owner.Id,f.Account.Epoch,default);
                return LocalCompanionSettings.For(cold.Selected!);
            }
            a.Clear();
            await world.InviteAsync(owner,new(healer,0,0,0,0),11,default);
            var joined=a.Frames();
            Check.True(joined.Any(p=>p is {Class:1,Opcode:10}&&p.Body[0]==1)&&joined.Any(p=>p is {Class:0,Opcode:12}));
            Check.True(await world.PartyOfAsync(owner,default)==null);
            var saved=await Saved();
            Check.True(saved.Enabled&&saved.Members.SequenceEqual(new[]{6}));
            var visible=candidates.ToHashSet();
            foreach(var frame in joined)
            {
                if(frame.Opcode==6)visible.Remove(Read(frame.Body));
                if(frame.Opcode==2&&frame.Body[0]==0)careers[Read(frame.Body,145)]=Career(frame.Body);
                if(frame.Opcode==23)visible.Add(Read(frame.Body));
            }
            Check.True(visible.Count==6&&!visible.Contains(healer));
            ushort follower=visible.Single(id=>careers[id]==(14,1));
            Check.True(!candidates.Contains(follower)&&follower!=real.Actor&&b.Out.Count==0&&real.Out.Count==0);
            privateNumber=PrivateRoster(follower);
            a.Clear();
            await world.InviteAsync(owner,new(follower,15,0,0,0),12,default);
            Check.Bytes(LocalPartyWorldPackets.MenuNotice(follower,0,privateNumber),a.Frames().Single(p=>p.Opcode==7).Body[..9]);
            // A self-leave disables the walk but keeps the chosen lineup for the next enable.
            using(var module=new LocalEntryModule(f.Store,[],()=>10019,world:world))
            {
                a.Clear();
                var leave=module.Routes().Single(r=>r.Key.Opcode==13).Value;
                var context=new RouteContext(owner,a.Send,(_,_)=>ValueTask.CompletedTask){ChannelId=19,NativePartyNotices=true};
                var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,13,13,new byte[4]);
                var frame=NativeGameCodec.LengthCandidates(raw)
                    .Select(bytes=>PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ClientToServer))
                    .First(BodyProbes.For(13)!.Accepts);
                await leave.HandleAsync(frame,context,default);
                Check.Equal((byte)1,a.Frames().Single(p=>p is {Class:1,Opcode:13}).Body[0]);
                RemovedBeforeActors(privateNumber,follower);
                var paused=await Saved();
                Check.True(!paused.Enabled&&paused.Members.SequenceEqual(new[]{6}));
                a.Clear();
                await world.ChatAsync(owner,3,"ai on"u8.ToArray(),default);
                PrivateRoster(follower);
            }
            a.Clear();
            await world.MoveAsync(owner,[0xC0,2,234,0,5,100,0],12,default);
            Check.True(a.Frames().Any(p=>p.Opcode==22&&Read(p.Body)==follower));
            Check.True(b.Frames().Concat(real.Frames()).All(p=>p.Opcode!=22||Read(p.Body)==a.Actor));
            a.Clear();
            await world.InviteAsync(owner,new(follower,0,0,0,0),13,default);
            Check.True(!(await Saved()).Enabled);
            Check.True(a.Frames().Any(p=>p.Opcode==6&&Read(p.Body)==follower));
            foreach(var frame in a.Frames())
            {
                if(frame.Opcode==6)visible.Remove(Read(frame.Body));
                if(frame.Opcode==23)visible.Add(Read(frame.Body));
            }
            ushort stale=visible.First();
            a.Clear();
            await world.UpdateTownAsync(owner,a.View() with {Town=38,Area=1},default);
            Check.True(!a.Frames().Any(p=>p.Opcode==2||p.Opcode==23&&visible.Contains(Read(p.Body))));
            a.Clear();
            await world.InviteAsync(owner,new(stale,0,0,0,0),14,default);
            Check.True(a.Frames().Any(p=>p is {Class:1,Opcode:10}&&p.Body[0]==0));
            Check.True(!(await Saved()).Enabled&&await world.PartyOfAsync(owner,default)==null);

            // Neither normal nor guide raid camps are in the public street allowlist.
            // They still have their own private recruits and one arrival hint.
            foreach(var (channel,kind) in new[]{(45,LocalChannelKind.Fiendwar),(50,LocalChannelKind.Prey),
                (67,LocalChannelKind.Siroco),(76,LocalChannelKind.Ozma),
                (68,LocalChannelKind.Siroco),(78,LocalChannelKind.Ozma)})
            {
                var options=Options();
                options.PublicAreas=["38/2"];
                var clock=new LimitClock();
                await using var camp=new LocalPartyWorld(options,Server(),NullLogger.Instance,clock:clock);
                var routes=LocalRaidModule.Multiplayer(LocalPartyWorldModule.Routes(LocalRaidModule.Routes(),camp),
                    f.Store,world:camp).ToDictionary(r=>r.Key.Opcode,r=>r.Value);
                var context=new RouteContext(owner,a.Send,(_,_)=>ValueTask.CompletedTask){ChannelId=channel,NativePartyNotices=true};
                async Task SendCamp(ushort opcode,ushort sequence,byte[] body)
                {
                    a.Clear();
                    byte[] padded=[..body,..new byte[(-body.Length)&3]];
                    var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,sequence,padded);
                    var frame=NativeGameCodec.LengthCandidates(raw)
                        .Select(bytes=>PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ClientToServer))
                        .First(BodyProbes.For(opcode)!.Accepts);
                    await routes[opcode].HandleAsync(frame,context,default);
                    Check.Equal(1,a.Frames().Count(p=>p.Class==1&&p.Opcode==opcode));
                }
                Task Click(ushort actor,ushort sequence,byte mode=15)=>SendCamp(10,sequence,
                    new PacketWriter().U16(actor).U8(mode).U32(0).U16(0).U32(0).Bytes());
                Task Chat(ushort sequence,string message)=>SendCamp(17,sequence,
                    new PacketWriter().U8(3).U16(0).U32(0).Block(gb.GetBytes(message)).Bytes());
                bool Hint(string word)=>a.Frames().Any(p=>p.Opcode==12&&gb.GetString(p.Body).Contains(word));
                var point=LocalRaid.Spawn(kind);
                var view=a.View() with {Town=checked((byte)point.Town),Area=checked((byte)point.Area),
                    X=point.X,Y=point.Y,Direction=point.Direction,Channel=(byte)channel};
                await camp.RegisterAsync(owner,a.Send,new IPEndPoint(IPAddress.Loopback,40001),channel,"local",1,default);
                a.Clear();
                await camp.EnterTownAsync(owner,view,a.Profile(),default);
                var entry=a.Frames();
                Check.Equal(12,entry.Count(p=>p is {Class:0,Opcode:23}));
                Check.Equal(1,entry.Count(p=>p is {Class:0,Opcode:12}));
                var summary=entry.First(p=>p is {Class:0,Opcode:2}&&p.Body[0]==0).Body;
                Check.Equal("可邀请·奶妈",gb.GetString(summary,151,BinaryPrimitives.ReadInt32LittleEndian(summary.AsSpan(147))));
                ushort recruit=Read(summary,145);
                Check.Equal(recruit,Read(entry.First(p=>p.Opcode==23).Body));
                a.Clear();
                await camp.UpdateTownAsync(owner,view,default);
                Check.True(!a.Frames().Any(p=>p.Opcode is 12 or 23));
                a.Clear();
                await Click(recruit,20);
                var popup=a.Frames();
                Check.True(popup.Count==3&&popup[0] is {Class:1,Opcode:10}&&popup[0].Body[0]==1&&popup[1] is {Class:0,Opcode:7});
                Check.Bytes(LocalPartyWorldPackets.MenuNotice(recruit,0,null),popup[1].Body[..9]);
                Check.True(Hint("5 秒内再点一次")&&!(await Saved()).Enabled);
                await Click(recruit,20); // replay of the same menu request
                Check.True(!(await Saved()).Enabled);
                await Click(Read(entry.Where(p=>p.Opcode==23).Skip(1).First().Body),21);
                await Click(recruit,22);
                Check.True(!(await Saved()).Enabled);
                clock.Seconds+=5;
                await Click(recruit,23);
                Check.True(!(await Saved()).Enabled);
                await Click(recruit,24);
                var accepted=a.Frames();
                Check.True(accepted.Any(p=>p is {Class:1,Opcode:10}&&p.Body[0]==1));
                Check.True(accepted.All(p=>p.Opcode!=7));
                Check.True(accepted.Any(p=>p.Opcode==6&&Read(p.Body)==recruit));
                ushort mate=Read(accepted.Single(p=>p.Opcode==23).Body);
                Check.True(mate!=recruit&&await camp.PartyOfAsync(owner,default)==null);
                ushort campNumber=PrivateRoster(mate);
                var selected=await Saved();
                Check.True(selected.Enabled&&selected.Members.SequenceEqual(new[]{6}));
                await Click(mate,25);
                await Click(mate,26);
                Check.Bytes(LocalPartyWorldPackets.MenuNotice(mate,0,campNumber),a.Frames().Single(p=>p.Opcode==7).Body[..9]);
                Check.True(Hint("队伍栏")&&(await Saved()).Enabled);
                await Click(mate,27,10);
                Check.True(a.Frames().Any(p=>p.Opcode==6&&Read(p.Body)==mate));
                ushort replacement=Read(a.Frames().Single(p=>p.Opcode==23).Body);
                await Click(mate,28,10);
                Check.True(!(await Saved()).Enabled&&await camp.PartyOfAsync(owner,default)==null);
                await Click(replacement,29);
                await Click(replacement,30,10);
                Check.True((await Saved()).Members.SequenceEqual(new[]{6}));
                await Chat(31,"ai 请离 6");
                await Chat(32,"ai 邀请 圣骑士");
                Check.True(Hint("同名")&&!(await Saved()).Enabled);
                await Chat(33,"ai 邀请 可邀请·奶妈");
                await Chat(34,"ai 邀请 1");
                await Chat(35,"ai 邀请 3");
                await Chat(36,"ai 邀请 4");
                Check.True(Hint("已满")&&(await Saved()).Members.SequenceEqual(new[]{6,1,3}));
                await SendCamp(14,37,[0]);
                Check.True(a.Frames().Single(p=>p is {Class:1,Opcode:14}).Body[0]==0&&(await Saved()).Members.SequenceEqual(new[]{6,1,3}));
                await SendCamp(14,38,[1]);
                Check.True(a.Frames().Single(p=>p is {Class:1,Opcode:14}).Body[0]==1&&(await Saved()).Members.SequenceEqual(new[]{1,3}));
                await Chat(39,"ai 请离 1");
                await Chat(40,"ai 请离 3");
                Check.True(!(await Saved()).Enabled);
                ushort beforeDoor=Read(a.Frames().Single(p=>p.Opcode==23).Body);
                await Click(beforeDoor,41);
                // The return door at the edge of area 1 is not the recruit formation center.
                a.Clear();
                await camp.UpdateTownAsync(owner,view with {Area=1,X=30,Y=141},default);
                var placements=a.Frames().Where(p=>p.Opcode==23).Select(p=>p.Body).ToArray();
                var (cx,cy)=channel switch {45=>(600,390),50=>(1165,268),67 or 68=>(515,274),_=>(420,290)};
                Check.Equal(12,placements.Length);
                for(int i=0;i<6;i++)
                {
                    Check.Equal((ushort)(cx+(i%2==0?-1:1)*(104+i/2*86)),Read(placements[i],7));
                    Check.Equal((ushort)(cy+(i%3-1)*16),Read(placements[i],9));
                }
                await Click(beforeDoor,42);
                Check.True(a.Frames().Any(p=>p.Opcode==10&&p.Body[0]==0)&&!(await Saved()).Enabled);
                await camp.DisconnectAsync(owner,default);
            }

            // Joining a real party replaces the private roster on the owner only.
            // C13/C14 must now address real players without editing the saved AI.
            await world.UpdateTownAsync(owner,a.View(),default);
            await world.ChatAsync(owner,3,"ai street off"u8.ToArray(),default);
            a.Clear();b.Clear();
            await world.ChatAsync(owner,3,gb.GetBytes("ai 邀请 6"),default);
            privateNumber=PrivateRoster(Read(a.Frames().Single(p=>p.Opcode==23).Body));
            Check.Equal(0,b.Out.Count);
            a.Clear();
            await world.InviteAsync(owner,new(b.Actor,0,0,0,0),50,default);
            await world.AnswerAsync(observer,new(a.Actor,0,false),51,default);
            var party=await world.PartyOfAsync(owner,default);
            Check.True(party!=null&&party.Members.Select(m=>m.Actor).SequenceEqual(new[]{a.Actor,b.Actor}));
            int withdrawn=a.Frames().FindIndex(p=>p.Opcode==9&&p.Body.Length==12&&Read(p.Body,4)==privateNumber);
            Check.True(withdrawn>=0&&a.Frames().FindIndex(p=>p.Opcode==9&&p.Body.Length>12&&Read(p.Body,2)==9999&&Read(p.Body,4)==party!.Id)>withdrawn);
            foreach(var peer in new[]{a,b})
            {
                var roster=peer.Frames().First(p=>p.Opcode==9&&p.Body.Length>12&&Read(p.Body,2)==9999&&Read(p.Body,4)==party!.Id).Body;
                int countAt=MemberCountOffset(roster);
                Check.Equal((byte)2,roster[countAt]);
                Check.Equal(a.Actor,Read(roster,countAt+2));
                Check.Equal(b.Actor,Read(roster,countAt+15));
            }
            Check.True(!await world.TryLeaveCompanionsAsync(owner,0,52,default));
            await world.KickAsync(owner,1,53,default);
            Check.True(await world.PartyOfAsync(observer,default)==null);
            var kept=await Saved();
            Check.True(kept.Enabled&&kept.Members.SequenceEqual(new[]{6}));
        }
        finally
        {
            NativeGameCodec.Enabled=native;
            if(mapped)File.Delete(file);
            LocalCompanionTeam.Configure(file);
        }
    }
}
