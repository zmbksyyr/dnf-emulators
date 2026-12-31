using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
using static Serve100.Game.LocalCompanionRoster;

namespace Serve100.Tests;

internal static class LocalCompanionRosterTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Companion roster 63 careers 6300 templates gear and chat boundaries",Roster);
        yield return ("Companion street random crowds, native gates and raid camps",Street);
        yield return ("Companion roster owner settings SQLite reconnect and rename",Persistence);
        yield return ("Companion roster GB18030 C17 and private N12 menu",PartyWorldTests.CompanionChatScope);
        yield return ("Companion roster actual PVF skill plans for 63 careers",SkillPlans);
    }

    private static Task Street()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        ILocalTownRoutes routes=new LocalTownRoutes(provider);
        var rng=new Random(1230);
        var street=new LocalTownLayout([], [new(120,200,1800,155)]);
        var one=LocalCompanionPlacement.Plan(street,false,false,-1,490,279,rng);
        var two=LocalCompanionPlacement.Plan(street,false,false,-1,490,279,rng);
        Check.True(one.Length>=4&&two.Length>=4&&!one.Select(p=>p.Id).SequenceEqual(two.Select(p=>p.Id))
            &&!one.Select(p=>p.X).SequenceEqual(two.Select(p=>p.X)));
        var doors=new LocalTownLayout([new(100,200,90,90),new(1750,200,90,90)],street.Walkable);
        var crew=LocalCompanionPlacement.Plan(doors,false,true,-1,830,255,rng);
        foreach(var d in doors.Entrances)
        {
            var group=crew.Where(p=>Math.Abs(p.X-d.X-d.Width/2)<360).ToArray();
            Check.True(group.Length>=3&&group.Any(p=>p.Id is 6 or 21 or 22)
                &&group.Count(p=>Profile(p.Id).Role!=3)>=2);
        }
        Check.True(routes.Layout(38,2).Entrances.Length>0);
        Check.True(routes.Layout(2,12).Entrances.Length>=2);
        int gates=0,areas=0,raids=0,walkable=0,empty=0;
        var low=new List<string>();
        for(ushort town=0;town<=140;town++)
        for(ushort area=0;area<=64;area++)
        {
            var layout=routes.Layout(town,area);
            bool raid=town is 57 or 59 or 83 or 98 or 67 or 81 or 85 or 93 or 115;
            bool gate=routes.DungeonGate(town,area)!=null||!layout.Entrances.IsEmpty;
            if(layout.Walkable.IsEmpty&&!gate)continue;
            areas++;
            if(!layout.Walkable.IsEmpty)walkable++;
            if(gate)gates++;
            if(raid)raids++;
            var actors=LocalCompanionPlacement.Plan(layout,raid,raid||gate,-1,474,234,rng);
            if(actors.Length==0)empty++;
            if((gate||raid)&&actors.Length<(raid?12:3))low.Add($"{town}/{area}={actors.Length}");
            Check.True(actors.DistinctBy(p=>p.Id).Count()==actors.Length);
            Check.True(actors.DistinctBy(p=>(p.X,p.Y)).Count()==actors.Length);
            foreach(var p in actors)
            {
                bool Contains(LocalTownRect r)=>p.X>=r.X&&p.X<r.X+r.Width&&p.Y>=r.Y&&p.Y<r.Y+r.Height;
                Check.True(!layout.Entrances.Any(Contains)&&(layout.Walkable.IsEmpty||layout.Walkable.Any(Contains)));
            }
        }
        Console.WriteLine($"COMPANION_STREET areas={areas} walkable={walkable} gates={gates} raidAreas={raids} empty={empty} partial={string.Join(',',low)}");
        Check.True(areas>0&&gates>0&&raids>0);
        return Task.CompletedTask;
    }

    private static Task Roster()
    {
        Check.True(new[]{0,1,29,30,59,60,100}.Select(Capacity).SequenceEqual(new[]{0,1,1,2,2,3,3}));
        Check.Equal(100,LevelFor(98));
        Check.Equal(6,LevelFor(1));
        Check.Equal(7,Tier(99));Check.Equal(9,Tier(100));
        Check.Equal(4640u,Template(1,100));Check.Equal(74608u,Template(6,100));
        Check.Equal(0u,Template(64,100));Check.Equal(0u,Template(1,101));
        var all=Enumerable.Range(1,Count).Select(Profile).ToArray();
        Check.Equal(63,all.Select(p=>(p.Job,p.Grow)).Distinct().Count());
        var templates=new HashSet<uint>();
        foreach(var p in all)
        {
            foreach(int level in Enumerable.Range(1,100))Check.True(templates.Add(Template(p.Id,level)));
            foreach(int level in new[]{1,15,30,45,60,75,90,100})
            {
                var rows=Gear(p.Id,level);
                Check.True(rows.All(row=>row.Template!=0)&&rows[0].Slot==12);
                Check.Equal(rows.Length,rows.Select(row=>row.Slot).Distinct().Count());
            }
        }
        Check.True(!templates.Contains(0));
        Check.True(LocalPartyWorld.CompanionChatPrefix(" ／AI 6  1 3 ",out var members)&&members.SequenceEqual(new[]{"6","1","3"}));
        Check.True(LocalPartyWorld.CompanionChatPrefix("隊友",out var empty)&&empty.Length==0);
        Check.True(!LocalPartyWorld.CompanionChatPrefix("队友们",out _));
        Check.True(!LocalPartyWorld.CompanionChatPrefix("airship",out _));
        Check.True(LocalCompanionSettings.ValidAlias("小雨·Moon"));
        Check.True(!LocalCompanionSettings.ValidAlias("小雨··Moon"));
        Check.True(!LocalCompanionSettings.ValidAlias("超过六个汉字了"));
        return Task.CompletedTask;
    }

    private static async Task Persistence()
    {
        var f=await QuestCinematicTests.Fixture.Create("companions");
        await f.Save(f.Account.Selected! with {Level=100});
        ushort owner=f.Account.Selected!.Id;
        var executor=new LocalCompanionSettingsExecutor(f.Store,new FoundationExecutor());
        LocalCompanionSettings Saved()=>LocalCompanionSettings.For(f.Account.Selected!);
        async Task Apply(LocalCompanionSettingsCommand request,LocalGameplayStatus expected=LocalGameplayStatus.Accepted,
            CommandContext? context=null)
        {
            var effect=await executor.ExecuteAsync(request,context??f.Context(),default);
            using var prepared=effect.Prepared;
            var result=(LocalGameplayOutcome)(prepared==null?effect:prepared.Commit()??prepared.Success).Outcome!;
            Check.Equal(expected,result.Result);
            if(result.Apply){f.Account=result.Account;f.Assets=result.Assets!;}
        }
        Check.True(!Saved().Enabled);
        await Apply(new(owner,LocalCompanionAction.Set,[6,1,3]));
        await Apply(new((ushort)(owner+1),LocalCompanionAction.Disable),LocalGameplayStatus.LeaseLost);
        var prior=f.Context();
        await Apply(new(owner,LocalCompanionAction.Disable),LocalGameplayStatus.LeaseLost,prior with {SessionId=Guid.NewGuid()});
        var dungeon=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,owner,LocalDungeonPhase.Ready,11,[]);
        var playing=prior with {Snapshot=prior.Snapshot with {Modules=prior.Snapshot.Modules!.SetItem(typeof(LocalDungeonState),dungeon)}};
        await Apply(new(owner,LocalCompanionAction.Disable),LocalGameplayStatus.Rejected,playing);
        Check.True(Saved().Enabled);
        await Apply(new(owner,LocalCompanionAction.Set,[6,6]),LocalGameplayStatus.Rejected);
        await Apply(new(owner,LocalCompanionAction.Rename,Id:6,Name:"小雨"));
        await Apply(new(owner,LocalCompanionAction.Rename,Id:1,Name:"小雨"),LocalGameplayStatus.Rejected);
        await Apply(new(owner,LocalCompanionAction.Disable));
        var cold=await new SqliteStateStore(f.File).ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var loaded=LocalCompanionSettings.For(cold.Selected!);
        Check.True(!loaded.Enabled&&loaded.Members.SequenceEqual(new[]{6,1,3})&&loaded.DisplayName(6)=="小雨");
        await f.Reconnect(Guid.NewGuid());
        Check.True(!Saved().Enabled&&Saved().Members.SequenceEqual(new[]{6,1,3})&&Saved().DisplayName(6)=="小雨");
        await Apply(new(owner,LocalCompanionAction.Auto));
        await Apply(new(owner,LocalCompanionAction.Rename,Id:6));
        Check.True(Saved().Enabled&&Saved().Members.IsEmpty&&Saved().DisplayName(6)==Profile(6).Name);

        // Auto picks do not occupy an explicit slot, but cannot be invited twice.
        LocalCompanionPlayer Leader()=>new(owner,0,0,100,Saved());
        var rejected=LocalGameplayStatus.Rejected;
        await Apply(new(owner,LocalCompanionAction.Invite,Id:6),rejected);
        await Apply(new(owner,LocalCompanionAction.Invite,Id:7,Seats:0),rejected);
        await Apply(new(owner,LocalCompanionAction.Invite,Id:64),rejected);
        await Apply(new(owner,LocalCompanionAction.Invite,Id:7,Seats:2){Following=[6,7]},rejected);
        await Apply(new(owner,LocalCompanionAction.Invite,Id:7,Seats:2){Following=[6,1]});
        await Apply(new(owner,LocalCompanionAction.Invite,Id:7),rejected);
        await Apply(new(owner,LocalCompanionAction.Invite,Id:8,Seats:1),rejected);
        await f.Reconnect(Guid.NewGuid());
        Check.True(Saved().AutoFill&&Saved().Members.SequenceEqual(new[]{7}));
        Check.True(LocalCompanionTeam.Choose([Leader()]).SequenceEqual([7,6,1]));
        var healer=new LocalCompanionPlayer(99,14,0x31,100,LocalCompanionSettings.Empty);
        Check.True(LocalCompanionTeam.Choose([Leader(),healer]).SequenceEqual([7,1]));
        await Apply(new(owner,LocalCompanionAction.Invite,Id:21));
        Check.True(LocalCompanionTeam.Choose([Leader()]).SequenceEqual([7,21,1]));
        await Apply(new(owner,LocalCompanionAction.Dismiss,Id:1),rejected);
        await Apply(new(owner,LocalCompanionAction.Dismiss,Id:21));
        await Apply(new(owner,LocalCompanionAction.Dismiss,Id:7));
        Check.True(Saved().Enabled&&Saved().IsAutomatic&&Saved().Members.IsEmpty);

        // Switching to a manual list must work even when it matches the priority list.
        await Apply(new(owner,LocalCompanionAction.Invite,Id:7));
        await Apply(new(owner,LocalCompanionAction.Set,[7]));
        Check.True(!Saved().IsAutomatic&&LocalCompanionTeam.Choose([Leader()]).SequenceEqual([7]));
        await Apply(new(owner,LocalCompanionAction.Invite,Id:6,Seats:2));
        Check.True(Saved().Members.SequenceEqual(new[]{7,6}));
        await Apply(new(owner,LocalCompanionAction.Disable));
        await Apply(new(owner,LocalCompanionAction.Invite,Id:9));
        Check.True(!Saved().IsAutomatic&&Saved().Members.SequenceEqual(new[]{9}));
        await Apply(new(owner,LocalCompanionAction.Dismiss,Id:9));
        Check.True(!Saved().Enabled&&Saved().Members.IsEmpty);
        await f.Save(f.Account.Selected! with {Level=29});
        await Apply(new(owner,LocalCompanionAction.Invite,Id:3));
        await Apply(new(owner,LocalCompanionAction.Invite,Id:8),rejected);
        await Apply(new(owner,LocalCompanionAction.Auto));
        Check.True(Saved().IsAutomatic&&Saved().Members.IsEmpty);
    }

    private static Task SkillPlans()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var skills=new LocalSkillCatalog(provider);
        var progression=new LocalProgressionCatalog(provider);
        var jobs=Enumerable.Range(0,16).Select(j=>(byte)j).ToArray();
        skills.Prepare(jobs);progression.Prepare(jobs);
        foreach(int id in Enumerable.Range(1,Count))
        {
            var rows=Skills(id,100,skills,progression,new(75,3,1,true,false));
            LocalSkillsRules.Validate(rows);
            Check.True(rows.Any(s=>s.Slot<14),$"Companion {id} has no active skill");
            Check.True(rows.All(s=>skills.Get(Profile(id).Job,s.Id)!=null));
        }
        return Task.CompletedTask;
    }
}

