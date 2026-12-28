using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class LocalOculusModule
{
    // Some clients leave the ordinary party type / capacity in the guide request.
    // This conversion is used only inside CH63, and only for the selected mode's map.
    internal static LocalPartyCreateRequest Normalize(LocalPartyCreateRequest create)
    {
        if(create.Capacity is <1 or >4||create.SemiRaidType is not (0 or 6))return create;
        if((create.SemiRaidMode,create.Dungeon) is (2,0 or LocalOculusRewardRules.Guide)
            or (6,0 or LocalOculusRewardRules.Single))
            return create with {SemiRaidType=6,Capacity=1,Dungeon=0};
        if(create.SemiRaidMode==0&&create.Dungeon==LocalOculusRewardRules.Normal)
            return create with {SemiRaidType=6,Dungeon=0};
        return create;
    }

    // N9 comes from the world on join. Bind the same challenge to the invited
    // character before C36 checks that character's own admission to area 81/2.
    internal static async ValueTask JoinWaitingAsync(LocalPartyWorld world,RouteContext context,CancellationToken token)
    {
        var session=context.Session;
        if(session.Snapshot.Get<LocalChannelState>() is not {Kind:LocalChannelKind.Oculus,Ready:true,Position:{Town:81,Area:1}}
            ||await world.PartyOfAsync(session,token) is not {Settings:{SemiRaidType:6,SemiRaidMode:0}} view
            ||session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is not {} self||self.Id==view.LeaderActor)return;
        var (mates,_)=await world.MatesAsync(session,token);
        var leader=mates.Select(m=>m.Context.Session.Snapshot)
            .FirstOrDefault(s=>s.Get<LocalAccountSnapshot>()?.Selected?.Id==view.LeaderActor);
        if(leader?.Get<LocalOculusState>() is not {Mode:0,Phase:LocalOculusPhase.Recruiting} party
            ||party.PartyIndex!=view.Id||!party.Current(leader.Get<LocalAccountSnapshot>()!,leader.Get<LocalChannelState>()))return;
        await session.SubmitAsync(new LocalOculusCreateCommand(0,party.TitleStyleRaw,party.TitleBytes,party.OptionsRaw,true)
            {SharedChallenge=party.PartyId,SharedIndex=view.Id},token);
    }

    private static async ValueTask<RouteResult?> StartTeamAsync(LocalPartyWorld world,ILocalOculusCatalog catalog,
        WirePacket packet,RouteContext context,CancellationToken token)
    {
        if(await world.PartyOfAsync(context.Session,token) is not {Settings:{SemiRaidType:6,SemiRaidMode:0}} view)return null;
        async ValueTask<RouteResult> Reject(string reason)
        {
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,1736,packet.Sequence,
                LocalOculusPackets.CommandRejected()),token);
            await LocalSemiRaidParty.SayAsync(context,packet.Sequence,reason,token);
            return new("LocalOculusRejected",reason);
        }
        if(view.Members.Count!=4||context.Session.Snapshot.Get<LocalOculusState>() is not {Mode:0} party
            ||view.LeaderActor!=party.CharacterId||view.Id!=party.PartyIndex)
            return await Reject("洞察之眼普通模式需要四人，由队长开始。");
        var (mates,busy)=await world.MatesAsync(context.Session,token);
        var roster=view.Members.Select(m=>m.Actor).ToImmutableArray();
        if(busy is not null||mates.Count!=3)return await Reject("请等待全员进入洞察之眼等候区。");
        var players=mates.Select(m=>m.Context).Prepend(context).ToArray();
        var start=new LocalOculusStartCommand{SharedChallenge=party.PartyId,Roster=roster};
        foreach(var player in players)
        {
            var request=await player.Session.SubmitAsync(start with {CheckOnly=true},token);
            if(request.Outcome is not LocalOculusOutcome {Result:LocalOculusStatus.StartArmed or LocalOculusStatus.StartReplay})
                return await Reject("请确认四名队员已到等候区，且疲劳和入场次数足够。");
        }
        var results=new List<(RouteContext Player,LocalOculusOutcome Outcome)>();
        foreach(var player in players)
        {
            var request=await player.Session.SubmitAsync(start,token);
            if(request.Outcome is not LocalOculusOutcome {Result:LocalOculusStatus.StartArmed or LocalOculusStatus.StartReplay} result)
            {
                foreach(var (previous,armed) in results)
                    if(armed.Result==LocalOculusStatus.StartArmed)
                        await previous.Session.SubmitAsync(new LocalOculusFailCommand{ExpectedStartingPartyId=party.PartyId},token);
                return await Reject("队伍状态已变化，请重新确认。");
            }
            results.Add((player,result));
        }
        foreach(var (player,result) in results)
            await SendAsync(result,catalog,player,player==context?packet.Sequence:(ushort)0,player==context?packet.Opcode:null,token);
        return new("LocalOculus"+results[0].Outcome.Result);
    }

    internal static async ValueTask<bool> TeamCurrentAsync(LocalPartyWorld world,RouteContext context,CancellationToken token)
    {
        if(context.Session.Snapshot.Get<LocalOculusState>() is not {Mode:0,Phase:LocalOculusPhase.Starting} party)return true;
        if(await world.PartyOfAsync(context.Session,token) is not {Settings:{SemiRaidType:6,SemiRaidMode:0}} view
            ||view.LeaderActor!=party.CharacterId||view.Id!=party.PartyIndex||party.Members.Length!=4
            ||!party.Members.SequenceEqual(view.Members.Select(m=>m.Actor)))return false;
        var (mates,busy)=await world.MatesAsync(context.Session,token);
        return busy is null&&mates.Count==3&&mates.All(m=>m.Context.Session.Snapshot.Get<LocalOculusState>() is
            {Mode:0,Phase:LocalOculusPhase.Starting} p&&p.PartyId==party.PartyId&&p.Members.SequenceEqual(party.Members));
    }

    internal static LocalPartyWorld.PartyFollower TeamFollower()=>new(async(entry,mate,token)=>
    {
        var party=mate.Session.Snapshot.Get<LocalOculusState>();
        if(party is not {Mode:0,Phase:LocalOculusPhase.Starting}||entry.Count!=4||party.PartyId!=entry.Leader.RunId
            ||!entry.Actors.SetEquals(party.Members)||entry.Leader.Definition?.Id!=LocalOculusRewardRules.Normal)return null;
        if((await mate.Session.SubmitAsync(new LocalDungeonSelectCommand(LocalOculusRewardRules.Normal),token)).Outcome
            is not LocalDungeonOutcome {Result:LocalDungeonStatus.SelectorAcknowledged})return null;
        var command=new LocalDungeonEnterCommand(LocalOculusRewardRules.Normal,true,0){Difficulty=4};
        return (await mate.Session.SubmitAsync(command,token)).Outcome as LocalDungeonOutcome;
    },(outcome,mate,token)=>LocalDungeonFlow.SendFollowEntryAsync(outcome,mate,token));
}
