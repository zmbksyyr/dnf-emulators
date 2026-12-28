using System.Text;

namespace Citris60.Server;

/// <summary>
/// 组队信息创建/修改、退队、踢人/移交队长及组队/交易/决斗场 P2P 邀请应答处理器
/// （1:1 对应 C++ handlers/party.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    private static bool ExactPartyBody(ReadOnlySpan<byte> body, int size)
    {
        if (size < 0 || body.Length < size)
            return false;
        if (body.Length != size && body.Length != ((size + 15) & ~15))
            return false;
        for (int i = size; i < body.Length; i++)
        {
            if (body[i] != 0)
                return false;
        }
        return true;
    }

    internal DispatchResult Handle_SET_PARTY_INFO(WireFrame frame)
    {
        byte error = 19;
        int options = 1;
        string name = string.Empty;
        ReadOnlySpan<byte> body = frame.Body;
        bool valid = !body.IsEmpty;

        if (valid && body[0] == 0)
        {
            valid = body.Length >= 5;
            uint length = valid ? BinaryHelpers.RdU32(body.Slice(1, 4)) : uint.MaxValue;
            valid = length <= 31 && body.Length >= 5 + (int)length;
            if (valid)
            {
                ReadOnlySpan<byte> rawName = body.Slice(5, (int)length);
                if (rawName.IndexOf((byte)0) >= 0)
                {
                    valid = false;
                }
                else
                {
                    options = 5 + (int)length;
                    name = ClientText.DecodeClientText(rawName, out string decoded)
                        ? decoded
                        : Encoding.Latin1.GetString(rawName);
                }
            }
        }

        if (character.selectedCharacterValid &&
            character.dungeon.activeDungeonId == 0 &&
            !character.dungeon.dungeonLoadingPending &&
            valid &&
            ExactPartyBody(body, options + 3))
        {
            error = services.Parties.SetInfo(
                services.Town,
                character.actorConnection,
                body[0],
                body[options],
                name);
        }

        character.party = services.Parties.Get(character.selectedActorId);
        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = frame.ProtocolId,
            Body = error != 0 ? [0, error] : RequestPackets.BuildCommandOk(),
        };
        byte[] bytes = new WireCodec(services.Config.Mode).EncodeServer(reply);
        DnfLog.Info(
            "server",
            $"Citris party set actor={character.selectedActorId} party={(character.party is not null ? character.party.Id : 0)} error={error}");
        if (!TcpServer.SendAll(client, bytes))
            return DispatchResult.Disconnect;

        return flushTownPresence() ? DispatchResult.Continue : DispatchResult.Disconnect;
    }

    internal DispatchResult Handle_LEAVE_PARTY(WireFrame frame)
    {
        byte error = character.dungeon.activeDungeonId != 0 ||
                     character.dungeon.dungeonLoadingPending ||
                     frame.Body.Length != 0
            ? (byte)19
            : services.Parties.Leave(services.Town, character.actorConnection);

        character.party = services.Parties.Get(character.selectedActorId);
        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = frame.ProtocolId,
            Body = error != 0 ? [0, error] : RequestPackets.BuildCommandOk(),
        };
        byte[] bytes = new WireCodec(services.Config.Mode).EncodeServer(reply);
        if (!TcpServer.SendAll(client, bytes))
            return DispatchResult.Disconnect;

        return flushTownPresence() ? DispatchResult.Continue : DispatchResult.Disconnect;
    }

    internal DispatchResult Handle_PARTY_MEMBER_CONTROL(WireFrame frame)
    {
        byte error = 19;
        if (character.selectedCharacterValid &&
            character.dungeon.activeDungeonId == 0 &&
            !character.dungeon.dungeonLoadingPending &&
            ExactPartyBody(frame.Body, 1))
        {
            error = services.Parties.ControlMember(
                services.Town,
                character.actorConnection,
                frame.Body[0],
                frame.ProtocolId == (ushort)ClientCommand.WALKOUT_PARTY);
        }

        character.party = services.Parties.Get(character.selectedActorId);
        DnfLog.Info(
            "server",
            $"Citris party control opcode={frame.ProtocolId} actor={character.selectedActorId} " +
            $"seat={(frame.Body.Length == 0 ? 255u : frame.Body[0])} error={error}");

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = frame.ProtocolId,
            Body = error != 0 ? [0, error] : RequestPackets.BuildCommandOk(),
        };
        byte[] bytes = new WireCodec(services.Config.Mode).EncodeServer(reply);
        if (!TcpServer.SendAll(client, bytes))
            return DispatchResult.Disconnect;

        return flushTownPresence() ? DispatchResult.Continue : DispatchResult.Disconnect;
    }

    internal DispatchResult Handle_PEER(WireFrame frame)
    {
        ReadOnlySpan<byte> body = frame.Body;
        byte type = body.Length > 2 ? body[2] : byte.MaxValue;
        bool invite = frame.ProtocolId == (ushort)ClientCommand.REQ_PEER;
        bool rejected = !invite && body.Length >= 8 && body[7] == 0x83 && ExactPartyBody(body, 8);
        byte error = 19;

        if (character.selectedCharacterValid &&
            character.dungeon.activeDungeonId == 0 &&
            !character.dungeon.dungeonLoadingPending &&
            (ExactPartyBody(body, 7) || rejected) &&
            type is >= 6 and <= 9)
        {
            ushort peer = BinaryHelpers.RdU16(body[..2]);
            uint arg = BinaryHelpers.RdU32(body.Slice(3, 4));

            if (invite)
            {
                byte enchError = services.Enchants.Invite(services, character.actorConnection, peer, type, arg);
                if (enchError != 0)
                {
                    var errReply = new WireFrame
                    {
                        Type = 1,
                        ProtocolId = frame.ProtocolId,
                        Body = [0, enchError, type],
                    };
                    byte[] errBytes = new WireCodec(services.Config.Mode).EncodeServer(errReply);
                    if (!TcpServer.SendAll(client, errBytes))
                        return DispatchResult.Disconnect;
                }
                return flushTownPresence() ? DispatchResult.Continue : DispatchResult.Disconnect;
            }
            else
            {
                bool accept = !rejected && arg != 0;
                byte enchError = accept
                    ? services.Enchants.Accept(services, character.actorConnection, peer, type)
                    : services.Enchants.Reject(services, character.actorConnection, peer, type);

                byte[] resBody;
                if (!accept)
                {
                    var buf = new ByteBuffer(4);
                    buf.U8(1);
                    buf.U16(peer);
                    buf.U8(0);
                    resBody = buf.Raw();
                }
                else if (enchError == 0)
                {
                    var buf = new ByteBuffer(4);
                    buf.U8(1);
                    buf.U16(peer);
                    buf.U8(type);
                    resBody = buf.Raw();
                }
                else
                {
                    resBody = [0, enchError, type];
                }

                var enchReply = new WireFrame
                {
                    Type = 1,
                    ProtocolId = frame.ProtocolId,
                    Body = resBody,
                };
                byte[] enchBytes = new WireCodec(services.Config.Mode).EncodeServer(enchReply);
                if (!TcpServer.SendAll(client, enchBytes))
                    return DispatchResult.Disconnect;

                return flushTownPresence() ? DispatchResult.Continue : DispatchResult.Disconnect;
            }
        }

        if (character.selectedCharacterValid &&
            character.dungeon.activeDungeonId == 0 &&
            !character.dungeon.dungeonLoadingPending &&
            (ExactPartyBody(body, 7) || rejected) &&
            type <= 2)
        {
            ushort peer = BinaryHelpers.RdU16(body[..2]);
            uint arg = BinaryHelpers.RdU32(body.Slice(3, 4));

            if (type == 2)
            {
                error = invite
                    ? services.Pvp.Invite(services, character.actorConnection, peer, arg)
                    : services.Pvp.ReplyInvitation(services, character.actorConnection, peer, rejected);
            }
            else if (rejected)
            {
                error = type == 0
                    ? services.Parties.Reject(services.Town, character.actorConnection, peer)
                    : services.Trades.Reject(services, character.actorConnection, peer);
            }
            else if (type == 0)
            {
                error = invite
                    ? services.Parties.Invite(services.Town, character.actorConnection, peer, arg)
                    : services.Parties.Accept(services.Town, character.actorConnection, peer);
            }
            else
            {
                error = invite
                    ? services.Trades.Invite(services, character.actorConnection, peer, arg)
                    : services.Trades.Accept(services, character.actorConnection, peer, arg);
            }
        }

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = frame.ProtocolId,
            Body = error != 0 ? [0, error, type] : RequestPackets.BuildCommandOk(),
        };

        if (error == 0 && rejected)
        {
            reply.Body = [0, 0, type];
        }
        else if (error == 0 && frame.ProtocolId == (ushort)ClientCommand.RES_PEER)
        {
            var result = new ByteBuffer(5);
            result.U8(1);
            result.U16(BinaryHelpers.RdU16(body[..2]));
            result.U8(type);
            if (type == 1)
                result.U8(0);
            reply.Body = result.Raw();
        }

        byte[] bytes = new WireCodec(services.Config.Mode).EncodeServer(reply);
        DnfLog.Info(
            "server",
            $"Citris peer opcode={frame.ProtocolId} actor={character.selectedActorId} type={type} rejected={(rejected ? 1u : 0u)} error={error}");
        if (!TcpServer.SendAll(client, bytes))
            return DispatchResult.Disconnect;

        if (character.selectedCharacterValid)
            character.party = services.Parties.Get(character.selectedActorId);

        return flushTownPresence() ? DispatchResult.Continue : DispatchResult.Disconnect;
    }
}
