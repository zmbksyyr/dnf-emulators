using System.Text;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 好友系统：名单持久化在 <see cref="ILocalSocialStore"/>（按角色、单向），在线状态由
/// <see cref="LocalPartyWorld"/> 的在线 peer 实时判定。线格式见 <see cref="LocalFriendPackets"/>。
/// <list type="bullet">
/// <item>C290 添加：成功 ACK [01] + 0/273 子类型 1 单行（客户端提示已添加）；找不到/同账号/任一方屏蔽 ACK 失败 0x15；满 64 人失败 4；
/// 已在名单里按成功处理并整表刷新（客户端对 0x12 无提示）。</item>
/// <item>C291 删除：成功 ACK [01] + 0/273 子类型 2；不在名单 ACK 失败 0x15。</item>
/// <item>C1676 打开社交窗口与角色进入在线世界时：0/273 子类型 0 整表。</item>
/// <item>角色上线/下线：给把他加为好友的在线角色发 0/274（频道或 0）。</item>
/// </list>
/// </summary>
public sealed partial class LocalFriendService(LocalPartyWorld world,ILocalSocialStore store)
{
    private static readonly Encoding NameEncoding=CreateNameEncoding();
    private static Encoding CreateNameEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(54936,EncoderFallback.ReplacementFallback,DecoderFallback.ReplacementFallback);
    }
    private static byte Region=>LocalChannelInformationPackets.ServerGroup;

    private static byte[]? WireName(string name)
    {
        byte[] bytes=NameEncoding.GetBytes(name);
        return bytes.Length is >=1 and <=LocalFriendPackets.NameMaximumBytes?bytes:null;
    }

    private static LocalFriendPackets.FriendRow? Row(LocalSocialCharacter character,byte channel)
        =>WireName(character.Name) is {} name?new(Region,channel,name,character.Level,character.Job,character.GrowType):null;

    private async ValueTask<byte[]> ListBodyAsync(ushort owner,CancellationToken token,
        LocalAccountFriendView? book=null,IReadOnlyList<ushort>? owners=null)
    {
        var list=await store.ListAsync(owner,LocalSocialKind.Friend,token);
        await world.RefreshFriendRosterAsync(owner,store,token,list,book,owners);
        var online=await world.OnlineChannelsAsync(list.Select(c=>c.Id),token);
        var rows=list.Select(c=>Row(c,online.TryGetValue(c.Id,out byte ch)?ch:(byte)0)).OfType<LocalFriendPackets.FriendRow>().ToArray();
        return LocalFriendPackets.FriendList(rows);
    }

    public async ValueTask SendListAsync(RouteContext context,ushort owner,CancellationToken token)
        =>await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalFriendPackets.FriendListOpcode,0,
            await ListBodyAsync(owner,token)),token);

    private ValueTask Ack(RouteContext context,ushort opcode,ushort sequence,byte[] body,CancellationToken token)
        =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,opcode,sequence,body),token);

    public async ValueTask<(string Code,string Detail)> AddAsync(RouteContext context,ushort owner,string name,ushort sequence,CancellationToken token)
    {
        const ushort opcode=LocalSocialPackets.AddFriendOpcode;
        var target=await store.FindCharacterByNameAsync(name,token);
        if(target is null||target.Id==owner)
        {
            await Ack(context,opcode,sequence,LocalFriendPackets.Failure(LocalFriendPackets.FriendErrorNotFound),token);
            return ("LocalAddFriendNotFound",$"name={name}; self={target?.Id==owner}");
        }
        var outcome=await store.AddAsync(owner,LocalSocialKind.Friend,target.Id,ILocalSocialStore.MaximumFriends,token);
        switch(outcome)
        {
            case LocalSocialAddOutcome.Unavailable:
                await Ack(context,opcode,sequence,LocalFriendPackets.Failure(LocalFriendPackets.FriendErrorNotFound),token);
                return ("LocalAddFriendUnavailable",$"owner={owner}; target={target.Id}");
            case LocalSocialAddOutcome.Full:
                await Ack(context,opcode,sequence,LocalFriendPackets.Failure(LocalFriendPackets.FriendErrorFull),token);
                return ("LocalAddFriendFull",$"owner={owner}; target={target.Id}");
            case LocalSocialAddOutcome.AlreadyPresent:
                await Ack(context,opcode,sequence,[1],token);
                await SendListAsync(context,owner,token);
                return ("LocalAddFriendExisting",$"owner={owner}; target={target.Id}");
        }
        await Ack(context,opcode,sequence,[1],token);
        await world.RefreshFriendRosterAsync(owner,store,token);
        var online=await world.OnlineChannelsAsync([target.Id],token);
        if(Row(target,online.TryGetValue(target.Id,out byte ch)?ch:(byte)0) is {} row)
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalFriendPackets.FriendListOpcode,0,
                LocalFriendPackets.FriendAdded(row)),token);
        return ("LocalAddFriend",$"owner={owner}; target={target.Id}; name={target.Name}; online={online.ContainsKey(target.Id)}");
    }

    public async ValueTask<(string Code,string Detail)> DeleteAsync(RouteContext context,ushort owner,string name,ushort sequence,CancellationToken token)
    {
        const ushort opcode=LocalFriendPackets.DeleteFriendOpcode;
        var target=await store.FindCharacterByNameAsync(name,token);
        if(target is null||!await store.RemoveAsync(owner,LocalSocialKind.Friend,target.Id,token))
        {
            await Ack(context,opcode,sequence,LocalFriendPackets.Failure(LocalFriendPackets.FriendErrorNotFound),token);
            return ("LocalDeleteFriendNotFound",$"owner={owner}; name={name}");
        }
        await Ack(context,opcode,sequence,[1],token);
        await world.RefreshFriendRosterAsync(owner,store,token);
        if(WireName(target.Name) is {} wire)
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalFriendPackets.FriendListOpcode,0,
                LocalFriendPackets.FriendDeleted(Region,wire)),token);
        return ("LocalDeleteFriend",$"owner={owner}; target={target.Id}; name={target.Name}");
    }

    /// <summary>上线：先把自己的名单整表发给自己，再通知把他加为好友的在线角色；下线只通知后者。</summary>
    public async ValueTask OnPresenceAsync(ushort actor,string name,bool online,CancellationToken token)
    {
        bool current=(await world.OnlineChannelsAsync([actor],token)).TryGetValue(actor,out byte channel);
        if(current!=online)return;
        var owners=await store.OwnersOfAsync(actor,LocalSocialKind.Friend,token);
        var book=await store.ReadAccountFriendsAsync(actor,!online,token);
        if(online)
            await world.SendToActorAsync(actor,0,LocalFriendPackets.FriendListOpcode,await ListBodyAsync(actor,token,book,owners),token);
        if(book is not null)await AccountPresenceAsync(actor,online,book,token);
        if(owners.Count==0||WireName(name) is not {} wire)return;
        // 事件按序处理，但处理时角色可能已再次下线/上线；以当前在线状态为准，避免报错状态。
        current=(await world.OnlineChannelsAsync([actor],token)).TryGetValue(actor,out channel);
        if(current!=online)return;
        byte[] body=LocalFriendPackets.FriendPresence(channel,Region,wire);
        var viewers=await world.OnlineChannelsAsync(owners,token);
        foreach(var owner in viewers.Keys)
        {
            if(owner==actor)continue;
            await world.SendToActorAsync(owner,0,LocalFriendPackets.FriendPresenceOpcode,body,token);
        }
    }
}
