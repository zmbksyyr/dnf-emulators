#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

// Use a selected session, independent of the public town-projection visibility radius.
public sealed partial class Cn115TownPresence
{
    internal (GameConnectionState Connection, LogicalSession.IdentityStamp Owner)? FriendEndpoint(byte server, long account)
    {
        GameConnectionState[] matches;
        lock (registryGate)
            matches = projections.Values.Select(p => p.Connection).Where(c => c.Session.AccountId == account).ToArray();
        (GameConnectionState Connection, LogicalSession.IdentityStamp Owner)? found = null;
        foreach (var c in matches)
        {
            var stamp = c.Session.ReadIdentity();
            if (stamp.Account != account || stamp.Character == null || c.Cn115ServerNo != server ||
                !c.Session.Owns(stamp) || c.Disconnected.IsCancellationRequested || c.StreamBroken ||
                c.Cn115KeyMaterial is not {Length:334}) continue;
            if (found.HasValue) return null;
            found = (c,stamp);
        }
        return found;
    }
}

public sealed class Cn110FriendWireR27(Cn110FriendsR27 friends, Cn115TownPresence town)
{
    public Cn110ChronicleR32? Chronicle { get; set; }
    // R1200 persists mutation and delivery replay; no connection-local sequence cache remains.

    public async Task<string> Execute(GameConnectionState sender, Cn110FriendCommand cmd, ushort sequence, CancellationToken ct)
    {
        var owner = sender.Session.ReadIdentity();
        if (owner.Account is not long account || owner.Character is not long character || !sender.Session.Owns(owner))
            return "当前角色已切换。";
        if (cmd.Verb is "chron" or "chapter" or "chron-help")
            return Chronicle?.Browse(account, character, cmd) ?? "当前频道无编年史资源。";
        byte server = sender.Cn115ServerNo;
        if (cmd.Verb == "look")
        {
            if (cmd.Peer is < 1 or > ushort.MaxValue) return "角色号无效。";
            ushort actor=(ushort)cmd.Peer;
            if (town.VisibleAccount(sender,actor) is not long targetAccount)
                return "目标角色不在当前可见区域。";
            string profile=friends.PublicCharacter(targetAccount,actor,cmd.Text);
            return sender.Session.Owns(owner) && town.VisibleAccount(sender,actor)==targetAccount
                ? profile : "目标角色已离开。";
        }
        if (cmd.Verb is "on" or "off" or "busy" or "away" or "here" or "rep" or "clear")
            return friends.ExecuteProfileR147(account, character, cmd, owner.Authentication, owner.Selection, sequence).Notice;
        // R1200 accepts an exact retry on the same sequence; the R130 stable key
        // rejects a different body while the live IdentityStamp gates the executing connection.
        string operationR1200 = Cn110FriendsR27.RequiresDurableReceiptR1200(cmd)
            ? Cn110EconomicWireReplayR130.Resolve(account, character, "friend-command", sequence,
                Cn110FriendsR27.StableRequestR1200(cmd))
            : "";
        var result = friends.Execute(account,character,cmd,operationR1200,owner.Authentication,owner.Selection,sequence,
            id => town.FriendEndpoint(server,id).HasValue,
            (id,role) => town.FriendEndpoint(server,id) is {} peerState && peerState.Owner.Character==role &&
                peerState.Connection.Session.Owns(peerState.Owner) ? peerState.Connection.Cn115ChannelNo : null);
        if (result.Whisper == null) return result.Notice;
        var peer = town.FriendEndpoint(server,cmd.Peer);
        if (peer == null || !sender.Session.Owns(owner)) return "好友当前不在线或正在切换角色。";
        var (connection, target) = peer.Value;
        if (!connection.Session.Owns(target) || connection.Cn115ServerNo!=server)
            return "好友正在切换角色。";
        try
        {
            await Cn110ClientPreferences.SendAsync(connection,target,0,488,Cn110RaidWave3.Notice(result.Whisper),false,ct);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or System.Net.Sockets.SocketException)
        { return "连接已中断，私信未确认送达。"; }
        if (!sender.Session.Owns(owner)) return "发送连接已切换，私信确认保留。";
        friends.ConfirmFriendDeliveryR1200(account, character, operationR1200, cmd);
        return result.Notice;
    }
}
