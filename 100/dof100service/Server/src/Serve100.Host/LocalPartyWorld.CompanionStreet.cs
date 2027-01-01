using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalPartyWorld
{
    // Like CN115's town companions, identities belong to the receiving scene.
    // Keep idle candidates still while the selected actors follow the owner.
    private sealed record StreetRow(TownCompanion Member,ushort X,ushort Y);
    private sealed record StreetScene(uint Town,byte Area,byte Level,int Page,LocalCompanionPlacement.Spot[] Spots,StreetRow[] Rows);
    private static int[][] StreetPages=>LocalCompanionPlacement.Pages;
    private static string StreetTitle(int id)=>id switch
        {6=>"奶妈",22=>"奶爸",21=>"奶萝",1=>"红眼",3=>"大枪",_=>LocalCompanionRoster.Profile(id).Title};

    private static async ValueTask ClearStreetAsync(Peer owner,CancellationToken token)
    {
        owner.CompanionPrompt=null;
        if(owner.Street is not {} street)return;
        owner.Street=null;
        if(!owner.Closed&&street.Rows.Length!=0)
            await SendFramesAsync(owner,0,street.Rows.Select(r=>((byte)0,LocalPartyWorldPackets.ActorRemoveOpcode,
                ActorBody(r.Member.Actor))).ToArray(),token);
    }

    private async ValueTask RefreshStreetAsync(Peer owner,CancellationToken token)
    {
        var account=owner.Session.Snapshot.Get<LocalAccountSnapshot>();
        if(owner.StreetPage==0||!CompanionUsable(owner)||!CompanionChannel(owner.ChannelId)
            ||owner is {Town:38,Area:1}||owner.Town==LocalTownRules.GuildHall.Town
            ||account?.Selected is not {Gameplay.Initialized:true} c||c.Id!=owner.Actor)
        {
            await ClearStreetAsync(owner,token);
            return;
        }
        // 频道站位不写入角色存档，按当前可见场景读取地图，含引导、招募区、等候区及半团本。
        bool raid=CompanionRaidChannel(owner.ChannelId)||LocalChannelCatalog.IsOculus(owner.ChannelId)
            ||owner.ChannelId is LocalChannelCatalog.EvildomWarId or LocalChannelCatalog.ExileId
                or LocalChannelCatalog.BlackCrowId or LocalChannelCatalog.NormalFiendwarId or 72
            // 普通频道也有安徒恩、卢克、普雷普通和双子团本的等候地图。只摆人，不开放入口。
            ||(owner.Town,owner.Area) is (19,2) or (32,2 or 4) or (118,0) or (15,0 or 1);
        var town=checked((ushort)owner.Town);
        var layout=_companionRoutes?.Layout(town,owner.Area,c)??LocalTownLayout.Empty;
        bool gate=raid||PrivateCompanionChannel(owner.ChannelId)||!layout.Entrances.IsEmpty||_companionRoutes?.DungeonGate(town,owner.Area)!=null
            ||LocalSemiRaidLobbyModule.Recruiting(owner.ChannelId) is {} point&&point.Town==owner.Town;
        if(!gate&&!PublicArea(owner)){await ClearStreetAsync(owner,token);return;}
        byte level=(byte)LocalCompanionRoster.LevelFor(c.Level);
        if(owner.Street is {} previous&&(previous.Town!=owner.Town||previous.Area!=owner.Area
            ||previous.Page!=owner.StreetPage||previous.Level!=level))
            await ClearStreetAsync(owner,token);
        var old=owner.Street;
        // 区域 1 可从两侧门进入。直接按门边来包展开会把人排到墙外。
        // 中心点按本版 MAP 的 [virtual movable area] 和下方六个偏移共同核对。
        (ushort X,ushort Y) anchor=(owner.ChannelId,owner.Area) switch
        {
            (LocalChannelCatalog.FiendwarId,1)=>((ushort)600,(ushort)390),
            (LocalChannelCatalog.PreyId,1)=>((ushort)1165,(ushort)268),
            (LocalChannelCatalog.SirocoId or LocalChannelCatalog.SirocoGuideId,1)=>((ushort)515,(ushort)274),
            (LocalChannelCatalog.OzmaGroupId or LocalChannelCatalog.OzmaId,1)=>((ushort)420,(ushort)290),
            _=>(owner.X,owner.Y)
        };
        var spots=old?.Spots??LocalCompanionPlacement.Plan(layout,raid,gate,owner.StreetPage,anchor.X,anchor.Y,Random.Shared);
        var rows=new List<StreetRow>(spots.Length);
        var frames=new List<(byte Class,ushort Opcode,byte[] Body)>();
        foreach(var (id,x,y) in spots)
        {
            if(owner.CompanionTown?.Members.Any(m=>m.Id==id)==true)continue;
            if(old?.Rows.FirstOrDefault(r=>r.Member.Id==id) is {} kept&&!CompanionNumberTaken(owner,account,kept.Member.Actor))
            {
                rows.Add(kept);
                continue;
            }
            // Never let an old click select the next recruit that took its place.
            ushort actor;
            do
            {
                if(owner.NextStreetActor==0)owner.NextStreetActor=0xefff;
                actor=owner.NextStreetActor--;
            }while(CompanionNumberTaken(owner,account,actor)||old?.Rows.Any(r=>r.Member.Actor==actor)==true
                ||rows.Any(r=>r.Member.Actor==actor));
            string title=StreetTitle(id);
            string name=!gate?"AI"+title:title.Length<=3?"可邀请·"+title:"可邀"+title;
            var member=new TownCompanion(id,actor,name);
            rows.Add(new(member,x,y));
            AddCompanionFrames(frames,owner,member,level,x,y);
        }
        if(old!=null)
            foreach(var gone in old.Rows.Except(rows))
                frames.Insert(0,(0,LocalPartyWorldPackets.ActorRemoveOpcode,ActorBody(gone.Member.Actor)));
        if(frames.Count==0||await SendFramesAsync(owner,0,frames,token))
        {
            owner.Street=new(owner.Town,owner.Area,level,owner.StreetPage,spots,[..rows]);
            if(gate&&old==null&&rows.Count>0)
                await CompanionNoticeAsync(owner,[CompanionRaidChannel(owner.ChannelId)
                    ?"点“可邀”角色邀请随行。菜单没有邀请选项时，5 秒内再点同一人。"
                    :LocalCompanionTeam.Available?"副本门口可直接补人。点击带“可邀”的角色，选择邀请组队。"
                    :"点击带“可邀”的角色可邀请城镇随行，当前不进副本。"],token);
        }
    }

    // Both the menu and C17 use the same party snapshot. Submit after releasing _gate.
    private LocalCompanionSettingsCommand? CompanionEdit(Peer peer,LocalCompanionAction action,int id)
    {
        peer.CompanionPrompt=null;
        var party=PartyOfCore(peer);
        if(party!=null&&party.Leader!=peer.Id)return null;
        return new(peer.Actor,action,Id:id,Seats:4-(party?.Members.Count()??1))
            {Following=peer.CompanionTown is {} walk?[..walk.Members.Select(m=>m.Id)]:[]};
    }

    // C10/15 opens the player menu, C10/0 invites, C10/10 is the raid variant.
    // Real actors go through their own invitation handlers unchanged.
    internal async ValueTask<bool> TryCompanionInviteAsync(GameSession session,LocalPartyWorldPackets.PeerRequest request,
        ushort sequence,CancellationToken token)
    {
        LocalCompanionSettingsCommand? edit;
        TownCompanion member;
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer)||!CompanionUsable(peer))return false;
            var pending=peer.CompanionPrompt;
            peer.CompanionPrompt=null;
            if(_byActor.ContainsKey(request.Target))return false;
            var candidate=peer.Street?.Rows.FirstOrDefault(r=>r.Member.Actor==request.Target)?.Member;
            var target=candidate??peer.CompanionTown?.Members.FirstOrDefault(m=>m.Actor==request.Target);
            if(target==null)return false;
            member=target;
            if(request.Mode==15)
            {
                await ReplyAsync(peer,10,sequence,LocalPartyWorldPackets.CommandAccepted(),token);
                // 攻坚菜单可能缺少邀请按钮。已有队伍栏时，点随行者只打开菜单。
                bool raid=CompanionRaidChannel(peer.ChannelId);
                bool canDismiss=raid&&candidate==null&&peer.CompanionParty==null&&
                    peer.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Gameplay.Companions is {Enabled:true} saved
                    &&saved.Members.Contains(member.Id);
                long now=_clock.GetTimestamp();
                bool repeat=pending is {} last&&last.Actor==member.Actor&&_clock.GetElapsedTime(last.At,now)<TimeSpan.FromSeconds(5);
                if(!raid||candidate==null&&!canDismiss||!repeat||pending?.Sequence==sequence)
                {
                    await SendFramesAsync(peer,sequence,[(0,LocalPartyWorldPackets.InviteNoticeOpcode,
                        LocalPartyWorldPackets.MenuNotice(member.Actor,request.Value0,candidate==null?peer.CompanionParty:null))],token);
                    if(raid)
                    {
                        if(candidate!=null||canDismiss)peer.CompanionPrompt=repeat?pending:(member.Actor,sequence,now);
                        await CompanionNoticeAsync(peer,[candidate!=null
                            ?$"5 秒内再点一次即可邀请{StreetTitle(member.Id)}。"
                            :peer.CompanionParty!=null?$"{member.Name} 已随行，可在队伍栏右键移出。"
                            :canDismiss?$"5 秒内再点一次可请离 {member.Name}。"
                            :$"{member.Name} 已随行。"],token);
                    }
                    return true;
                }
            }
            else if(request.Mode!=0&&!(request.Mode==10&&CompanionRaidChannel(peer.ChannelId)))return false;
            edit=CompanionEdit(peer,candidate!=null?LocalCompanionAction.Invite:LocalCompanionAction.Dismiss,member.Id);
            if(edit==null)
            {
                if(request.Mode!=15)await ReplyAsync(peer,10,sequence,LocalPartyWorldPackets.PeerRejected(19,request.Mode),token);
                await CompanionNoticeAsync(peer,["请由当前小队队长邀请智能队友。"],token);
                return true;
            }
        }
        finally{_gate.Release();}

        // The settings command and its SQLite commit must not hold the world lock.
        var result=await session.SubmitAsync(edit,token);
        var outcome=result.Outcome as LocalGameplayOutcome;
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer)||peer.Actor!=edit.Character||!CompanionUsable(peer))return true;
            bool ok=outcome?.Result==LocalGameplayStatus.Accepted;
            if(request.Mode!=15)await ReplyAsync(peer,10,sequence,ok?LocalPartyWorldPackets.CommandAccepted():
                LocalPartyWorldPackets.PeerRejected(19,request.Mode),token);
            await RefreshCompanionTownAsync(peer,token);
            var line=ok?(edit.Action==LocalCompanionAction.Invite
                ?peer.CompanionParty!=null?$"{StreetTitle(member.Id)}已加入队伍，可在队伍栏右键移出。"
                    :$"{StreetTitle(member.Id)}已随行，真人优先占用队伍位置。"
                :$"已请离 {member.Name}。"):outcome?.Reason??"暂时无法调整智能队友。";
            if(ok&&edit.Action==LocalCompanionAction.Invite&&!LocalCompanionTeam.Available)
                line+="仅在城镇和营地随行，不进入副本。";
            await CompanionNoticeAsync(peer,[line],token);
            return true;
        }
        finally{_gate.Release();}
    }
}
