using System.Text;

namespace Citris60.Server;

/// <summary>
/// 好友增删、好友在线状态同步与账号黑名单变更处理器（对应 C++ handlers/friends.cpp、handlers/blacklist.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    internal DispatchResult Handle_FRIEND_CHANGE(WireFrame frame)
    {
        if (!HasValidSelectedCharacterLease())
            return DispatchResult.Continue;

        byte[] raw = frame.Body;
        uint length = raw.Length >= 4 ? BinaryHelpers.RdU32(raw.AsSpan(0, 4)) : 0u;
        long usedLong = 4L + length;
        byte error = 1;
        var entry = new FriendEntry();
        bool remove = frame.ProtocolId == (ushort)ClientCommand.REMOVE_FRIEND;

        if (length > 0 &&
            length < 30 &&
            usedLong <= raw.Length &&
            SocialSessionHelpers.ValidPaddedSize(raw, (int)usedLong))
        {
            ReadOnlySpan<byte> nameSpan = raw.AsSpan(4, (int)length);
            if (nameSpan.IndexOf((byte)0) < 0)
            {
                string rawName = Encoding.Latin1.GetString(nameSpan);
                error = services.Characters.ChangeFriend(
                    accountId,
                    character.selectedCharacter.CharacterId,
                    rawName,
                    remove,
                    out entry);
            }
        }

        var body = new ByteBuffer();
        body.U8(error != 0 ? (byte)0 : (byte)1);
        byte[] entryNameBytes = [];

        if (error != 0)
        {
            body.U8(error);
        }
        else
        {
            entryNameBytes = SocialSessionHelpers.EncodeWireBytes(entry.Name, 30);
            body.WireString(entryNameBytes);
            if (!remove)
            {
                TownPresence.Connection? peer = services.Town.FindOnlineCharacter(entry.CharacterId);
                byte peerChannel = byte.MaxValue;
                if (peer is not null &&
                    services.Town.Snapshot(peer, out TownPresenceState state, false) &&
                    state.CharacterId == entry.CharacterId)
                {
                    peerChannel = state.Channel;
                }

                body.U8((byte)entry.Level);
                body.U8(entry.Job);
                body.U8(entry.Grow);
                body.U32((uint)entry.CharacterId);
                body.U8(peerChannel);
                body.U8(peerChannel);
            }
        }

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = frame.ProtocolId,
            Body = body.Raw(),
        };

        if (error == 0 && !remove)
        {
            var removed = new ByteBuffer(5 + entryNameBytes.Length);
            removed.U8(1);
            removed.WireString(entryNameBytes);

            var unblock = new WireFrame
            {
                Type = 1,
                ProtocolId = (ushort)ClientCommand.DELETE_TO_BLACKLIST,
                Body = removed.Raw(),
            };

            foreach (CharacterRecord member in services.Characters.List(accountId))
            {
                services.Town.SendToCharacters([member.CharacterId], unblock);
                services.Town.MarkFriendsChanged(member.CharacterId);
            }
        }

        return services.Town.Send(character.actorConnection, reply) &&
               (error != 0 || syncFriends()) &&
               flushTownPresence()
            ? DispatchResult.Continue
            : DispatchResult.Disconnect;
    }

    internal bool syncFriends(bool initial = false)
    {
        var entries = new List<FriendEntry>();
        if (!services.Characters.ListFriends(character.selectedCharacter.CharacterId, entries))
            return false;

        var watched = new List<long>(entries.Count);
        foreach (FriendEntry entry in entries)
            watched.Add(entry.CharacterId);

        services.Town.WatchFriends(character.actorConnection, watched);

        var body = new ByteBuffer();
        body.U8((byte)entries.Count);

        foreach (FriendEntry entry in entries)
        {
            TownPresence.Connection? peer = services.Town.FindOnlineCharacter(entry.CharacterId);
            bool online = false;
            byte peerChannel = byte.MaxValue;
            if (peer is not null &&
                services.Town.Snapshot(peer, out TownPresenceState state, false) &&
                state.CharacterId == entry.CharacterId)
            {
                online = true;
                peerChannel = state.Channel;
            }
            byte[] nameBytes = SocialSessionHelpers.EncodeWireBytes(entry.Name, 30);

            if (!initial)
            {
                var status = new ByteBuffer(6 + nameBytes.Length);
                status.U8(peerChannel);
                status.WireString(nameBytes);
                status.U8(entry.BlocksOwner ? (byte)1 : (byte)0);

                var update = new WireFrame
                {
                    Type = 0,
                    ProtocolId = (ushort)(online ? 54 : 55),
                    Body = status.Raw(),
                };
                if (!services.Town.Send(character.actorConnection, update))
                    return false;
                continue;
            }

            body.U8(peerChannel);
            body.U8(entry.BlocksOwner ? (byte)1 : (byte)0);
            body.U8(online ? (byte)1 : (byte)0);

            int copyLen = Math.Min(nameBytes.Length, 29);
            if (copyLen > 0)
                body.Append(nameBytes, 0, copyLen);
            body.AppendZeros(30 - copyLen);

            body.U16(entry.Level);
            body.U8(entry.Job);
            body.U8(entry.Grow);
            body.U32((uint)entry.CharacterId);
            body.U8(peerChannel);
        }

        if (!initial)
            return true;

        var notice = new WireFrame
        {
            Type = 0,
            ProtocolId = (ushort)ServerNotification.FRIEND_LIST,
            Body = body.Raw(),
        };
        return services.Town.Send(character.actorConnection, notice);
    }

    internal DispatchResult Handle_BLACKLIST_CHANGE(WireFrame frame)
    {
        byte error = 76;
        byte[] nameBytes = [];
        uint length = frame.Body.Length >= 4 ? BinaryHelpers.RdU32(frame.Body.AsSpan(0, 4)) : uint.MaxValue;
        long sizeLong = 4L + length;
        bool remove = frame.ProtocolId == (ushort)ClientCommand.DELETE_TO_BLACKLIST;

        bool valid = length > 0 &&
                     length < 30 &&
                     sizeLong <= frame.Body.Length &&
                     SocialSessionHelpers.ValidPaddedSize(frame.Body, (int)sizeLong);

        if (valid)
        {
            ReadOnlySpan<byte> rawNameSpan = frame.Body.AsSpan(4, (int)length);
            nameBytes = rawNameSpan.ToArray();
            if (HasValidSelectedCharacterLease())
            {
                string rawName = Encoding.Latin1.GetString(rawNameSpan);
                error = services.Characters.UpdateBlacklist(
                    accountId,
                    character.selectedCharacter.CharacterId,
                    rawName,
                    remove);
                // s258：活动 29 —— 拉黑/解除后通知所有在线会话重新读取黑名单人数并刷角色面板
                if (error == 0)
                    EventStubbornRules.BumpBlacklistRevision();
            }
        }

        if (error == 0 && !remove)
        {
            var removed = new ByteBuffer(5 + nameBytes.Length);
            removed.U8(1);
            removed.WireString(nameBytes);

            var unfriend = new WireFrame
            {
                Type = 1,
                ProtocolId = (ushort)ClientCommand.REMOVE_FRIEND,
                Body = removed.Raw(),
            };
            foreach (CharacterRecord member in services.Characters.List(accountId))
                services.Town.SendToCharacters([member.CharacterId], unfriend);
        }

        if (error == 0)
        {
            foreach (CharacterRecord member in services.Characters.List(accountId))
                services.Town.MarkFriendsChanged(member.CharacterId);
        }

        var body = new ByteBuffer(6 + nameBytes.Length);
        body.U8(error != 0 ? (byte)0 : (byte)1);
        if (error != 0)
            body.U8(error);
        else
            body.WireString(nameBytes);

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = frame.ProtocolId,
            Body = body.Raw(),
        };
        byte[] encoded = new WireCodec(services.Config.Mode).EncodeServer(reply);
        DnfLog.Info("blacklist", $"account={accountId} character={character.selectedCharacter.CharacterId} opcode={frame.ProtocolId} error={error}");
        return TcpServer.SendAll(client, encoded) ? DispatchResult.Continue : DispatchResult.Disconnect;
    }
}
