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

    internal static async Task CompanionTown()
    {
        bool native=NativeGameCodec.Enabled;
        string? file=LocalCompanionTeam.Available?null:Path.Combine(Program.Work,$"companion-town-{Guid.NewGuid():N}.json");
        try
        {
            if(file!=null)
            {
                File.WriteAllText(file,"""{"76126":{"Alias":460000808,"First":0}}""");
                LocalCompanionTeam.Configure(file);
            }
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
            for(int i=0;i<ids.Length;i++)
            {
                var group=spawned.AsSpan(i*4,4).ToArray();
                Check.True(group.Select(p=>p.Opcode).SequenceEqual(new ushort[]{2,2,3,23}));
                Check.Equal((byte)0,group[0].Body[0]);Check.Equal(ids[i],Read(group[0].Body,145));
                Check.Equal((byte)1,group[1].Body[0]);Check.Equal(ids[i],Read(group[1].Body,26));
                Check.Equal(ids[i],Read(group[2].Body,1));
            }
            Check.True(await world.PartyOfAsync(owner,default)==null&&a.Frames().All(p=>p.Opcode!=9));
            Check.Equal(0,b.Out.Count);
            a.Clear();
            Check.True(await world.MoveAsync(owner,[0x58,2,234,0,5,100,0],1,default));
            var steps=a.Frames().Where(p=>p.Opcode==22).ToArray();
            Check.True(steps.Select(p=>Read(p.Body)).SequenceEqual(ids));
            Check.True(steps.Select(p=>Read(p.Body,2)).SequenceEqual(new ushort[]{558,516,474}));
            Check.Equal(a.Actor,Read(b.Frames().Single(p=>p.Opcode==22).Body));
            a.Clear();b.Clear();
            await world.SetInDungeonAsync(owner,true,default);
            Check.True(a.Frames().Where(p=>p.Opcode==6).Select(p=>Read(p.Body)).SequenceEqual(ids));
            Check.True(b.Frames().Where(p=>p.Opcode==6).All(p=>Read(p.Body)==a.Actor));
            a.Clear();
            await world.SetInDungeonAsync(owner,false,default);
            Check.True(a.Frames().Where(p=>p.Opcode==23).Select(p=>Read(p.Body)).Where(ids.Contains).SequenceEqual(ids));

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
            Check.True(await world.PartyOfAsync(owner,default)==null&&joined.All(p=>p.Opcode!=9));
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
            var gb=System.Text.Encoding.GetEncoding(54936);
            foreach(var (channel,kind) in new[]{(45,LocalChannelKind.Fiendwar),(50,LocalChannelKind.Prey),
                (67,LocalChannelKind.Siroco),(76,LocalChannelKind.Ozma),
                (68,LocalChannelKind.Siroco),(78,LocalChannelKind.Ozma)})
            {
                var options=Options();
                options.PublicAreas=["38/2"];
                await using var camp=new LocalPartyWorld(options,Server(),NullLogger.Instance);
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
                await camp.InviteAsync(owner,new(recruit,15,0,0,0),20,default);
                var popup=a.Frames();
                Check.True(popup.Count==2&&popup[0] is {Class:1,Opcode:10}&&popup[0].Body[0]==1&&popup[1] is {Class:0,Opcode:7});
                Check.Bytes(LocalPartyWorldPackets.MenuNotice(recruit,0,null),popup[1].Body[..9]);
                a.Clear();
                Check.True(await camp.TryCompanionInviteAsync(owner,new(recruit,10,0,0,0),21,default));
                var accepted=a.Frames();
                Check.True(accepted.Any(p=>p is {Class:1,Opcode:10}&&p.Body[0]==1));
                Check.True(accepted.Any(p=>p.Opcode==6&&Read(p.Body)==recruit));
                ushort mate=Read(accepted.Single(p=>p.Opcode==23).Body);
                Check.True(mate!=recruit&&await camp.PartyOfAsync(owner,default)==null);
                var selected=await Saved();
                Check.True(selected.Enabled&&selected.Members.SequenceEqual(new[]{6}));
                Check.True(!await camp.TryCompanionInviteAsync(owner,new(recruit,10,0,0,0),21,default));
                a.Clear();
                Check.True(await camp.TryCompanionInviteAsync(owner,new(mate,10,0,0,0),22,default));
                Check.True(a.Frames().Any(p=>p.Opcode==6&&Read(p.Body)==mate));
                Check.True(!await camp.TryCompanionInviteAsync(owner,new(mate,10,0,0,0),22,default));
                Check.True(!(await Saved()).Enabled&&await camp.PartyOfAsync(owner,default)==null);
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
                await camp.DisconnectAsync(owner,default);
            }
        }
        finally
        {
            NativeGameCodec.Enabled=native;
            if(file!=null){File.Delete(file);LocalCompanionTeam.Configure(file);}
        }
    }
}
