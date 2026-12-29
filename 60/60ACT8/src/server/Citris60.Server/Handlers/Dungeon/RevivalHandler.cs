namespace Citris60.Server;

/// <summary>
/// 地下城角色阵亡（DIE_CHARACTER）与复活币使用（USE_COIN）处理器
/// （对应 C++ handlers/revival.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    private static bool ValidFixedBody(byte[] body, int size)
    {
        int padded = (size + 15) & ~15;
        if (body.Length != size && body.Length != padded)
            return false;

        for (int i = size; i < body.Length; i++)
        {
            if (body[i] != 0)
                return false;
        }
        return true;
    }

    internal DispatchResult Handle_DIE_CHARACTER(WireFrame frame)
    {
        DungeonSessionState dungeon = character.dungeon;
        if (!character.selectedCharacterValid ||
            dungeon.activeDungeonId == 0 ||
            dungeon.dungeonLoadingPending ||
            dungeon.World().dungeonClearSent ||
            dungeon.characterDead ||
            !ValidFixedBody(frame.Body, 4))
        {
            return DispatchResult.Continue;
        }

#if !VANILLA
        // 2026-12-20 phase13 上帝模式 · 免疫伤害：致命伤不进入死亡状态，立即下发「存活(alive=1)」；
        // 客户端收到 CHANGE_CHARAC_LIVE(alive=1) 会走复活分支并把 HP/MP 回满（vtable +0x41c/+0x424 = 上限值）。
        if (services.Qol.IsGodImmune(character.selectedCharacter.CharacterId))
        {
            var godBody = new ByteBuffer(3);
            godBody.U16(character.selectedActorId);
            godBody.U8(1);
            var godNotice = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.CHANGE_CHARAC_LIVE,
                Body = godBody.Raw(),
            };
            DnfLog.Info("qol", $"god immune: lethal hit negated character={character.selectedCharacter.CharacterId} actor={character.selectedActorId}");
            return sendDungeonPacket(godNotice) ? DispatchResult.Continue : DispatchResult.Disconnect;
        }
#endif

        dungeon.characterDead = true;
        services.ResetConsumableCooldownsOnDeath(character.selectedCharacter.CharacterId);

        var body = new ByteBuffer(3);
        body.U16(character.selectedActorId);
        body.U8(0);

        var notice = new WireFrame
        {
            Type = 0,
            ProtocolId = (ushort)ServerNotification.CHANGE_CHARAC_LIVE,
            Body = body.Raw(),
        };

        if (!sendDungeonPacket(notice))
            return DispatchResult.Disconnect;

        ulong timeout = dungeon.towerFloor != 0 ? 5000UL : 10000UL;
        dungeon.deathReturnDeadline = TickMs() + timeout;

        if (dungeon.partyRun is not null)
        {
            int slot = partyRunSlot();
            if (slot < 0)
                return DispatchResult.Disconnect;

            dungeon.partyRun.Members[slot].Alive = false;
            bool allDead = true;
            foreach (PartyDungeonMember member in dungeon.partyRun.Members)
            {
                if (member.Active && member.Alive)
                {
                    allDead = false;
                    break;
                }
            }

            dungeon.partyRun.DeathDeadline = allDead ? dungeon.deathReturnDeadline : 0UL;
            dungeon.deathReturnDeadline = allDead ? dungeon.deathReturnDeadline : ulong.MaxValue;
        }

        DnfLog.Info(
            "server",
            $"Citris character death actor={character.selectedActorId} coordinates={BinaryHelpers.RdU16(frame.Body)},{BinaryHelpers.RdU16(frame.Body, 2)} timeout={timeout}");

        return DispatchResult.Continue;
    }

    internal DispatchResult Handle_USE_COIN(WireFrame frame)
    {
        DungeonSessionState dungeon = character.dungeon;
        if (!character.selectedCharacterValid || !ValidFixedBody(frame.Body, 2))
            return DispatchResult.Continue;

        ushort actor = BinaryHelpers.RdU16(frame.Body);
        PartyDungeonMember? target = null;
        if (dungeon.partyRun is not null)
        {
            foreach (PartyDungeonMember member in dungeon.partyRun.Members)
            {
                if (member.Active && member.Actor == actor)
                    target = member;
            }
        }

        bool targetDead = target is not null
            ? !target.Alive
            : (actor == character.selectedActorId && dungeon.characterDead);

        ulong deadline = dungeon.partyRun is not null ? dungeon.partyRun.DeathDeadline : dungeon.deathReturnDeadline;
        DungeonWorldState world = dungeon.World();

        bool valid = dungeon.activeDungeonId != 0 &&
                     !dungeon.dungeonLoadingPending &&
                     targetDead &&
                     !world.dungeonClearSent &&
                     (dungeon.partyRun is null || (!dungeon.partyRun.Loading && !dungeon.partyRun.Returning && target is not null)) &&
                     dungeon.RevivalAllowed() &&
                     (deadline == 0 || TickMs() < deadline);

        uint remaining = 0;
        bool revived = valid && services.Characters.ConsumeRevivalCoin(
            accountId,
            character.selectedCharacter.CharacterId,
            out remaining);

        var codec = new WireCodec(services.Config.Mode);
        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = (ushort)ClientCommand.USE_COIN,
        };

        if (!revived)
        {
            reply.Body = [0, (byte)(dungeon.RevivalAllowed() ? 19 : 22)];
        }
        else
        {
            if (world.RevivalsUsed < uint.MaxValue)
                world.RevivalsUsed++;
            if (dungeon.CharacterRevivalsUsed < uint.MaxValue)
                dungeon.CharacterRevivalsUsed++;

            services.ResetConsumableCooldownsOnDeath(target is not null ? target.Character : character.selectedCharacter.CharacterId);

            if (target is not null)
            {
                target.Alive = true;
                dungeon.partyRun!.DeathDeadline = 0;
                target.Events.Enqueue(new PartyDungeonEvent { Type = PartyDungeonEvent.Kind.Revive });
            }

            if (actor == character.selectedActorId)
            {
                dungeon.characterDead = false;
                dungeon.deathReturnDeadline = 0;
            }

            character.selectedCharacter.RevivalCoins = remaining;

            var liveBody = new ByteBuffer(3);
            liveBody.U16(actor);
            liveBody.U8(1);

            var notice = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.CHANGE_CHARAC_LIVE,
                Body = liveBody.Raw(),
            };

            if (!sendDungeonPacket(notice))
                return DispatchResult.Disconnect;

            var replyBody = new ByteBuffer(3);
            replyBody.U8(1);
            replyBody.U16(actor);
            reply.Body = replyBody.Raw();
        }

        byte[] bytes = codec.EncodeServer(reply);
        DnfLog.Info("server", $"Citris revival actor={actor} valid={(valid ? 1u : 0u)} committed={(revived ? 1u : 0u)} remaining={remaining}");
        if (!TcpServer.SendAll(client, bytes))
            return DispatchResult.Disconnect;

        if (revived)
        {
            var balance = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                Body = InventoryPackets.BuildInventorySync(0, [InventoryPackets.CharacterCurrencyItems(character.selectedCharacter)[1]]),
            };
            byte[] balanceBytes = codec.EncodeServer(balance);
            if (!TcpServer.SendAll(client, balanceBytes))
                return DispatchResult.Disconnect;
        }

        return DispatchResult.Continue;
    }
}
