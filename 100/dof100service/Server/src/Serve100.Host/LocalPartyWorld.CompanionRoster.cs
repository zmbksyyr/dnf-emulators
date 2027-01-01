using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalPartyWorld
{
    // FreshRoot GameServer.CompanionRoster：仅主人收到城镇名册。没有 Peer、N11、
    // 中继或攻坚席位，副本人数、资格和结算仍按真人名单计算。
    private static byte[] CompanionRosterBody(Peer owner,ushort number,CompanionWalk walk)
    {
        var rows=new List<LocalPartyPackets.RosterMember>{new(0,owner.Actor)};
        foreach(var member in walk.Members)rows.Add(new((byte)rows.Count,member.Actor));
        return LocalPartyPackets.Roster(number,owner.Group,owner.Channel,new(0,0,4,0,0,0),rows,0);
    }

    private static byte[] CompanionVitals(Peer owner,CompanionWalk walk)
    {
        var rows=new List<LocalPartyVitalRow>{new(owner.Actor,100,0,0,0)};
        foreach(var member in walk.Members)rows.Add(new(member.Actor,100,0,(byte)rows.Count,0));
        return LocalPartyWorldPackets.Vitals(rows);
    }

    private static async ValueTask HideCompanionRosterAsync(Peer owner,CancellationToken token)
    {
        if(owner.CompanionParty is not {} number)return;
        owner.CompanionParty=null;
        if(!owner.Closed)
            await SendFramesAsync(owner,0,[(0,LocalPartyWorldPackets.RosterOpcode,
                LocalPartyPackets.Remove(number,owner.Group,owner.Channel))],token);
    }

    private async ValueTask RefreshCompanionRosterAsync(Peer owner,CancellationToken token,bool directoryReset=false)
    {
        if(owner.CompanionTown is not {} walk||owner.PartyId!=null
            ||!OrdinaryTown(owner.ChannelId)&&!CompanionRaidChannel(owner.ChannelId)
            ||owner.Session.Snapshot.Get<LocalRaidState>() is {Key:>0}
            ||owner.Session.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle})
        {
            await HideCompanionRosterAsync(owner,token);
            return;
        }
        // 目录快照会隐藏所有未列出的队伍。只为本人补增量 N9，不能放进公开招募列表。
        if(owner.CompanionParty is {} current&&!_parties.ContainsKey(current))
        {
            if(directoryReset)await SendFramesAsync(owner,0,[(0,LocalPartyWorldPackets.RosterOpcode,
                CompanionRosterBody(owner,current,walk))],token);
            return;
        }
        ushort number=9998;
        while(number>0&&(_parties.ContainsKey(number)||_byActor.ContainsKey(number)))number--;
        if(number==0)return;
        if(await SendFramesAsync(owner,0,[
            (0,LocalPartyWorldPackets.RosterOpcode,CompanionRosterBody(owner,number,walk)),
            (0,LocalPartyWorldPackets.LeaderNoticeOpcode,LocalPartyWorldPackets.LeaderSlot(0)),
            (0,LocalPartyWorldPackets.VitalsNoticeOpcode,CompanionVitals(owner,walk))],token))
            owner.CompanionParty=number;
    }

    internal ValueTask<bool> TryLeaveCompanionsAsync(GameSession session,uint value,ushort sequence,CancellationToken token)
        =>TryManageCompanionsAsync(session,null,value,sequence,token);

    // C13 是主人离队，C14 的一个字节是当前 N9 槽位。只编辑自己看到的临时队伍。
    private async ValueTask<bool> TryManageCompanionsAsync(GameSession session,byte? slot,uint value,ushort sequence,CancellationToken token)
    {
        ushort opcode=slot.HasValue?LocalPartyWorldPackets.KickOpcode:(ushort)13;
        LocalCompanionSettingsCommand edit;
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var owner)||owner.CompanionParty==null||owner.PartyId!=null
                ||owner.CompanionTown is not {} walk)return false;
            if(!CompanionUsable(owner)||value>1||slot==0||slot>walk.Members.Length
                ||owner.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is not {} actor)
            {
                await ReplyAsync(owner,opcode,sequence,LocalPartyWorldPackets.CommandRejected(),token);
                return true;
            }
            if(slot is not {} seat)edit=new(actor.Id,LocalCompanionAction.Disable);
            else
            {
                int id=walk.Members[seat-1].Id;
                // 自动补位时按剩余可见席位转为手选，避免踢出的职业立刻被补回。
                if(LocalCompanionSettings.For(actor).IsAutomatic)
                {
                    var kept=walk.Members.Where(m=>m.Id!=id).Select(m=>m.Id).ToArray();
                    edit=kept.Length==0?new(actor.Id,LocalCompanionAction.Disable)
                        :new(actor.Id,LocalCompanionAction.Set,[..kept]);
                }
                else edit=new(actor.Id,LocalCompanionAction.Dismiss,Id:id);
            }
        }
        finally{_gate.Release();}

        var result=await session.SubmitAsync(edit,token);
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var owner)||owner.Actor!=edit.Character||owner.Closed)return true;
            bool ok=result.Outcome is LocalGameplayOutcome {Result:LocalGameplayStatus.Accepted};
            await ReplyAsync(owner,opcode,sequence,ok?LocalPartyWorldPackets.CommandAccepted():LocalPartyWorldPackets.CommandRejected(),token);
            if(ok)await RefreshCompanionTownAsync(owner,token);
            return true;
        }
        finally{_gate.Release();}
    }
}
