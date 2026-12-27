using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class PartyWorldTests
{
    private static async Task OculusWorld(int channel)
    {
        await using var a=await OculusPartyTests.Fixture.Create(admission:true,delegatedCombat:true,settlementRooms:true);
        await using var b=await OculusPartyTests.Fixture.Create(admission:true,delegatedCombat:true,settlementRooms:true,partySlot:1);
        await using var c=await OculusPartyTests.Fixture.Create(admission:true,delegatedCombat:true,settlementRooms:true,partySlot:2);
        await using var d=await OculusPartyTests.Fixture.Create(admission:true,delegatedCombat:true,settlementRooms:true,partySlot:3);
        var players=new[]{a,b,c,d};
        await using var world=new LocalPartyWorld(Options(),Server(),NullLogger.Instance);
        Check.True(world.PartyChannel(channel));
        var contexts=new List<RouteContext>();
        for(byte i=0;i<4;i++)
        {
            var f=players[i];OculusSettlementTests.BindSoloRewards(f);
            var owner=await f.EnterOwner(slot:i);
            ushort id=f.Account.Selected!.Id;Check.Equal((ushort)(i+1),id);
            var ctx=new RouteContext(owner,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
                {ChannelId=channel,NativePartyNotices=true};
            contexts.Add(ctx);
            await world.RegisterAsync(owner,ctx.SendAsync,new IPEndPoint(IPAddress.Loopback,40100+i),
                channel,"Oculus"+id,id,default,ctx);
            var view=new LocalCharacterView(id,"Eye"+id,0,100,0,1,new byte[92],true,81,1,990,328,5,3);
            await world.EnterTownAsync(owner,view,MakeProfile(id,"Eye"+id),default);
        }
        var routes=LocalOculusModule.Routes([],a.Catalog,world);
        async Task<string> Send(ushort opcode,byte[] body,int index=0)
            =>(await routes.Single(r=>r.Key.Opcode==opcode).Value.HandleAsync(
                new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode,10,false,body,[]),contexts[index],default)).Outcome;
        var normal=Convert.FromHexString("08000300000041424304000000000500000006000007");
        var request=LocalPartyCreatePackets.Read(normal);
        Check.True(LocalOculusModule.Normalize(request with {SemiRaidType=0,SemiRaidMode=2}) is {SemiRaidType:6,Capacity:1});
        Check.Equal("LocalOculusCreated",await Send(12,normal));
        Check.Equal("LocalOculusRejected",await Send(1736,[]));
        for(ushort i=1;i<4;i++)
        {
            await world.InviteAsync(a.Owner,new((ushort)(i+1),0,0,0,0),21,default);
            await world.AnswerAsync(players[i].Owner,new(1,0,false),22,default);
            Check.Equal(i+1,(await world.PartyOfAsync(a.Owner,default))!.Members.Count);
            await LocalOculusModule.JoinWaitingAsync(world,contexts[i],default);
            Check.Equal(a.Party.PartyId,players[i].Party.PartyId);
        }
        foreach(var f in players)
        {
            var change=await f.Owner.SubmitAsync(new LocalTownChangeCommand(81,2,700,260,5,81,1));
            Check.True(change.Outcome is LocalEntryOutcome {Status:LocalEntryStatus.OculusAreaChanged});
        }
        Check.Equal("LocalOculusRejected",await Send(1736,[],1));
        Check.Equal("LocalOculusStartArmed",await Send(1736,[]));
        Check.True(await LocalOculusModule.TeamCurrentAsync(world,contexts[0],default));
        Check.True((await a.Owner.SubmitAsync(new LocalPartyLeaveCommand(0))).Outcome is LocalPartyLeaveOutcome {Accepted:false});
        Check.Equal("LocalOculusFailed",await Send(1735,[]));
        foreach(var f in players)
        {
            Check.Equal(LocalOculusPhase.Failed,f.Party.Phase);
            Check.True((await f.Owner.SubmitAsync(new LocalPartyLeaveCommand(0))).Outcome is LocalPartyLeaveOutcome
                {Accepted:true,Channel.Position:{Town:81,Area:1}});
        }
        // Recreate the challenge with the same live group after a canceled start.
        Check.Equal("LocalOculusCreated",await Send(12,normal));
        foreach(var mate in contexts.Skip(1))await LocalOculusModule.JoinWaitingAsync(world,mate,default);
        foreach(var f in players)await f.Owner.SubmitAsync(new LocalTownChangeCommand(81,2,700,260,5,81,1));
        Check.Equal("LocalOculusStartArmed",await Send(1736,[]));
        const uint map=LocalOculusRewardRules.Normal;
        await a.Owner.SubmitAsync(new LocalDungeonSelectCommand(map));
        var enter=new LocalDungeonEnterCommand(map,true,0){Difficulty=4};
        var result=(LocalDungeonOutcome)(await a.Owner.SubmitAsync(enter)).Outcome!;
        Check.Equal(LocalDungeonStatus.EntryStarted,result.Result);
        var team=new LocalPartyEntry(result.Run,4,result.Run.PartyActors);
        foreach(var mate in contexts.Skip(1))
        {
            var follow=await LocalOculusModule.TeamFollower().Enter(team,mate,default);
            Check.True(follow is {Result:LocalDungeonStatus.EntryStarted});
            Check.Equal(result.Run.RunId,follow!.Run.RunId);Check.Equal(result.Run.Seed,follow.Run.Seed);
            Check.Equal(result.Run.ActorFirst,follow.Run.ActorFirst);
        }
        foreach(var f in players)
        {
            Check.Equal((ushort)30,f.Account.Selected!.Gameplay.Progression.Fatigue);
            var saved=await f.Store.ReadAssetsAsync(f.Account,default);
            Check.Equal((byte)1,LocalOculusEntryRules.Read(saved,f.Clock).WeeklyUsed);
            Check.True((await f.Owner.SubmitAsync(enter)).Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.EntryReplay});
            Check.Equal((ushort)30,f.Account.Selected.Gameplay.Progression.Fatigue);
            Check.True((await f.Owner.SubmitAsync(new LocalDungeonLoadedCommand())).Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.Loaded});
            await OculusSettlementTests.CompleteTeamRun(f);
        }
    }
}
