using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalPartyWorld
{
    internal async ValueTask<byte[]?> FollowChannelAsync(GameSession session,ILocalSocialStore store,
        byte region,string name,CancellationToken token)
    {
        if(session.Snapshot.Get<LocalAccountSnapshot>() is not {Selected:{} actor} account
            ||!LocalEntryRules.Owns(account,session.Id,session.Account))return null;
        var blockedBy=await store.BlockedByAsync(actor.Id,token);
        var blocked=await store.ListBlockedAsync(actor.Id,token);
        await _gate.WaitAsync(token);
        try
        {
            if(FindActor(actor.Id) is not {} viewer||viewer.Session!=session||!Online(viewer))return null;
            var target=_peers.Values.FirstOrDefault(p=>p!=viewer&&Online(p)&&string.Equals(p.Name,name,StringComparison.OrdinalIgnoreCase));
            if(target is null||blockedBy.Contains(target.Actor)||blocked.Any(b=>b.Account==target.Account))return null;
            return LocalFriendPackets.ChannelFound(region,EncodeName(target.Name),target.Group,target.Channel);
        }
        finally{_gate.Release();}
    }

    private bool FriendRosterPeer(Peer viewer,Peer subject)=>viewer.FriendRoster.Contains(subject.Id)
        &&viewer.ChannelId==subject.ChannelId&&Usable(viewer)&&Usable(subject);

    // N273/N274、N1364 都不带可操作的角色编号。两种好友共用同一份远端角色资料。
    // 玩家进图时只保留关系，C35 回城后由场景同步重新登记。没有同屏前不发坐标。
    internal async ValueTask RefreshFriendRosterAsync(ushort owner,ILocalSocialStore store,CancellationToken token,
        IReadOnlyList<LocalSocialCharacter>? contacts=null,LocalAccountFriendView? book=null,
        IReadOnlyList<ushort>? owners=null)
    {
        contacts??=await store.ListAsync(owner,LocalSocialKind.Friend,token);
        book??=await store.ReadAccountFriendsAsync(owner,false,token);
        var friends=contacts.Select(c=>c.Id).ToHashSet();
        // 上线时只读本人的两份名单和反向索引。冒险团好友是双向的，申请中不授予身份。
        var viewers=owners?.ToHashSet();
        if(book is not null)
            foreach(var row in book.Rows.Where(r=>r.Contact.State==LocalAccountFriendState.Friend))
            {
                friends.Add(row.Character.Id);
                viewers?.Add(row.Character.Id);
            }
        bool checkBlocks=friends.Count>0||viewers is {Count:>0};
        IReadOnlyList<ushort> blockedBy=checkBlocks?await store.BlockedByAsync(owner,token):[];
        IReadOnlyList<LocalBlockedAccount> blocked=checkBlocks?await store.ListBlockedAsync(owner,token):[];
        await _gate.WaitAsync(token);
        try
        {
            if(FindActor(owner) is not {} viewer||!Online(viewer))return;
            var visible=new HashSet<Guid>();
            bool Eligible(Peer p)=>p!=viewer&&p.ChannelId==viewer.ChannelId&&Online(p)&&!blockedBy.Contains(p.Actor)
                &&!blocked.Any(b=>b.Account==p.Account);
            foreach(ushort friend in friends)
            {
                if(FindActor(friend) is not {} subject||!Eligible(subject))continue;
                visible.Add(subject.Id);
                if(Usable(viewer)&&Usable(subject))await RegisterRemoteActorAsync(viewer,subject,token);
            }
            foreach(var id in viewer.FriendRoster.Except(visible).ToArray())
            {
                if(!_peers.TryGetValue(id,out var subject)||SameScene(viewer,subject)||SameParty(viewer,subject)
                    ||GuildRosterPeer(viewer,subject))continue;
                if(viewer.Known.Remove(id,out var known))
                    await SendFramesAsync(viewer,0,[(0,LocalPartyWorldPackets.ActorRemoveOpcode,ActorBody(known.Actor))],token);
            }
            viewer.FriendRoster.Clear();
            viewer.FriendRoster.UnionWith(visible);
            if(viewers is not null)
                foreach(ushort id in viewers)
                    if(FindActor(id) is {} watching&&Eligible(watching))
                    {
                        watching.FriendRoster.Add(viewer.Id);
                        if(FriendRosterPeer(watching,viewer))await RegisterRemoteActorAsync(watching,viewer,token);
                    }
        }
        finally{_gate.Release();}
    }
}
