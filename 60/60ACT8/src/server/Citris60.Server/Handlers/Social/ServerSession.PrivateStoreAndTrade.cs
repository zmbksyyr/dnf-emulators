namespace Citris60.Server;

/// <summary>
/// 个人商店（驴子摆摊）与面对面玩家交易命令处理器（对应 C++ handlers/private_store.cpp、handlers/peer_trade.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    internal DispatchResult Handle_PRIVATE_STORE(WireFrame frame)
    {
        if (!HasValidSelectedCharacterLease())
            return DispatchResult.Continue;

        byte error = 3;
        byte[] response = [];

        if (character.dungeon.activeDungeonId == 0 && !character.disjointShop.Open)
        {
            if (frame.ProtocolId == 85)
            {
                error = 57;
                if ((frame.Body.Length == 6 || frame.Body.Length == 16) &&
                    ItemScriptSectionHelpers.AllZero(frame.Body.AsSpan(6)))
                {
                    ushort slot = BinaryHelpers.RdU16(frame.Body.AsSpan(0, 2));
                    uint quantity = BinaryHelpers.RdU32(frame.Body.AsSpan(2, 4));
                    error = services.Stores.Buy(services, character.actorConnection, slot, quantity);
                }

                if (error == 0)
                    return flushTownPresence() ? DispatchResult.Continue : DispatchResult.Disconnect;
            }
            else if (frame.ProtocolId == 86)
            {
                error = services.Stores.Browse(services, character.actorConnection, frame.Body, out response);
            }
            else if (frame.ProtocolId == 87 && frame.Body.Length == 0)
            {
                services.Stores.LeaveBrowser(character.actorConnection);
                error = 0;
            }
            else if (frame.ProtocolId == 88)
            {
                services.Trades.Cancel(services, character.actorConnection);
                error = services.Stores.Create(services, character.actorConnection, frame.Body);
                if (error == 0)
                    return flushTownPresence() ? DispatchResult.Continue : DispatchResult.Disconnect;
            }
            else if (frame.ProtocolId == 89 && frame.Body.Length == 0)
            {
                error = services.Stores.Close(services, character.actorConnection, false) ? (byte)0 : (byte)3;
            }
            else if (frame.ProtocolId == 90)
            {
                error = services.Stores.Complete(services, character.actorConnection, frame.Body);
            }
        }

        if (error != 0)
            DnfLog.Warn("stall", $"request rejected character={character.selectedCharacter.CharacterId} opcode={frame.ProtocolId} error={error}");

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = frame.ProtocolId,
            Body = error != 0
                ? [0, error]
                : response.Length == 0
                    ? [1]
                    : response,
        };
        return services.Town.Send(character.actorConnection, reply) && flushTownPresence()
            ? DispatchResult.Continue
            : DispatchResult.Disconnect;
    }

    internal DispatchResult Handle_TRADE_MOVE(WireFrame frame)
    {
        byte[] replyBody = [];
        byte error = character.selectedCharacterValid &&
                     character.dungeon.activeDungeonId == 0 &&
                     !character.dungeon.dungeonLoadingPending
            ? services.Trades.Move(services, character.actorConnection, frame.Body, out replyBody)
            : (byte)23;

        if (error != 0)
        {
            byte fromSpace = frame.Body.Length == 0 ? (byte)0 : frame.Body[0];
            byte toSpace = frame.Body.Length > 11 ? frame.Body[11] : (byte)4;
            replyBody = [0, error, fromSpace, toSpace];
        }

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = frame.ProtocolId,
            Body = replyBody,
        };
        byte[] bytes = new WireCodec(services.Config.Mode).EncodeServer(reply);
        if (!TcpServer.SendAll(client, bytes))
            return DispatchResult.Disconnect;

        return flushTownPresence() ? DispatchResult.Continue : DispatchResult.Disconnect;
    }

    internal DispatchResult Handle_SET_TRADE_STATE(WireFrame frame)
    {
        bool valid = (frame.Body.Length == 1 || frame.Body.Length == 16) &&
                     ItemScriptSectionHelpers.AllZero(frame.Body.AsSpan(1));
        byte error = valid && character.selectedCharacterValid
            ? services.Trades.SetState(services, character.actorConnection, frame.Body[0])
            : (byte)1;

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = frame.ProtocolId,
            Body = error != 0 ? [0, error] : [1],
        };
        byte[] bytes = new WireCodec(services.Config.Mode).EncodeServer(reply);
        if (!TcpServer.SendAll(client, bytes))
            return DispatchResult.Disconnect;

        if (!flushTownPresence())
            return DispatchResult.Disconnect;

        return DispatchResult.Continue;
    }
}
