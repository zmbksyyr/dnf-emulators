namespace Citris60.Server;

/// <summary>
/// PVP 决斗场命令统一分发入口处理器
/// （1:1 对应 C++ handlers/pvp.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    /// <summary>
    /// PVP_TIME_OUT(59)。对照原版 A12：不在决斗频道时回 [0, 19]。
    /// 决斗频道里的超时结算还没有对照数据，暂时保持静默（与改动前一致）。
    /// </summary>
    internal DispatchResult Handle_PVP_TIME_OUT(WireFrame frame)
    {
        byte channelType = services.Channels.ChannelType(channelId);
        bool pvpChannel = (channelType >= 4 && channelType <= 10) || channelType == 13 || services.Config.PvpAnyChannel;
        if (pvpChannel)
            return DispatchResult.Continue;

        var reply = new WireFrame { Type = 1, ProtocolId = frame.ProtocolId, Body = [0, 19] };
        return services.Town.Send(character.actorConnection, reply) ? DispatchResult.Continue : DispatchResult.Disconnect;
    }

    internal DispatchResult Handle_PVP(WireFrame frame)
    {
        byte error = 19;
        byte channelType = services.Channels.ChannelType(channelId);
        bool pvpChannel = (channelType >= 4 && channelType <= 10) || channelType == 13 || services.Config.PvpAnyChannel;

        if (pvpChannel &&
            character.selectedCharacterValid &&
            character.characterLease is not null &&
            character.characterLease.IsActive &&
            character.areaInitialized &&
            character.dungeon.activeDungeonId == 0 &&
            !character.dungeon.dungeonLoadingPending)
        {
            PvpRegistry rooms = services.Pvp;
            TownPresence.Connection? player = character.actorConnection;

            switch ((ClientCommand)frame.ProtocolId)
            {
                case ClientCommand.QUICK_JOIN_ROOM:
                    if (WorldAndPvpPackets.PvpBodySize(frame.Body, 1) && frame.Body[0] == 0 && closeDisjointShop())
                        error = rooms.QuickJoin(services, player);
                    break;

                case ClientCommand.MAKE_PVP_ROOM:
                    if (WorldAndPvpPackets.ReadPvpCreate(frame.Body, out PvpCreateRequest request) && closeDisjointShop())
                        error = rooms.Create(services, player, request);
                    break;

                case ClientCommand.ENTER_PVP_ROOM:
                    if (WorldAndPvpPackets.ReadPvpJoin(frame.Body, out ushort room, out string password) && closeDisjointShop())
                        error = rooms.Join(services, player, room, password);
                    break;

                case ClientCommand.SET_PVP_SEAT_STATE:
                    if (WorldAndPvpPackets.PvpBodySize(frame.Body, 2))
                        error = rooms.SetSeat(services, player, frame.Body[0], frame.Body[1]);
                    break;

                case ClientCommand.SET_PVP_READY_STATE:
                    if (WorldAndPvpPackets.PvpBodySize(frame.Body, 1) && frame.Body[0] <= 1)
                        error = rooms.Ready(services, player, frame.Body[0] != 0);
                    break;

                case ClientCommand.SET_PVP_TEAM_MODE:
                    if (WorldAndPvpPackets.PvpBodySize(frame.Body, 1) && frame.Body[0] <= 4)
                        error = rooms.SetMode(services, player, WorldAndPvpPackets.PvpServerMode(frame.Body[0]));
                    break;

                case ClientCommand.SET_PVP_MAP_INDEX:
                    if (WorldAndPvpPackets.PvpBodySize(frame.Body, 2))
                        error = rooms.SetMap(services, player, BinaryHelpers.RdU16(frame.Body.AsSpan(0, 2)));
                    break;

                case ClientCommand.DIE_PVP_CHARACTER:
                    if (WorldAndPvpPackets.PvpBodySize(frame.Body, 2))
                        error = rooms.Die(services, player, BinaryHelpers.RdU16(frame.Body.AsSpan(0, 2)));
                    break;

                case ClientCommand.RES_PVP_RANK:
                    error = rooms.Report(services, player, frame.Body);
                    break;

                case ClientCommand.END_PVP_RESULT:
                    if (frame.Body.Length == 0)
                        error = rooms.EndResult(services, player);
                    break;
            }
        }

        DnfLog.Info(
            "pvp",
            $"Citris command={frame.ProtocolId} actor={character.selectedActorId} channel={channelId} type={channelType} bytes={frame.Body.Length} error={error}");

        if (error != 0)
        {
            var reply = new WireFrame
            {
                Type = 1,
                ProtocolId = frame.ProtocolId,
                Body = [0, error],
            };
            if (!services.Town.Send(character.actorConnection, reply))
                return DispatchResult.Disconnect;
        }

        return flushTownPresence() ? DispatchResult.Continue : DispatchResult.Disconnect;
    }
}