internal static partial class PartyWorldTests
{
    internal static async Task CompanionChatScope()
    {
        await using var world=new LocalPartyWorld(Options(),Server(),NullLogger.Instance);
        var speaker=await Join(world,1,19);
        var observer=await Join(world,2,19);
        await using var first=speaker.Session;
        await using var second=observer.Session;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var native=Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
        foreach(var (mode,command) in new[]{(3,"队友 列表"),(2,"隊友 狀態"),(3,"ai info 6"),(3,"ai")})
        {
            speaker.Clear();observer.Clear();
            var chat=LocalPartyWorldPackets.ReadChat(new PacketWriter().U8((byte)mode).U16(0).U32(0)
                .Block(native.GetBytes(command)).Bytes());
            await world.ChatAsync(first,chat.Mode,chat.Text,default,7);
            var frames=speaker.Frames();
            Check.Bytes([1],frames.Single(p=>p.Class==1&&p.Opcode==17).Body);
            Check.True(frames.Count>1&&observer.Frames().Count==0);
            foreach(var response in frames.Skip(1))
            {
                Check.True(response.Class==0&&response.Opcode==12);
                var reader=new PacketReader(response.Body);
                Check.True(reader.U8()==3&&reader.U16()==speaker.Actor);
                reader.U8();
                Check.True(native.GetString(reader.Block(256)).Length>0);
                Check.Equal("智能队友",native.GetString(reader.Block(30)));
                Check.Equal(0,reader.Remaining);
            }
        }
        speaker.Clear();observer.Clear();
        await world.ChatAsync(first,3,native.GetBytes("队友们一起出发"),default);
        Check.True(observer.Frames().Any(p=>p.Opcode==12));
    }
}
