#nullable enable
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn110SocialReplayWireR125(Cn110SocialReplayStoreR125 store,Cn115TownPresence town)
{
    public async Task<string> Execute(GameConnectionState sender,Cn110SocialCommandR125 command,CancellationToken ct)
    {
        var senderOwner=sender.Session.ReadIdentity();
        if (senderOwner.Account is not long account || senderOwner.Character is not long character || !sender.Session.Owns(senderOwner))
            return "当前角色已切换。";
        var result=store.Execute(account,character,command);
        if (!result.Whisper || result.Delivered || !sender.Session.Owns(senderOwner)) return result.Notice;
        string deliveryOwner=Guid.NewGuid().ToString("N");
        int claim=store.ClaimWhisper(account,command.Request,result.Fingerprint,deliveryOwner);
        if (claim==0) return result.Notice;
        if (claim<0) return "另一连接正在投递这条私信，请稍后用相同请求号查询。";
        if (!store.MutualFriends(account,result.TargetAccount))
            return store.CancelWhisper(account,command.Request,result.Fingerprint,deliveryOwner,"好友关系已变化，未投递私信已取消。");
        var peer=town.FriendEndpoint(sender.Cn115ServerNo,result.TargetAccount);
        if (peer==null)
        {
            store.ReleaseWhisper(account,command.Request,result.Fingerprint,deliveryOwner);
            return "好友当前不在线；私信已保留，请用相同请求号重试。";
        }
        var (connection,target)=peer.Value;
        if (!connection.Session.Owns(target) || connection.Cn115ServerNo!=sender.Cn115ServerNo)
        {
            store.ReleaseWhisper(account,command.Request,result.Fingerprint,deliveryOwner);
            return "好友正在切换角色；私信已保留，请用相同请求号重试。";
        }
        try
        {
            await Cn110ClientPreferences.SendAsync(connection,target,0,488,Cn110RaidWave3.Notice(result.Payload),false,ct);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or System.Net.Sockets.SocketException)
        {
            store.ReleaseWhisper(account,command.Request,result.Fingerprint,deliveryOwner);
            return "连接中断；私信已保留，请用相同请求号重试。";
        }
        bool marked=store.MarkDelivered(account,command.Request,result.Fingerprint,deliveryOwner,target.Character!.Value);
        if (!sender.Session.Owns(senderOwner)) return marked ? "发送方角色已切换；投递结果已保存。" : "发送方角色已切换；投递确认待核对。";
        return marked ? result.Notice : "私信已写入连接，但确认保存失败；请勿更换请求号并稍后重试。";
    }
}
